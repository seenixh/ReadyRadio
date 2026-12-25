using System.Net.Http;
using System.Net.NetworkInformation;
using System.Windows.Threading;
using InternetRadio.Infrastructure;
using InternetRadio.Models;
using LibVLCSharp.Shared;
using VlcMediaPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace InternetRadio.Services;

public enum PlaybackState { Stopped, Connecting, Buffering, Playing, Error }

public sealed class TrackChangedEventArgs : EventArgs
{
    public TrackChangedEventArgs(Station station, string title)
    {
        Station = station;
        Title = title;
    }

    public Station Station { get; }
    public string Title { get; }
}

/// <summary>
/// Audio engine built on LibVLC, which handles MP3, AAC, Ogg/Opus, FLAC, HLS and playlist streams, and the user's own
/// music files (a <see cref="Station"/> with a <see cref="Station.Track"/>), which play to the end and then go on to
/// the next song in the queue.
/// All LibVLC calls run on one background worker so the UI never blocks on network I/O.
/// Public members must be called on the UI thread.
/// </summary>
public sealed class PlayerService : ObservableObject, IDisposable
{
    private const int MaxRetries = 3;

    /// <summary>
    /// How long a stream can sit connecting or buffering without getting anywhere before it's started again. Each try
    /// waits <see cref="StallLimitStep"/> longer, for a station that's only slow.
    /// </summary>
    private static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(10), StallLimitStep = TimeSpan.FromSeconds(5);

    private readonly LibVLC _vlc;
    private readonly VlcMediaPlayer _mp;
    private readonly Dispatcher _ui;
    private readonly HttpClient _http;
    private readonly SettingsService _settings;
    private readonly LibraryService _library;
    private readonly RadioBrowserClient _directory;
    private readonly object _queueLock = new();
    private Task _queue = Task.CompletedTask;
    private readonly Queue<string> _vlcLog = new();

    // Worker-thread state
    private Media? _media;
    private Equalizer? _equalizer;
    private EqualizerSetting? _equalizerWanted;  // latest settings for the worker to apply
    private int _equalizerQueued;

    private int _requestGen;  // bumped (UI thread) for every play/stop request
    private int _activeGen;   // generation of the media currently loaded in VLC
    private int _retries;

    // A station that has played, or that the app started by itself (the alarm, or coming back on at startup), isn't
    // given up on after a few tries: the internet may be out, or Windows only just awake
    private bool _patient, _hasPlayed;
    private DateTime? _troubleSince;
    private DateTime _lastTry;
    private bool _waiting;
    private int _pauses;
    private TaskCompletionSource _networkBack = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(15);
    private const double PatientPauseSeconds = 10;
    private int _subItemHops;
    private bool _started;
    // This request's play has been counted (once it started playing; a retry doesn't count again)
    private bool _playCounted;
    private DateTime _playingSince;
    private DateTime _holdVolumeUntil;
    private readonly DispatcherTimer _stallWatch;
    private DateTime _progressAt;             // when the stream last got anywhere: started, buffered more, or played
    private bool _disposed;
    private string? _statusOverride;
    private volatile string? _streamUrl;      // the address VLC is actually playing
    private volatile bool _localMedia;        // VLC is playing a music file, so its position matters
    private volatile TitleRelay? _relay;      // hands VLC the stream with its titles (see StartStream)
    private int _icyGen = -1;                 // generation the ICY title reader runs for
    private CancellationTokenSource? _icyCts;
    private DateTime? _titlesSince;           // when this station's first title came
    private DateTime _titleHeardAt = DateTime.UtcNow;
    private double _titleLead;
    // Songs whose titles have come, but that aren't heard yet
    private readonly Queue<(string? Title, DateTime HeardAt, double Lead)> _coming = new();
    private readonly DispatcherTimer _comingTimer;
    private string? _newestTitle;             // the last title that came: of the last song in the queue, or the one playing
    // The song changes on screen this long before it's heard: the cover and the lyrics follow a moment after the title
    private static readonly TimeSpan Early = TimeSpan.FromSeconds(1);

    private Station? _currentStation;
    private PlaybackState _state;
    private string? _nowPlaying;
    private int _bufferPercent;
    private string? _errorMessage;
    private int _volume;
    private bool _isMuted;
    private double _fadeFactor = 1.0;
    private double _levelGainDb;
    private volatile string? _outputDevice;   // the sound device to play through; null for the Windows default
    private string? _equalizerKey;             // whose own equalizer is loaded (a station id, or "music"); null for the standard one
    private IReadOnlyList<Station> _queueList = Array.Empty<Station>();
    private double _position;
    private double _duration;

    public PlayerService(SettingsService settings, LibraryService library, RadioBrowserClient directory, HttpClient http)
    {
        _ui = Dispatcher.CurrentDispatcher;
        _settings = settings;
        _library = library;
        _directory = directory;
        _http = http;
        _stallWatch = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromSeconds(1) };
        _stallWatch.Tick += (_, _) => CheckStall();
        _comingTimer = new DispatcherTimer(DispatcherPriority.Normal, _ui);
        _comingTimer.Tick += (_, _) =>
        {
            if (_coming.TryDequeue(out var song)) ChangeSong(song.Title, song.HeardAt, song.Lead);
            WaitForComing();
        };
        NetworkChange.NetworkAvailabilityChanged += OnNetworkChanged;

        // --no-equalizer-vlcfreqs: the equalizer's bands are the ISO octaves (31 Hz to 16 kHz) the equalizer unit shows
        _vlc = new LibVLC(enableDebugLogs: false, "--no-video", "--http-reconnect", "--no-sub-autodetect-file",
            "--no-equalizer-vlcfreqs");
        _vlc.Log += OnVlcLog;
        _mp = new VlcMediaPlayer(_vlc);
        _mp.Playing += (_, _) => Post(OnVlcPlaying);
        // When a stream opens its audio, Windows restores the volume it last remembered for this app, which can
        // differ from the app's own setting (it played at full volume while the slider said 57). For the first
        // few seconds of a stream, put our volume back whenever the audio output reports something else.
        _mp.VolumeChanged += (_, e) =>
        {
            int reported = (int)Math.Round(e.Volume * 100);
            _ui.InvokeAsync(() =>
            {
                if (_disposed || DateTime.UtcNow > _holdVolumeUntil) return;
                if (Math.Abs(reported - EffectiveVolume) > 1) ApplyVolume();
            });
        };
        _mp.Buffering += (_, e) =>
        {
            float cache = e.Cache;
            Post(() => OnVlcBuffering(cache));
        };
        _mp.EncounteredError += (_, _) => Post(() => OnVlcFailure(ended: false));
        // A music file's position, for the seek bar (radio streams have none worth showing)
        _mp.TimeChanged += (_, e) =>
        {
            if (!_localMedia) return;
            long ms = e.Time;
            Post(() => Position = ms / 1000.0);
        };
        _mp.LengthChanged += (_, e) =>
        {
            if (!_localMedia) return;
            long ms = e.Length;
            Post(() => Duration = ms / 1000.0);
        };
        _mp.EndReached += (_, _) => Post(() => OnVlcFailure(ended: true));

        _volume = Math.Clamp(settings.Current.Volume, 0, 100);
        _isMuted = settings.Current.Muted;
        RestoreEqualizer();
        Equalizer.Changed += OnEqualizerChanged;
        _outputDevice = string.IsNullOrEmpty(settings.Current.AudioDevice) ? null : settings.Current.AudioDevice;
    }

    // ------------------------------------------------------------------ observable state

    public Station? CurrentStation
    {
        get => _currentStation;
        private set
        {
            var old = _currentStation;
            if (!Set(ref _currentStation, value)) return;
            if (old != null) old.IsCurrent = false;
            if (value != null) value.IsCurrent = true;
            OnPropertyChanged(nameof(HasStation));
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(IsLocal));
        }
    }

    public bool HasStation => _currentStation != null;

    /// <summary>What's playing is a song from My music, not a radio station.</summary>
    public bool IsLocal => _currentStation?.Track != null;

    /// <summary>How far into the song (seconds), for music files.</summary>
    public double Position
    {
        get => _position;
        private set { if (Set(ref _position, value)) OnPropertyChanged(nameof(PositionText)); }
    }

    /// <summary>The song's length (seconds), for music files; 0 when unknown.</summary>
    public double Duration
    {
        get => _duration;
        private set { if (Set(ref _duration, value)) OnPropertyChanged(nameof(DurationText)); }
    }

    public string PositionText => MusicTrack.FormatTime(_position) is { Length: > 0 } t ? t : "0:00";
    public string DurationText => MusicTrack.FormatTime(_duration);

    /// <summary>Jumps to a point in a music file.</summary>
    public void Seek(double seconds)
    {
        if (!IsLocal || _disposed || !IsActive) return;
        seconds = Math.Clamp(seconds, 0, Math.Max(0, _duration - 0.5));
        Position = seconds;
        long ms = (long)(seconds * 1000);
        Enqueue(() =>
        {
            if (_media != null && _localMedia) _mp.Time = ms;
        });
    }

    public PlaybackState State
    {
        get => _state;
        private set
        {
            bool wasBusy = IsBusy;
            if (!Set(ref _state, value)) return;
            if (IsBusy != wasBusy)
            {
                // The stall clock runs while the stream connects or buffers
                _progressAt = DateTime.UtcNow;
                _stallWatch.IsEnabled = IsBusy && !_disposed;
            }
            OnPropertyChanged(nameof(IsActive));
            OnPropertyChanged(nameof(IsPlaying));
            OnPropertyChanged(nameof(IsBusy));
            OnPropertyChanged(nameof(StatusText));
        }
    }

    /// <summary>True while connecting, buffering or playing.</summary>
    public bool IsActive => _state is PlaybackState.Connecting or PlaybackState.Buffering or PlaybackState.Playing;
    public bool IsPlaying => _state == PlaybackState.Playing;
    public bool IsBusy => _state is PlaybackState.Connecting or PlaybackState.Buffering;

    /// <summary>
    /// Current song title from the stream metadata (ICY), if the station sends one. Stations send a song's title some
    /// seconds before the song is heard; it changes here when the song does.
    /// </summary>
    public string? NowPlaying { get => _nowPlaying; private set => Set(ref _nowPlaying, value); }

    /// <summary>
    /// When the song in <see cref="NowPlaying"/> is heard to begin, as near as is known (see <see cref="StreamLead"/>).
    /// </summary>
    public DateTime TitleHeardAt => _titleHeardAt;

    /// <summary>How long before its song was heard the title came, in seconds; 0 when that isn't known.</summary>
    public double TitleLead => _titleLead;

    /// <summary>
    /// Whether it matters to the second when a song begins (the lyrics are shown). A station that can't be played
    /// through the app, titles and all (see <see cref="TitleRelay"/>), then has its titles read on a connection kept open
    /// for them, instead of every 20 seconds.
    /// </summary>
    public Func<bool>? TitlesMatterNow { get; set; }

    public int BufferPercent
    {
        get => _bufferPercent;
        private set { if (Set(ref _bufferPercent, value)) OnPropertyChanged(nameof(StatusText)); }
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set { if (Set(ref _errorMessage, value)) OnPropertyChanged(nameof(StatusText)); }
    }

    public string StatusText => _state switch
    {
        PlaybackState.Connecting => _statusOverride ?? "Connecting…",
        PlaybackState.Buffering => $"Buffering {_bufferPercent}%",
        PlaybackState.Playing when IsLocal => string.IsNullOrEmpty(_currentStation!.Quality) ? "Playing" : $"Playing · {_currentStation.Quality}",
        PlaybackState.Playing => string.IsNullOrEmpty(_currentStation?.Quality) ? "Live" : $"Live · {_currentStation!.Quality}",
        PlaybackState.Error => _errorMessage ?? "Playback error",
        _ => _currentStation == null ? "Pick a station to start listening" : "Stopped",
    };

    public int Volume
    {
        get => _volume;
        set
        {
            value = Math.Clamp(value, 0, 100);
            if (!Set(ref _volume, value)) return;
            if (value > 0 && _isMuted) IsMuted = false;
            ApplyVolume();
            _settings.Current.Volume = value;
            _settings.Save();
        }
    }

    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            if (!Set(ref _isMuted, value)) return;
            ApplyVolume();
            _settings.Current.Muted = value;
            _settings.Save();
        }
    }

    /// <summary>
    /// How much the volume setting scales the sound the app sends to Windows (LibVLC uses a cubic curve). The VU
    /// meters divide by this so they show the station's level whatever the volume is set to. 0 when muted.
    /// </summary>
    public double OutputGain
    {
        get
        {
            double v = EffectiveVolume / 100.0;
            return v * v * v;
        }
    }

    /// <summary>
    /// Volume leveling's correction in dB: below 0 turns a loud station down, above 0 a quiet one up (as far as full
    /// volume allows). The volume slider stays where it is.
    /// </summary>
    public double LevelGainDb
    {
        get => _levelGainDb;
        set
        {
            value = Math.Clamp(value, -20, 20);
            if (Math.Abs(value - _levelGainDb) < 0.005) return;
            int before = EffectiveVolume;
            _levelGainDb = value;
            OnPropertyChanged();
            if (EffectiveVolume != before) ApplyVolume();
        }
    }

    /// <summary>Multiplier used by the sleep timer and alarm to fade audio without touching the user's volume.</summary>
    public double FadeFactor
    {
        get => _fadeFactor;
        set
        {
            value = Math.Clamp(value, 0, 1);
            if (Set(ref _fadeFactor, value)) ApplyVolume();
        }
    }

    /// <summary>The graphic equalizer: its faders, level, low cut and IN/OUT switch.</summary>
    public EqualizerState Equalizer { get; } = new();

    /// <summary>Sets the equalizer's faders from one of LibVLC's presets and switches it in.</summary>
    public void LoadEqualizerPreset(int index)
    {
        var names = GetEqualizerPresets();
        if (index < 0 || index >= names.Count) return;
        try
        {
            using var preset = new Equalizer((uint)index);
            var bands = Enumerable.Range(0, (int)preset.BandCount).Select(i => preset.Amp((uint)i)).ToArray();
            Equalizer.LoadPreset(index, names[index], bands, preset.Preamp);
        }
        catch (Exception ex)
        {
            Log.Error("Could not load an equalizer preset", ex);
        }
    }

    /// <summary>The preset after the one the faders came from (the first after "Flat" if they've been moved).</summary>
    public void NextEqualizerPreset()
    {
        int count = GetEqualizerPresets().Count;
        if (count == 0) return;
        int next = Equalizer.Preset < 0 ? 1 : (Equalizer.Preset + 1) % count;
        LoadEqualizerPreset(Math.Min(next, count - 1));
    }

    // ------------------------------------------------------------------ equalizer per station

    /// <summary>The key a station's own equalizer is kept under: its id, or "music" for every song in My music.</summary>
    public static string? EqualizerKey(Station? station) => station == null ? null : station.Track != null ? "music" : station.Id;

    /// <summary>Each station keeps its own equalizer. Turning it off goes back to the standard equalizer (the stations keep theirs for next time).</summary>
    public bool EqualizerPerStation
    {
        get => _settings.Current.EqualizerPerStation;
        set
        {
            if (value == EqualizerPerStation) return;
            _settings.Current.EqualizerPerStation = value;
            _settings.Save();
            if (value) LoadStationEqualizer();
            else if (_equalizerKey != null) LoadStandardEqualizer();
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasOwnEqualizer));
        }
    }

    /// <summary>The station that's playing has an equalizer of its own (rather than the standard one).</summary>
    public bool HasOwnEqualizer => _equalizerKey != null;

    /// <summary>The station that's playing goes back to the standard equalizer, forgetting its own.</summary>
    public void UseStandardEqualizer()
    {
        if (EqualizerKey(_currentStation) is { } key && _settings.Current.StationEqualizers.Remove(key)) _settings.Save();
        LoadStandardEqualizer();
    }

    /// <summary>Makes the equalizer as it is now the standard one, which the stations without their own use.</summary>
    public void MakeStandardEqualizer()
    {
        var s = _settings.Current;
        var e = Equalizer;
        s.EqualizerOn = e.On;
        s.EqualizerBands = e.CopyBands();
        s.EqualizerLevel = e.Level;
        s.EqualizerLowCut = e.LowCut;
        s.EqualizerRange = e.Range;
        s.EqualizerPreset = e.Preset;
        s.EqualizerPresetName = e.PresetName;
        // This station now simply uses the standard equalizer
        if (_equalizerKey != null) s.StationEqualizers.Remove(_equalizerKey);
        _equalizerKey = null;
        _settings.Save();
        OnPropertyChanged(nameof(HasOwnEqualizer));
    }

    /// <summary>When a station starts: its own equalizer if it has one, otherwise the standard one.</summary>
    private void LoadStationEqualizer()
    {
        if (!EqualizerPerStation) return;
        var key = EqualizerKey(_currentStation);
        if (key != null && _settings.Current.StationEqualizers.TryGetValue(key, out var own))
        {
            _equalizerKey = key;
            _loadingEqualizer = true;
            try { Equalizer.Load(own.On, own.Bands, own.Level, own.LowCut, own.Range, own.Preset, own.PresetName); }
            finally { _loadingEqualizer = false; }
            OnPropertyChanged(nameof(HasOwnEqualizer));
        }
        else if (_equalizerKey != null)
        {
            LoadStandardEqualizer();
        }
    }

    private void LoadStandardEqualizer()
    {
        var s = _settings.Current;
        _equalizerKey = null;
        _loadingEqualizer = true;
        try { Equalizer.Load(s.EqualizerOn, s.EqualizerBands, s.EqualizerLevel, s.EqualizerLowCut, s.EqualizerRange, s.EqualizerPreset, s.EqualizerPresetName); }
        finally { _loadingEqualizer = false; }
        OnPropertyChanged(nameof(HasOwnEqualizer));
    }

    private bool _loadingEqualizer;

    // ------------------------------------------------------------------ sound device

    /// <summary>A sound device the player can play through.</summary>
    public sealed record AudioDevice(string Id, string Name);

    /// <summary>The speakers, headphones and other sound devices LibVLC can play through.</summary>
    public Task<IReadOnlyList<AudioDevice>> GetOutputDevicesAsync()
    {
        var done = new TaskCompletionSource<IReadOnlyList<AudioDevice>>(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(() =>
        {
            var list = new List<AudioDevice>();
            try
            {
                foreach (var d in _mp.AudioOutputDeviceEnum)
                {
                    // The first entry ("") is Windows' default, which the app offers itself
                    if (string.IsNullOrEmpty(d.DeviceIdentifier)) continue;
                    list.Add(new AudioDevice(d.DeviceIdentifier, string.IsNullOrWhiteSpace(d.Description) ? d.DeviceIdentifier : d.Description));
                }
            }
            catch (Exception ex)
            {
                Log.Error("Could not list the sound devices", ex);
            }
            done.TrySetResult(list);
        });
        return done.Task;
    }

    /// <summary>The device the sound goes to (a Windows endpoint id), or null for the Windows default.</summary>
    public string? OutputDevice => _outputDevice;

    /// <summary>Plays through this sound device from now on; null follows the Windows default.</summary>
    public void SetOutputDevice(string? id, string? name)
    {
        id = string.IsNullOrEmpty(id) ? null : id;
        _settings.Current.AudioDevice = id;
        _settings.Current.AudioDeviceName = id == null ? null : name;
        _settings.Save();
        if (_outputDevice == id) return;
        _outputDevice = id;
        OnPropertyChanged(nameof(OutputDevice));
        Enqueue(ApplyOutputDevice);
    }

    /// <summary>
    /// Worker thread only. Moves the sound to the chosen device, or back to the Windows default. LibVLC can forget
    /// the device when it opens the sound output for the next station, so it's also given as that output's setting.
    /// </summary>
    private void ApplyOutputDevice()
    {
        if (_disposed) return;
        var id = _outputDevice ?? "";
        try
        {
            _mp.SetOutputDevice(id, "mmdevice");
            _mp.SetOutputDevice(id);
        }
        catch (Exception ex)
        {
            Log.Error("Could not switch the sound device", ex);
        }
    }

    /// <summary>Worker thread only. Once a station plays, makes sure it plays through the chosen device.</summary>
    private void CheckOutputDevice()
    {
        if (_disposed || _outputDevice == null) return;
        string? now = null;
        try { now = _mp.OutputDevice; } catch { }
        if (string.Equals(now, _outputDevice, StringComparison.OrdinalIgnoreCase)) return;
        Log.Info($"Sound device was {(string.IsNullOrEmpty(now) ? "the default" : now)}; moving it to {_outputDevice}");
        ApplyOutputDevice();
    }

    /// <summary>Stations that Next/Previous step through.</summary>
    public IReadOnlyList<Station> Queue => _queueList;

    public event EventHandler<TrackChangedEventArgs>? TrackChanged;

    /// <summary>The title of a song that will be heard in a few seconds has come, so what goes with it can be got ready.</summary>
    public event EventHandler<string>? TitleComing;
    public event EventHandler? StationChanged;

    // ------------------------------------------------------------------ commands

    /// <summary>When a station was last asked to play (UTC).</summary>
    public DateTime LastPlayRequest { get; private set; }

    /// <summary>Finds a station that isn't in the library, such as a local weather station, by id.</summary>
    public Func<string, Station?>? FindStation { get; set; }

    /// <summary>The station a station id refers to: in the library, played before without being added, or elsewhere.</summary>
    public Station? Lookup(string? id) =>
        string.IsNullOrEmpty(id) ? null : _library.Get(id) ?? _library.GetPlayed(id) ?? FindStation?.Invoke(id);

    /// <param name="patient">Keep trying for a while if it can't be reached: for a station nobody just picked.</param>
    public void Play(Station station, IReadOnlyList<Station>? queue = null, bool patient = false)
    {
        if (_disposed) return;
        _patient = patient;
        _hasPlayed = false;
        _troubleSince = null;
        if (queue != null) _queueList = queue;
        int gen = Interlocked.Increment(ref _requestGen);
        LastPlayRequest = DateTime.UtcNow;

        CurrentStation = station;
        _retries = 0;
        _progressAt = DateTime.UtcNow;
        _subItemHops = 0;
        _started = false;
        _playCounted = false;
        _statusOverride = null;
        StopIcyReader();
        NowPlaying = null;
        ErrorMessage = null;
        BufferPercent = 0;
        State = PlaybackState.Connecting;
        OnPropertyChanged(nameof(StatusText));
        Position = 0;
        Duration = station.Track?.Seconds ?? 0;

        _settings.Current.LastStationId = station.Id;
        _settings.Save();
        LoadStationEqualizer();
        if (!string.IsNullOrEmpty(station.RadioBrowserId))
            _ = _directory.CountClickAsync(station.RadioBrowserId);

        StationChanged?.Invoke(this, EventArgs.Empty);
        if (station.Track is { } track)
        {
            // A music file says what it is up front
            NowPlaying = track.SongLine;
            if (_settings.Current.HistoryKeepsMusic) _library.AddHistory(station, track.SongLine);
            TrackChanged?.Invoke(this, new TrackChangedEventArgs(station, track.SongLine));
            StartFile(track.Path, gen);
            return;
        }
        StartStream(station.StreamUrl, gen);
    }

    public void Stop()
    {
        if (_disposed) return;
        Interlocked.Increment(ref _requestGen);
        Position = 0;
        _statusOverride = null;
        StopIcyReader();
        NowPlaying = null;
        ErrorMessage = null;
        BufferPercent = 0;
        State = PlaybackState.Stopped;
        Enqueue(StopCore);
    }

    public void TogglePlayStop()
    {
        if (IsActive)
        {
            Stop();
            return;
        }
        // Nothing chosen yet: the last station played, then the most recently played one in the library.
        var station = _currentStation
                      ?? Lookup(_settings.Current.LastStationId)
                      ?? _library.Stations.Where(s => s.LastPlayed != null).MaxBy(s => s.LastPlayed)
                      ?? _library.TopStation
                      ?? _library.Stations.MinBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase);
        if (station != null) Play(station);
    }

    public void Next() => Step(+1);
    public void Previous() => Step(-1);

    private void Step(int delta)
    {
        IReadOnlyList<Station> list = _queueList.Count > 0 ? _queueList : _library.Stations;
        if (list.Count == 0) return;
        int index = -1;
        if (_currentStation != null)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (ReferenceEquals(list[i], _currentStation) || list[i].Id == _currentStation.Id)
                {
                    index = i;
                    break;
                }
            }
        }
        int next = index < 0 ? (delta > 0 ? 0 : list.Count - 1) : ((index + delta) % list.Count + list.Count) % list.Count;
        Play(list[next]);
    }

    /// <summary>
    /// Makes a station the current one again without playing it, while the player is stopped: the radio shows it and
    /// play starts it. For putting the radio back as it was after the weather played on it.
    /// </summary>
    public void Restore(Station? station, IReadOnlyList<Station>? queue = null)
    {
        if (_disposed || IsActive) return;
        if (queue != null) _queueList = queue;
        if (ReferenceEquals(station, _currentStation)) return;
        CurrentStation = station;
        if (station != null)
        {
            _settings.Current.LastStationId = station.Id;
            _settings.Save();
        }
        StationChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Swap the current station object without restarting (used when a previewed station is saved to the library).</summary>
    public void ReplaceCurrentStation(Station station)
    {
        if (_currentStation == null || ReferenceEquals(_currentStation, station)) return;
        CurrentStation = station;
        StationChanged?.Invoke(this, EventArgs.Empty);
    }

    public static IReadOnlyList<string> GetEqualizerPresets()
    {
        try
        {
            using var eq = new Equalizer();
            return Enumerable.Range(0, (int)eq.PresetCount).Select(i => eq.PresetName((uint)i) ?? $"Preset {i + 1}").ToList();
        }
        catch (Exception ex)
        {
            Log.Error("Could not read equalizer presets", ex);
            return Array.Empty<string>();
        }
    }

    // ------------------------------------------------------------------ engine internals

    private void StartFile(string path, int gen)
    {
        Enqueue(() =>
        {
            if (gen != Volatile.Read(ref _requestGen)) return;
            StopCore();
            var media = new Media(_vlc, path, FromType.FromPath);
            _media = media;
            _streamUrl = path;
            _localMedia = true;
            Volatile.Write(ref _activeGen, gen);
            if (_outputDevice != null) ApplyOutputDevice();
            _mp.Play(media);
        });
    }

    // direct: a stream that failed is tried again without the app in between
    private void StartStream(string url, int gen, bool direct = false)
    {
        _ = Task.Run(async () =>
        {
            string resolved;
            try { resolved = await StreamResolver.ResolveAsync(_http, url).ConfigureAwait(false); }
            catch { resolved = url; }

            TitleRelay? relay = null;
            if (!direct && resolved.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                try { relay = await TitleRelay.OpenAsync(_http, resolved).ConfigureAwait(false); }
                catch (Exception) { } // (played straight, then, which says what's wrong if it still is)
            }

            Enqueue(() =>
            {
                if (gen != Volatile.Read(ref _requestGen) || !Uri.TryCreate(relay?.Address ?? resolved, UriKind.Absolute, out var uri))
                {
                    relay?.Dispose();
                    if (gen != Volatile.Read(ref _requestGen)) return;
                    _ui.InvokeAsync(() => Fail(gen, "This station's stream address isn't valid."));
                    return;
                }
                StopCore();
                _localMedia = false;
                int caching = Math.Clamp(_settings.Current.NetworkCachingMs, 300, 10000);
                var media = new Media(_vlc, uri, $":network-caching={caching}");
                if (relay != null) media.MetaChanged += OnMetaChanged;
                _media = media;
                _relay = relay;
                _streamUrl = resolved;
                Volatile.Write(ref _activeGen, gen);
                if (_outputDevice != null) ApplyOutputDevice();
                _mp.Play(media);
            });
        });
    }

    /// <summary>Worker thread only.</summary>
    private void StopCore()
    {
        _mp.Stop();
        if (_media != null)
        {
            _media.MetaChanged -= OnMetaChanged;
            _media.Dispose();
            _media = null;
        }
        _relay?.Dispose();
        _relay = null;
    }

    private void Enqueue(Action action)
    {
        lock (_queueLock)
        {
            _queue = _queue.ContinueWith(_ =>
            {
                try { action(); }
                catch (Exception ex) { Log.Error("Audio engine error", ex); }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    /// <summary>Marshal a VLC event to the UI thread, dropping it if the user has since moved on.</summary>
    private void Post(Action action)
    {
        int gen = Volatile.Read(ref _activeGen);
        _ui.InvokeAsync(() =>
        {
            if (_disposed || gen != _requestGen) return;
            action();
        });
    }

    private void OnVlcPlaying()
    {
        if (!_started) _playingSince = DateTime.Now;
        _started = true;
        // A play counts once the station actually plays, so one that never connects stays out of Recently played
        if (!_playCounted && _currentStation is { } playing)
        {
            _playCounted = true;
            _library.RecordPlay(playing);
        }
        _progressAt = DateTime.UtcNow;
        _statusOverride = null;
        _holdVolumeUntil = DateTime.UtcNow.AddSeconds(5);
        ApplyVolume();
        if (_outputDevice != null) Enqueue(CheckOutputDevice);
        if (_bufferPercent == 0 || _bufferPercent >= 100) State = PlaybackState.Playing;
        StartIcyReader();
    }

    /// <summary>
    /// Fetches song titles from the stream's ICY metadata every 20 seconds, or stays connected for them while they
    /// matter to the second. Not needed when they come with the stream; stops if the server doesn't send titles.
    /// </summary>
    private void StartIcyReader()
    {
        if (_relay != null) return; // (the titles come with the stream)
        int gen = _requestGen;
        var url = _streamUrl;
        if (_icyGen == gen || url == null || !url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;
        _icyCts?.Cancel();
        _icyCts?.Dispose();
        _icyGen = gen;
        var cts = _icyCts = new CancellationTokenSource();
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(3), token).ConfigureAwait(false);
                int misses = 0, drops = 0;
                bool Watching() => TitlesMatterNow?.Invoke() == true;
                while (!token.IsCancellationRequested)
                {
                    // (a station that keeps hanging up is asked now and then instead)
                    if (drops < 3 && Watching())
                    {
                        var since = DateTime.UtcNow;
                        bool titles = true;
                        try { titles = await IcyTitleReader.WatchAsync(_http, url, t => TitleRead(t, gen, 0), Watching, token).ConfigureAwait(false); }
                        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                        catch (Exception) { }
                        if (!titles && ++misses >= 2) return; // no titles from this server
                        if (!Watching()) continue;
                        drops = DateTime.UtcNow - since > TimeSpan.FromMinutes(2) ? 0 : drops + 1;
                        await Task.Delay(TimeSpan.FromSeconds(3), token).ConfigureAwait(false);
                        continue;
                    }

                    (bool Supported, string? Title) result;
                    try { result = await IcyTitleReader.ReadAsync(_http, url, token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                    catch (Exception) { result = (false, null); }

                    if (!result.Supported)
                    {
                        if (++misses >= 2) return; // no titles from this server
                    }
                    else
                    {
                        misses = 0;
                        // (the song changed some time in the last 20 seconds)
                        TitleRead(result.Title, gen, 10);
                    }
                    await Task.Delay(TimeSpan.FromSeconds(20), token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    /// <summary>A title the app read itself, <paramref name="late"/> seconds after the station sent it, more or less.</summary>
    private void TitleRead(string? title, int gen, double late) => Enqueue(() =>
    {
        double lead = LeadNow() - late;
        _ui.InvokeAsync(() =>
        {
            if (_disposed || gen != _requestGen || _state != PlaybackState.Playing) return;
            _titlesSince ??= DateTime.UtcNow;
            SetNowPlaying(title, lead);
        });
    });

    private const uint Mp4a = 'm' | 'p' << 8 | '4' << 16 | (uint)'a' << 24; // LibVLC's name for AAC

    /// <summary>How long after it comes from the station something is heard, in seconds. Worker thread only.</summary>
    private double LeadNow()
    {
        if (_media is not { } media || _localMedia) return 0;
        var s = media.Statistics;
        bool aac = media.Tracks.Any(t => t.TrackType == TrackType.Audio && t.Codec == Mp4a);
        // (LibVLC gives bytes a microsecond)
        return StreamLead.Seconds(s.ReadBytes, s.DemuxReadBytes, aac ? s.PlayedAudioBuffers + s.LostAudioBuffers : 0, s.DemuxBitrate * 1e6,
            Math.Clamp(_settings.Current.NetworkCachingMs, 300, 10000) / 1000.0);
    }

    private void StopIcyReader()
    {
        ForgetComing();
        _titlesSince = null;
        _titleHeardAt = DateTime.UtcNow;
        _titleLead = 0;
        _icyCts?.Cancel();
        _icyCts?.Dispose();
        _icyCts = null;
        _icyGen = -1;
    }

    private void OnVlcBuffering(float cache)
    {
        if (_state is PlaybackState.Stopped or PlaybackState.Error) return;
        int percent = (int)Math.Clamp(cache, 0, 100);
        if (percent > _bufferPercent) _progressAt = DateTime.UtcNow;
        BufferPercent = percent;
        if (cache >= 100)
        {
            if (_started) State = PlaybackState.Playing;
        }
        else
        {
            State = PlaybackState.Buffering;
        }
    }

    private void OnVlcFailure(bool ended)
    {
        if (_currentStation == null || _state == PlaybackState.Stopped) return;
        int gen = _requestGen;
        if (_currentStation.Track != null)
        {
            // A music file: at its end comes the next song; a file that won't play isn't worth retrying
            if (ended) PlayNextSong();
            else
            {
                DumpVlcLog("Music file problem");
                Fail(gen, "Couldn't play this file. It may have moved, or its format isn't supported.");
            }
            return;
        }
        if (!ended)
        {
            Retry(gen);
            return;
        }

        // A playlist URL "ends" immediately; VLC exposes the real streams as sub-items.
        Enqueue(() =>
        {
            if (gen != Volatile.Read(ref _requestGen)) return;
            string? sub = null;
            try
            {
                if (_media != null)
                {
                    using var subs = _media.SubItems;
                    if (subs.Count > 0)
                    {
                        using var first = subs[0];
                        sub = first?.Mrl;
                    }
                }
            }
            catch (Exception ex) { Log.Error("Reading playlist sub-items failed", ex); }

            _ui.InvokeAsync(() =>
            {
                if (gen != _requestGen) return;
                if (!string.IsNullOrEmpty(sub) && _subItemHops++ < 2) StartStream(sub, gen);
                else Retry(gen);
            });
        });
    }

    /// <summary>After a song ends: the next one in the queue, or stop after the last.</summary>
    private void PlayNextSong()
    {
        var list = _queueList;
        int index = -1;
        for (int i = 0; i < list.Count; i++)
        {
            if (ReferenceEquals(list[i], _currentStation) || list[i].Id == _currentStation?.Id)
            {
                index = i;
                break;
            }
        }
        if (index >= 0 && index + 1 < list.Count) Play(list[index + 1]);
        else Stop();
    }

    /// <summary>Keeps the last few VLC warnings and errors so a failing station can be diagnosed from app.log.</summary>
    private void OnVlcLog(object? sender, LogEventArgs e)
    {
        if (e.Level < LogLevel.Warning) return;
        lock (_vlcLog)
        {
            _vlcLog.Enqueue($"{e.Level} {e.Module}: {e.Message}");
            while (_vlcLog.Count > 25) _vlcLog.Dequeue();
        }
    }

    /// <summary>Writes the player's last warnings and errors to the log; true when one says a certificate was refused.</summary>
    private bool DumpVlcLog(string reason, bool write = true)
    {
        string text;
        lock (_vlcLog)
        {
            text = string.Join(Environment.NewLine + "    ", _vlcLog);
            _vlcLog.Clear();
        }
        if (write) Log.Info($"{reason} ({_currentStation?.Name}: {_currentStation?.StreamUrl}){(text.Length > 0 ? Environment.NewLine + "    " + text : "")}");
        return text.Contains("Certificate verification failure", StringComparison.OrdinalIgnoreCase);
    }

    private async void Retry(int gen)
    {
        // While it waits for a station to come back, the log has the first of those tries, not all of them
        bool refused = DumpVlcLog($"Stream problem (attempt {_retries + 1})", write: _retries < MaxRetries || !_waiting);
        if (_started && DateTime.Now - _playingSince > TimeSpan.FromSeconds(30))
        {
            // It has played for a while: whatever happened, it's worth waiting for
            _retries = 0;
            _troubleSince = null;
            _patient = _hasPlayed = true;
        }
        // The PC slept in between: the wait starts over
        if (DateTime.UtcNow - _lastTry > TimeSpan.FromMinutes(2)) _troubleSince = null;
        _lastTry = DateTime.UtcNow;
        _troubleSince ??= DateTime.UtcNow;
        if (_retries >= MaxRetries && (!_patient || DateTime.UtcNow - _troubleSince > Patience))
        {
            Fail(gen, _started || _hasPlayed
                ? "The stream dropped and couldn't be reconnected."
                : "Couldn't connect to this station. It may be offline right now; try the next one.");
            return;
        }
        bool waiting = _waiting = _retries >= MaxRetries;
        if (!waiting) _retries++;
        _statusOverride = !NetworkInterface.GetIsNetworkAvailable() ? "No network connection. Waiting for it…"
            : waiting ? "Reconnecting…" : $"Reconnecting ({_retries}/{MaxRetries})…";
        State = PlaybackState.Connecting;
        OnPropertyChanged(nameof(StatusText));
        _progressAt = DateTime.UtcNow; // (the pause isn't the station being slow)
        int number = ++_pauses;
        // (or at once, when the network comes back)
        var pause = Task.WhenAny(Task.Delay(TimeSpan.FromSeconds(waiting ? PatientPauseSeconds : 1.5 * _retries)), _networkBack.Task);
        if (refused && _streamUrl is { } url)
        {
            // Windows may know the certificate's root when the player doesn't yet (see CertificateCheck)
            bool? trusted = await CertificateCheck.AskWindowsAsync(_http, url);
            Log.Info("The station's security certificate was refused; Windows " +
                     (trusted switch { true => "trusts it, so trying again", false => "doesn't trust it either", null => "couldn't be asked" }));
            if (gen != _requestGen || _disposed) return;
            if (trusted == false)
            {
                Fail(gen, "This station's security certificate isn't valid, so the radio won't connect to it.");
                return;
            }
        }
        await pause;
        if (gen != _requestGen || number != _pauses || _currentStation == null || _disposed) return;
        _started = false;
        _titlesSince = null;
        _progressAt = DateTime.UtcNow;
        StartStream(_currentStation.StreamUrl, gen, direct: true);
    }

    // The network came back: a station waiting for it tries again now (a moment later, once it has an address and names
    // can be looked up)
    private async void OnNetworkChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        Log.Info(e.IsAvailable ? "The network is back" : "The network went away");
        if (!e.IsAvailable) return;
        await Task.Delay(2000).ConfigureAwait(false);
        Interlocked.Exchange(ref _networkBack, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
    }

    /// <summary>
    /// Once a second while a stream connects or buffers. VLC doesn't always give up on a station that stops sending:
    /// it can sit at "Buffering 0%" for a minute or more. One that hasn't got anywhere for a while is started again,
    /// saying "Reconnecting" on the radio, and after the last try the radio says it couldn't connect.
    /// </summary>
    private void CheckStall()
    {
        if (_disposed || !IsBusy || IsLocal || _currentStation == null)
        {
            _stallWatch.Stop();
            return;
        }
        var waited = DateTime.UtcNow - _progressAt;
        if (waited < StallLimit + StallLimitStep * _retries) return;
        _progressAt = DateTime.UtcNow;
        Log.Info($"No progress for {waited.TotalSeconds:0} s while " +
                 (_state == PlaybackState.Buffering ? $"buffering at {_bufferPercent}%" : "connecting") + ", so trying again");
        Retry(_requestGen);
    }

    private void Fail(int gen, string message)
    {
        if (gen != _requestGen) return;
        Interlocked.Increment(ref _requestGen);
        _statusOverride = null;
        ForgetComing();
        NowPlaying = null;
        ErrorMessage = message;
        State = PlaybackState.Error;
        Enqueue(StopCore);
    }

    private void OnMetaChanged(object? sender, MediaMetaChangedEventArgs e)
    {
        if (e.MetadataType != MetadataType.NowPlaying) return;
        int gen = Volatile.Read(ref _activeGen);
        Enqueue(() =>
        {
            if (gen != Volatile.Read(ref _activeGen) || _relay == null || _media is not { } media) return;
            string? title = null;
            double lead = 0;
            try
            {
                title = media.Meta(MetadataType.NowPlaying);
                lead = LeadNow();
            }
            catch { }
            _ui.InvokeAsync(() =>
            {
                if (_disposed || gen != _requestGen) return;
                if (!string.IsNullOrWhiteSpace(title)) _titlesSince ??= _started ? _playingSince.ToUniversalTime() : DateTime.UtcNow;
                SetNowPlaying(title, lead);
            });
        });
    }

    private void SetNowPlaying(string? raw, double lead)
    {
        var title = CleanTitle(raw);
        if (title != null && _currentStation != null &&
            title.Equals(_currentStation.Name, StringComparison.OrdinalIgnoreCase))
            title = null;
        // The first title is of a song that's on already: how far into it isn't known
        var now = DateTime.UtcNow;
        bool first = !(now - _titlesSince > TimeSpan.FromSeconds(1.5));
        if (title == _newestTitle && !(first && _coming.Count > 0)) return;
        _newestTitle = title;
        lead = first ? 0 : Math.Max(0, lead);
        var heardAt = now.AddSeconds(lead);
        if (first || (_coming.Count == 0 && heardAt - now <= Early))
        {
            _coming.Clear();
            ChangeSong(title, heardAt, lead);
            return;
        }
        _coming.Enqueue((title, heardAt, lead));
        if (_coming.Count == 1) WaitForComing();
        if (title != null) TitleComing?.Invoke(this, title);
    }

    private void WaitForComing()
    {
        _comingTimer.Stop();
        if (!_coming.TryPeek(out var next)) return;
        var wait = next.HeardAt - Early - DateTime.UtcNow;
        _comingTimer.Interval = wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        _comingTimer.Start();
    }

    private void ForgetComing()
    {
        _comingTimer.Stop();
        _coming.Clear();
        _newestTitle = null;
    }

    private void ChangeSong(string? title, DateTime heardAt, double lead)
    {
        _titleHeardAt = heardAt;
        _titleLead = lead;
        if (title == _nowPlaying) return;
        NowPlaying = title;
        if (title != null && _currentStation != null)
        {
            _library.AddHistory(_currentStation, title);
            TrackChanged?.Invoke(this, new TrackChangedEventArgs(_currentStation, title));
        }
    }

    private static string? CleanTitle(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var t = string.Join(' ', raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (t is "-" or "_" or "." || t.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return null;
        return t.Length > 300 ? t[..300] : t;
    }

    /// <summary>
    /// What LibVLC is set to: the volume, faded by the sleep timer or alarm, and leveled. LibVLC's volume is cubic
    /// (the sound's amplitude goes with its cube), so a change of g dB multiplies it by 10^(g/60).
    /// </summary>
    private int EffectiveVolume
    {
        get
        {
            if (_isMuted) return 0;
            double v = _volume * _fadeFactor;
            if (_levelGainDb != 0) v = Math.Min(100, v * Math.Pow(10, _levelGainDb / 60));
            return (int)Math.Round(v);
        }
    }

    private void ApplyVolume()
    {
        try { _mp.Volume = EffectiveVolume; } catch { }
    }

    /// <summary>The equalizer settings saved last time, or (from before the equalizer unit) the preset that was chosen.</summary>
    private void RestoreEqualizer()
    {
        var s = _settings.Current;
        if (s.EqualizerBands == null)
        {
            Equalizer.Restore(false, null, 0, false, s.EqualizerFbq, 12, -1, null);
            if (s.EqualizerPreset >= 0) LoadEqualizerPreset(s.EqualizerPreset);
        }
        else
        {
            Equalizer.Restore(s.EqualizerOn, s.EqualizerBands, s.EqualizerLevel, s.EqualizerLowCut, s.EqualizerFbq,
                s.EqualizerRange, s.EqualizerPreset, s.EqualizerPresetName);
        }
        ApplyEqualizer();
    }

    private void OnEqualizerChanged(object? sender, EqualizerChange change)
    {
        var e = Equalizer;
        var s = _settings.Current;
        s.EqualizerFbq = e.Fbq;
        if (change == EqualizerChange.Display)
        {
            _settings.Save();
            return;
        }
        ApplyEqualizer();
        if (_loadingEqualizer) return;

        // With an equalizer for each station, a change while a station plays becomes that station's own
        if (EqualizerPerStation && EqualizerKey(_currentStation) is { } key)
        {
            s.StationEqualizers[key] = new EqualizerSnapshot
            {
                On = e.On, Bands = e.CopyBands(), Level = e.Level, LowCut = e.LowCut, Range = e.Range,
                Preset = e.Preset, PresetName = e.PresetName,
            };
            if (_equalizerKey != key)
            {
                _equalizerKey = key;
                OnPropertyChanged(nameof(HasOwnEqualizer));
            }
            _settings.Save();
            return;
        }
        s.EqualizerOn = e.On;
        s.EqualizerBands = e.CopyBands();
        s.EqualizerLevel = e.Level;
        s.EqualizerLowCut = e.LowCut;
        s.EqualizerRange = e.Range;
        s.EqualizerPreset = e.Preset;
        s.EqualizerPresetName = e.PresetName;
        _settings.Save();
    }

    private sealed record EqualizerSetting(float Preamp, float[]? Amps);

    /// <summary>
    /// Hands the current equalizer to LibVLC. While a fader is being dragged the changes come quickly; the worker only
    /// ever applies the latest one.
    /// </summary>
    private void ApplyEqualizer()
    {
        var e = Equalizer;
        var wanted = new EqualizerSetting(e.VlcPreamp,
            e.On ? Enumerable.Range(0, EqualizerState.BandCount).Select(e.VlcAmp).ToArray() : null);
        Volatile.Write(ref _equalizerWanted, wanted);
        if (Interlocked.Exchange(ref _equalizerQueued, 1) == 1) return;
        Enqueue(() =>
        {
            Interlocked.Exchange(ref _equalizerQueued, 0);
            var w = Volatile.Read(ref _equalizerWanted);
            if (w == null || _disposed) return;
            if (w.Amps == null)
            {
                if (_equalizer == null) return;
                _mp.UnsetEqualizer();
                _equalizer.Dispose();
                _equalizer = null;
                return;
            }
            _equalizer ??= new Equalizer();
            _equalizer.SetPreamp(w.Preamp);
            for (int i = 0; i < w.Amps.Length; i++) _equalizer.SetAmp(w.Amps[i], (uint)i);
            _mp.SetEqualizer(_equalizer);
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkChanged;
        Interlocked.Increment(ref _requestGen);
        _icyCts?.Cancel();
        var shutdown = Task.Run(() =>
        {
            try { _queue.Wait(TimeSpan.FromSeconds(2)); } catch { }
            try { StopCore(); } catch { }
        });
        if (shutdown.Wait(TimeSpan.FromSeconds(3)))
        {
            try
            {
                _mp.Dispose();
                _equalizer?.Dispose();
                _vlc.Dispose();
            }
            catch { }
        }
    }
}
