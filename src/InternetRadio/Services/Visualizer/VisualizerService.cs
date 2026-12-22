using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using InternetRadio.Infrastructure;
using Microsoft.Win32;

namespace InternetRadio.Services.Visualizer;

/// <summary>
/// Runs projectM (the open-source Milkdrop visualizer) on its own thread, feeds it what the radio is playing, and hands
/// finished frames to whichever views are showing it. It only runs while a view is on screen.
/// </summary>
public sealed unsafe class VisualizerService : ObservableObject, IDisposable
{
    private const int IdleShutdownSeconds = 45;
    // A picture that hasn't changed for this long (with the visualizer showing) means its OpenGL context is dead
    private const double StillSeconds = 6;

    // Sound quieter than this counts as silence, in which many presets come to rest
    private const float Audible = 0.002f;

    private readonly SettingsService _settings;
    private readonly Dispatcher _ui;
    private readonly object _clientLock = new();
    private readonly Dictionary<object, (int Width, int Height, bool OnBeat)> _clients = new();
    private readonly ConcurrentQueue<Action> _commands = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly AutoResetEvent _frameWanted = new(false);
    private readonly object _frameLock = new();

    private Thread? _thread;
    private volatile bool _shutdown;
    private byte[] _front = Array.Empty<byte>();
    private byte[] _back = Array.Empty<byte>();
    private int _frontWidth, _frontHeight, _frameId;
    private int _requestedAfter = -1;

    // render-thread state
    private IntPtr _pm;
    private int _pmFps;
    private PresetLibrary? _presets;
    private volatile bool _switchRequested;
    private volatile bool _presetFailed;
    private string? _failMessage;

    // The render thread starts over with a new OpenGL context: Windows woke from sleep, the displays changed, or the
    // picture stopped coming or changing (a graphics driver that was reset leaves the old context drawing nothing new)
    private volatile bool _restart;
    private DateTime _lastStillRestart = DateTime.MinValue;
    private string? _presetKey;      // the preset shown last, kept over a restart while it's locked
    private string? _stillPreset;    // the one that was as still after a restart: that's how it looks
    private readonly DispatcherTimer _watchdog;
    private int _watchedFrame = -1, _stalledTicks;

    private volatile string? _error;
    private string? _presetName;
    private string? _presetCategory;
    private bool _isLocked;
    private bool _isRunning;
    private IReadOnlyList<string> _categories = Array.Empty<string>();
    private string _audioSource = "";

    public VisualizerService(SettingsService settings)
    {
        _settings = settings;
        _ui = Application.Current.Dispatcher;
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "projectM-4.dll")))
            _error = "The visualizer's files are missing from the app folder (projectM-4.dll).";
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        _watchdog = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background, (_, _) => Watch(), _ui);
        _watchdog.Start();
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) StartAgain("Windows woke from sleep");
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => StartAgain("the displays changed");

    /// <summary>Has the render thread, when it's running, start over with a new OpenGL context.</summary>
    private void StartAgain(string why)
    {
        lock (_clientLock)
        {
            if (_thread == null) return;
        }
        Log.Info($"Visualizer: starting it again ({why})");
        _restart = true;
        _wake.Set();
        _frameWanted.Set();
    }

    /// <summary>
    /// Every few seconds (UI thread): while a view shows the visualizer, a new frame comes at least twice a second. None
    /// for 10 seconds means the render thread is stuck: that goes in the log, and it's told to start over.
    /// </summary>
    private void Watch()
    {
        int clients;
        bool running;
        lock (_clientLock)
        {
            clients = _clients.Count;
            running = _thread != null;
        }
        int frame;
        lock (_frameLock) frame = _frameId;
        if (clients == 0 || !running || frame != _watchedFrame)
        {
            _watchedFrame = frame;
            _stalledTicks = 0;
            return;
        }
        if (++_stalledTicks == 2)
        {
            Log.Error("Visualizer stalled: no new picture for 10 seconds while it was showing");
            StartAgain("it stalled");
        }
    }

    public static string VisualizerDir => Path.Combine(AppContext.BaseDirectory, "visualizer");
    public static string PresetPack => Path.Combine(VisualizerDir, "presets.zip");
    public static string TextureDir => Path.Combine(VisualizerDir, "textures");

    private static string? _libraryVersion;

    /// <summary>The projectM library's version, e.g. "4.1.8".</summary>
    public static string LibraryVersion => _libraryVersion ??= ReadLibraryVersion();

    private static string ReadLibraryVersion()
    {
        try
        {
            var ptr = ProjectM.projectm_get_version_string();
            if (ptr == IntPtr.Zero) return "4";
            var text = Marshal.PtrToStringUTF8(ptr) ?? "4";
            ProjectM.projectm_free_string(ptr);
            return text;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return "(not installed)";
        }
    }

    /// <summary>
    /// How much the volume setting has scaled the captured sound. The visualizer divides it back out so it looks
    /// the same at any volume.
    /// </summary>
    public Func<double>? OutputGain { get; set; }

    /// <summary>Why the visualizer can't run, or null.</summary>
    public string? Error => _error;

    public bool IsAvailable => _error == null;
    public bool IsRunning { get => _isRunning; private set => Set(ref _isRunning, value); }
    public string? PresetName { get => _presetName; private set => Set(ref _presetName, value); }
    public string? PresetCategory { get => _presetCategory; private set => Set(ref _presetCategory, value); }
    public IReadOnlyList<string> Categories { get => _categories; private set => Set(ref _categories, value); }
    public string AudioSource { get => _audioSource; private set => Set(ref _audioSource, value); }

    /// <summary>Keep the current preset instead of changing every few seconds.</summary>
    public bool IsLocked
    {
        get => _isLocked;
        set
        {
            if (!Set(ref _isLocked, value)) return;
            Post(ApplyTiming);
        }
    }

    public event EventHandler? PresetChanged;

    // ------------------------------------------------------------------ views

    /// <summary>A view starts showing the visualizer. Dispose the result when it stops.</summary>
    public IDisposable Attach(object client)
    {
        lock (_clientLock)
        {
            _clients[client] = (256, 256, false);
            // Only one render thread at a time: one that is closing down restarts itself when it sees a new view.
            if (_error == null && _thread == null) StartThread();
        }
        _wake.Set();
        return new Lease(this, client);
    }

    /// <summary>The size in pixels a view would like frames to be.</summary>
    public void SetClientSize(object client, int width, int height)
    {
        lock (_clientLock)
        {
            if (_clients.TryGetValue(client, out var c)) _clients[client] = (width, height, c.OnBeat);
        }
    }

    /// <summary>
    /// Whether a view takes its frames on the radio's drawing rhythm (<see cref="Controls.DrawClock"/>), asking for each
    /// one with <see cref="RequestFrame"/>. While every view showing the visualizer does, it draws a frame only when
    /// one is asked for, instead of at the frame rate chosen in Settings.
    /// </summary>
    public void SetClientOnBeat(object client, bool onBeat)
    {
        lock (_clientLock)
        {
            if (_clients.TryGetValue(client, out var c)) _clients[client] = (c.Width, c.Height, onBeat);
        }
    }

    /// <summary>
    /// A view on the radio's rhythm has just taken a frame: draws the next one, for its next beat. Two views showing
    /// the visualizer at once take the same frame, and ask for the next one once between them.
    /// </summary>
    public void RequestFrame()
    {
        lock (_frameLock)
        {
            if (_requestedAfter == _frameId) return;
            _requestedAfter = _frameId;
        }
        _frameWanted.Set();
    }

    private void StartThread()
    {
        _thread = new Thread(RenderLoop) { IsBackground = true, Name = "Visualizer", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    private void Fail(string message)
    {
        _error = message;
        _ui.InvokeAsync(() =>
        {
            OnPropertyChanged(nameof(Error));
            OnPropertyChanged(nameof(IsAvailable));
        });
    }

    private void Detach(object client)
    {
        lock (_clientLock) _clients.Remove(client);
        _wake.Set();
    }

    /// <summary>Copies the newest frame into <paramref name="bitmap"/> (UI thread). Rows are bottom-up.</summary>
    public bool CopyFrame(ref int lastFrame, ref WriteableBitmap? bitmap)
    {
        lock (_frameLock)
        {
            if (_frameId == lastFrame || _frontWidth == 0) return false;
            if (bitmap == null || bitmap.PixelWidth != _frontWidth || bitmap.PixelHeight != _frontHeight)
                bitmap = new WriteableBitmap(_frontWidth, _frontHeight, 96, 96, PixelFormats.Bgr32, null);
            bitmap.WritePixels(new Int32Rect(0, 0, _frontWidth, _frontHeight), _front, _frontWidth * 4, 0);
            lastFrame = _frameId;
            return true;
        }
    }

    // ------------------------------------------------------------------ commands

    public void NextPreset() => Post(() => LoadPreset(forward: true, smooth: true));
    public void PreviousPreset() => Post(() => LoadPreset(forward: false, smooth: true));

    /// <summary>Re-reads preset timing and the chosen style from settings.</summary>
    public void ApplySettings() => Post(() =>
    {
        ApplyTiming();
        if (_presets != null && _presets.Category != (_settings.Current.VisualizerCategory ?? ""))
        {
            _presets.Category = _settings.Current.VisualizerCategory ?? "";
            LoadPreset(forward: true, smooth: true);
        }
    });

    private void Post(Action action)
    {
        _commands.Enqueue(action);
        _wake.Set();
    }

    // ------------------------------------------------------------------ render thread

    private void RenderLoop()
    {
        OffscreenGl? gl = null;
        var audio = AudioTap.Shared;
        IDisposable? listening = null;
        var self = GCHandle.Alloc(this);
        var pcm = new float[AudioTap.SampleRate];
        bool timerRaised = false;
        try
        {
            gl = new OffscreenGl(256, 256);
            Log.Info($"Visualizer: {gl.Renderer}, OpenGL {gl.Version}{(gl.UsesPbuffer ? "" : " (window surface)")}");

            _pm = ProjectM.projectm_create();
            if (_pm == IntPtr.Zero) throw new InvalidOperationException("projectM couldn't start.");
            if (Directory.Exists(TextureDir)) ProjectM.SetTextureSearchPaths(_pm, TextureDir);
            ProjectM.projectm_set_window_size(_pm, 256, 256);
            _pmFps = 0;
            ProjectM.projectm_set_soft_cut_duration(_pm, 3);
            ProjectM.projectm_set_hard_cut_enabled(_pm, false);
            ProjectM.projectm_set_beat_sensitivity(_pm, 1.0f);
            ProjectM.projectm_set_aspect_correction(_pm, true);
            ProjectM.projectm_set_preset_switch_requested_event_callback(_pm, &OnSwitchRequested, GCHandle.ToIntPtr(self));
            ProjectM.projectm_set_preset_switch_failed_event_callback(_pm, &OnSwitchFailed, GCHandle.ToIntPtr(self));
            ApplyTiming();

            _presets = new PresetLibrary(PresetPack, AppPaths.PresetsDir);
            _presets.Category = _settings.Current.VisualizerCategory ?? "";
            var categories = _presets.Categories;
            _ui.InvokeAsync(() => Categories = categories);
            if (_presets.Count == 0) Log.Info("Visualizer: no presets found, showing projectM's default");
            if (!(_isLocked && _presetKey is { } locked && ShowPreset(_presets.Open(locked), smooth: false)))
                LoadPreset(forward: true, smooth: false);

            uint maxSamples = Math.Max(64, ProjectM.projectm_pcm_get_max_samples());
            Gl.timeBeginPeriod(1);
            timerRaised = true;
            var clock = Stopwatch.StartNew();
            var beatWaits = new WaitHandle[] { _frameWanted, _wake };
            _restart = false;
            uint sum1 = 0, sum2 = 0;
            double stillSince = -1, heardAt = -1;
            bool movedOn = false;
            double nextFrame = 0;
            double idleSince = -1;
            double lastAudio = 0, audioSince = -1;
            float peak = 0;
            bool levelLogged = false;

            while (!_shutdown && !_restart)
            {
                gl.PumpMessages();
                var (width, height, clients, onBeat) = WantedSize();
                if (clients == 0)
                {
                    if (IsRunning) SetRunning(false);
                    listening?.Dispose();
                    listening = null;
                    if (idleSince < 0) idleSince = clock.Elapsed.TotalSeconds;
                    if (clock.Elapsed.TotalSeconds - idleSince > IdleShutdownSeconds)
                    {
                        bool idle;
                        lock (_clientLock) idle = _clients.Count == 0;
                        if (idle) break;
                    }
                    _wake.WaitOne(500);
                    continue;
                }
                idleSince = -1;
                // projectM is told the frame rate it's drawn at, which some presets' movements depend on
                int fps = onBeat ? (int)Math.Round(Controls.DrawClock.Rate) : Math.Clamp(_settings.Current.VisualizerFps, 15, 120);
                if (fps != _pmFps)
                {
                    ProjectM.projectm_set_fps(_pm, fps);
                    _pmFps = fps;
                }
                if (!IsRunning) SetRunning(true);
                listening ??= audio.Acquire();
                if (audio.Source != _audioSource)
                {
                    var src = audio.Source;
                    _ui.InvokeAsync(() => AudioSource = src);
                }

                if (width != gl.Width || height != gl.Height)
                {
                    gl.Resize(width, height);
                    ProjectM.projectm_set_window_size(_pm, (nuint)gl.Width, (nuint)gl.Height);
                }

                while (_commands.TryDequeue(out var command))
                {
                    try { command(); }
                    catch (Exception ex) { Log.Error("Visualizer command failed", ex); }
                }

                int frames = audio.Read(pcm, (int)maxSamples);
                double t = clock.Elapsed.TotalSeconds;
                if (frames > 0)
                {
                    lastAudio = t;
                    double gain = OutputGain?.Invoke() ?? 1;
                    if (gain > 1e-5 && gain < 0.95)
                    {
                        float boost = (float)Math.Min(40, 1 / gain);
                        for (int i = 0; i < frames * 2; i++) pcm[i] *= boost;
                    }
                    float loudest = 0;
                    for (int i = 0; i < frames * 2; i++) loudest = Math.Max(loudest, Math.Abs(pcm[i]));
                    if (loudest > Audible) heardAt = t;
                    if (!levelLogged)
                    {
                        peak = Math.Max(peak, loudest);
                        if (audioSince < 0) audioSince = t;
                        if (t - audioSince > 5)
                        {
                            Log.Info($"Visualizer audio from {audio.Source}: peak level {peak:0.000}");
                            levelLogged = true;
                        }
                    }
                }
                else if (t - lastAudio > 0.25)
                {
                    // Nothing has come in for a while (stopped, or between stations): let the picture settle.
                    frames = (int)maxSamples;
                    Array.Clear(pcm, 0, frames * 2);
                }
                if (frames > 0)
                    fixed (float* p = pcm) ProjectM.projectm_pcm_add_float(_pm, p, (uint)frames, 2);

                if (_presetFailed)
                {
                    _presetFailed = false;
                    if (_presets.Current is { } broken)
                    {
                        Log.Info($"Visualizer preset failed ({broken.Name}): {_failMessage}");
                        _presets.MarkBroken(broken);
                    }
                    LoadPreset(forward: true, smooth: false);
                }
                if (_switchRequested)
                {
                    _switchRequested = false;
                    if (!_isLocked) LoadPreset(forward: true, smooth: true);
                }

                ProjectM.projectm_opengl_render_frame(_pm);

                int bytes = gl.Width * gl.Height * 4;
                if (_back.Length != bytes) _back = new byte[bytes];
                fixed (byte* b = _back) gl.ReadPixels(b);

                // The same picture again (or the one before it, as the two buffers take turns) for several seconds while
                // there's sound: another preset first, as some come to rest. If that doesn't move either, the context
                // is drawing nothing new, so start over, at most every two minutes. In silence a still picture is right.
                uint sum = Checksum(_back, bytes);
                double seen = clock.Elapsed.TotalSeconds;
                bool moving = sum != sum1 && sum != sum2;
                if (moving) movedOn = false;
                if (moving || heardAt < 0 || seen - heardAt > 1) stillSince = -1;
                else if (stillSince < 0) stillSince = seen;
                else if (seen - stillSince <= StillSeconds) { }
                else if (!movedOn && !_isLocked && _presets.Current is { } still)
                {
                    Log.Info($"Visualizer preset came to rest ({still.Name}): showing another");
                    _presets.MarkBroken(still);
                    LoadPreset(forward: true, smooth: false);
                    movedOn = true;
                    stillSince = -1;
                }
                else if (!(_isLocked && _stillPreset == _presetKey) && DateTime.UtcNow - _lastStillRestart > TimeSpan.FromMinutes(2))
                {
                    _lastStillRestart = DateTime.UtcNow;
                    _stillPreset = _presetKey;
                    Log.Error($"Visualizer: its picture stopped changing for {StillSeconds:0} seconds ({_presets.Current?.Name}{(_isLocked ? ", locked" : "")})");
                    Log.Info("Visualizer: starting it again (a frozen picture)");
                    _restart = true;
                }
                sum2 = sum1;
                sum1 = sum;

                lock (_frameLock)
                {
                    (_front, _back) = (_back, _front);
                    _frontWidth = gl.Width;
                    _frontHeight = gl.Height;
                    _frameId++;
                }

                if (onBeat)
                {
                    // Shown only on the see-through radio, which takes a frame on each beat of its drawing rhythm:
                    // draw the next frame when it's asked for, rather than at a steady rate the radio would mostly
                    // skip (or catch the same frame twice, unevenly). A command or a new view wakes it up too.
                    WaitHandle.WaitAny(beatWaits, 500);
                    nextFrame = clock.Elapsed.TotalMilliseconds;
                    continue;
                }

                // pace to the chosen frame rate
                double interval = 1000.0 / Math.Clamp(_settings.Current.VisualizerFps, 15, 120);
                nextFrame += interval;
                double now = clock.Elapsed.TotalMilliseconds;
                if (nextFrame < now - interval) nextFrame = now;
                while (!_shutdown && (now = clock.Elapsed.TotalMilliseconds) < nextFrame)
                {
                    int wait = (int)(nextFrame - now);
                    if (wait >= 2) _wake.WaitOne(wait - 1);
                    else Thread.Yield();
                }
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Log.Error("Visualizer library couldn't be loaded", ex);
            Fail("The visualizer's files are missing or damaged. Reinstall Ready Radio to fix it.");
        }
        catch (Exception ex)
        {
            Log.Error("Visualizer stopped", ex);
            Fail("The visualizer couldn't start: " + ex.Message);
        }
        finally
        {
            listening?.Dispose();
            _presets?.Dispose();
            _presets = null;
            if (_pm != IntPtr.Zero)
            {
                try { ProjectM.projectm_destroy(_pm); } catch { }
                _pm = IntPtr.Zero;
            }
            gl?.Dispose();
            if (timerRaised) Gl.timeEndPeriod(1);
            self.Free();
            SetRunning(false);
            lock (_clientLock)
            {
                _thread = null;
                // A view may have attached while this thread was closing down.
                if (!_shutdown && _error == null && _clients.Count > 0) StartThread();
            }
        }
    }

    /// <summary>The frame size the biggest view needs, how many views there are, and whether they're all on the radio's rhythm.</summary>
    private (int Width, int Height, int Clients, bool OnBeat) WantedSize()
    {
        lock (_clientLock)
        {
            if (_clients.Count == 0) return (0, 0, 0, false);
            var biggest = _clients.Values.MaxBy(s => s.Width * s.Height);
            int maxSide = Math.Clamp(_settings.Current.VisualizerMaxSize, 256, 2560);
            double scale = Math.Min(1.0, (double)maxSide / Math.Max(biggest.Width, biggest.Height));
            int w = Math.Max(64, (int)(biggest.Width * scale)) & ~3;
            int h = Math.Max(64, (int)(biggest.Height * scale)) & ~3;
            return (w, h, _clients.Count, _clients.Values.All(c => c.OnBeat));
        }
    }

    private void SetRunning(bool running) => _ui.InvokeAsync(() => IsRunning = running);

    /// <summary>A quick fingerprint of a frame, from about a thousand of its pixels.</summary>
    private static uint Checksum(byte[] pixels, int bytes)
    {
        int step = Math.Max(4, bytes / 1024 & ~3);
        uint hash = 2166136261;
        for (int i = 0; i + 3 < bytes; i += step)
        {
            hash = (hash ^ pixels[i]) * 16777619;
            hash = (hash ^ pixels[i + 1]) * 16777619;
            hash = (hash ^ pixels[i + 2]) * 16777619;
        }
        return hash;
    }

    private void ApplyTiming()
    {
        if (_pm == IntPtr.Zero) return;
        int seconds = _settings.Current.VisualizerPresetSeconds;
        ProjectM.projectm_set_preset_duration(_pm, seconds > 0 ? seconds : 3600);
        ProjectM.projectm_set_preset_locked(_pm, _isLocked || seconds <= 0);
        _pmFps = 0; // set again with the frame rate it's drawn at
    }

    private void LoadPreset(bool forward, bool smooth)
    {
        if (_presets == null || _pm == IntPtr.Zero) return;
        ShowPreset(forward ? _presets.Next() : _presets.Previous(), smooth);
    }

    private bool ShowPreset((PresetInfo Info, string Text)? next, bool smooth)
    {
        if (next is not { } preset) return false;
        ProjectM.projectm_load_preset_data(_pm, preset.Text, smooth);
        _presetKey = preset.Info.Key;
        var name = preset.Info.Name;
        var category = preset.Info.Category;
        _ui.InvokeAsync(() =>
        {
            PresetName = name;
            PresetCategory = category;
            PresetChanged?.Invoke(this, EventArgs.Empty);
        });
        return true;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnSwitchRequested(byte isHardCut, IntPtr user)
    {
        if (GCHandle.FromIntPtr(user).Target is VisualizerService v) v._switchRequested = true;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnSwitchFailed(IntPtr file, IntPtr message, IntPtr user)
    {
        if (GCHandle.FromIntPtr(user).Target is not VisualizerService v) return;
        v._failMessage = Marshal.PtrToStringUTF8(message);
        v._presetFailed = true;
    }

    public void Dispose()
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _watchdog.Stop();
        _shutdown = true;
        _wake.Set();
        Thread? t;
        lock (_clientLock) t = _thread;
        t?.Join(2000);
    }

    private sealed class Lease : IDisposable
    {
        private VisualizerService? _owner;
        private readonly object _client;

        public Lease(VisualizerService owner, object client)
        {
            _owner = owner;
            _client = client;
        }

        public void Dispose()
        {
            _owner?.Detach(_client);
            _owner = null;
        }
    }
}
