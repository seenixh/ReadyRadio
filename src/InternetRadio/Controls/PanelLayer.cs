using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using InternetRadio.Services;
using InternetRadio.Services.Visualizer;

namespace InternetRadio.Controls;

/// <summary>
/// What plays on a radio's panel, over the metal: the visualizer, with the Visualizer finish while the radio plays, and
/// the backlight's light, while it shines on the panel. There's one for each radio window, shared by every piece of
/// panel on it (<see cref="BrushedPlate"/>): each shows its own part of one picture the size of the whole window, so
/// the picture runs on from piece to piece, behind the units, as one.
/// </summary>
public sealed class PanelLayer
{
    private static readonly ConditionalWeakTable<Window, PanelLayer> Layers = new();

    /// <summary>The panel layer of the radio in this window.</summary>
    public static PanelLayer For(Window window) => Layers.GetValue(window, w => new PanelLayer(w));

    /// <summary>How strongly the visualizer shows on the panel changed (in Settings or the radio's menu).</summary>
    private static event EventHandler? OpacityChanged;

    /// <summary>Every radio's panel shows the visualizer's new opacity.</summary>
    public static void NotifyOpacityChanged() => OpacityChanged?.Invoke(null, EventArgs.Empty);

    private readonly Window _window;
    private readonly PlayerService _player;
    private Backlight? _light;
    private int _plates;
    private bool _closed;

    // The visualizer's frames, while it plays on the panel
    private IDisposable? _lease;
    private WriteableBitmap? _frames;
    private int _lastFrame = -1;
    private long _beatSlot = -1;
    private bool _rendering, _onBeat;

    private PanelLayer(Window window)
    {
        _window = window;
        _player = App.Instance.Player;
        PanelFinish.Changed += OnSettingsChanged;
        OpacityChanged += OnSettingsChanged;
        Backlight.Changed += OnSettingsChanged;
        _player.PropertyChanged += OnPlayerChanged;
        window.IsVisibleChanged += (_, _) => Update();
        window.StateChanged += (_, _) => Update();
        window.SizeChanged += (_, _) => ReportSize();
        window.Closed += (_, _) => Close();
        if (App.Instance.Visualizer is { } service) service.PropertyChanged += OnServiceChanged;
    }

    /// <summary>
    /// The visualizer's latest frame, while it plays on the panel; its rows are bottom-up (OpenGL's). Null while it
    /// doesn't.
    /// </summary>
    public ImageSource? Visualizer => _lease != null ? _frames : null;

    /// <summary>How strongly the visualizer shows on the panel, over the black metal.</summary>
    public static double VisualizerOpacity
    {
        get
        {
            double v = App.Instance.Settings.Current.PanelVisualizerOpacity;
            return Math.Clamp(double.IsFinite(v) ? v : 0.6, 0.1, 1);
        }
    }

    /// <summary>The backlight's light on the panel (opaque, dark where the light is), while it shines there.</summary>
    public ImageSource? Light => _light?.PanelLight;

    /// <summary>How strongly the light shows over the panel's finish.</summary>
    public static double LightOpacity => Backlight.OpacityOf(App.Instance.Settings.Current);

    /// <summary>What plays on the panel changed: the pieces show it again. A new frame of the same picture doesn't raise it.</summary>
    public event EventHandler? Changed;

    /// <summary>A piece of panel on this radio started showing what plays on it.</summary>
    public void Join()
    {
        _plates++;
        HookLight();
        Update();
    }

    /// <summary>A piece of panel on this radio stopped showing it (it was taken off the radio).</summary>
    public void Leave()
    {
        _plates = Math.Max(0, _plates - 1);
        Update();
    }

    // The radio makes its backlight once it's shown: the panel learns of it when it first needs it
    private void HookLight()
    {
        if (_light != null) return;
        _light = Backlight.For(_window);
        if (_light != null) _light.PanelLightChanged += OnLightChanged;
    }

    private void OnLightChanged(object? sender, EventArgs e) => Changed?.Invoke(this, EventArgs.Empty);

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        Update();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerService.State) or nameof(PlayerService.IsActive)) Update();
    }

    private void OnServiceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(VisualizerService.Error) or nameof(VisualizerService.IsAvailable)) Update();
    }

    /// <summary>
    /// Plays the visualizer on the panel while it has the Visualizer finish, the radio plays and shows, and some piece
    /// of panel is there to show it; otherwise lets it go, so it costs nothing.
    /// </summary>
    private void Update()
    {
        var service = App.Instance.Visualizer;
        bool want = !_closed && _plates > 0 && PanelFinish.Current is { Kind: FinishKind.Visualizer } && _player.IsActive
            && _window.IsVisible && _window.WindowState != WindowState.Minimized && service is { IsAvailable: true };
        if (want == (_lease != null)) return;
        if (want)
        {
            _lease = service!.Attach(this);
            // On the see-through radio, every new frame makes Windows redraw the whole window: frames come on the
            // radio's drawing rhythm, with its meters and analyzer (see VisualizerView)
            _onBeat = _window.AllowsTransparency;
            service.SetClientOnBeat(this, _onBeat);
            ReportSize();
            if (!_rendering)
            {
                CompositionTarget.Rendering += OnRendering;
                _rendering = true;
            }
        }
        else
        {
            _lease!.Dispose();
            _lease = null;
            _frames = null;
            _lastFrame = -1;
            if (_rendering)
            {
                CompositionTarget.Rendering -= OnRendering;
                _rendering = false;
            }
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Frames half the window's size in device pixels: the panel shows only in the gaps between the units, and behind
    /// an opacity, so a finer picture would cost more for nothing seen. (A bigger view of the visualizer elsewhere
    /// gets the bigger frames it asks for, which the panel shares.)
    /// </summary>
    private void ReportSize()
    {
        if (_lease == null || _window.ActualWidth < 1) return;
        double sx = 1, sy = 1;
        if (PresentationSource.FromVisual(_window)?.CompositionTarget is { } target)
        {
            sx = target.TransformToDevice.M11;
            sy = target.TransformToDevice.M22;
        }
        App.Instance.Visualizer?.SetClientSize(this, (int)Math.Round(_window.ActualWidth * sx / 2), (int)Math.Round(_window.ActualHeight * sy / 2));
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var service = App.Instance.Visualizer;
        if (service == null || _lease == null) return;
        if (_onBeat && !DrawClock.Tick(e, ref _beatSlot)) return;
        var before = _frames;
        if (service.CopyFrame(ref _lastFrame, ref _frames) && !ReferenceEquals(before, _frames))
            Changed?.Invoke(this, EventArgs.Empty);
        // The next frame, ready for the next beat
        if (_onBeat) service.RequestFrame();
    }

    private void Close()
    {
        _closed = true;
        Update();
        PanelFinish.Changed -= OnSettingsChanged;
        OpacityChanged -= OnSettingsChanged;
        Backlight.Changed -= OnSettingsChanged;
        _player.PropertyChanged -= OnPlayerChanged;
        if (App.Instance.Visualizer is { } service) service.PropertyChanged -= OnServiceChanged;
        if (_light != null) _light.PanelLightChanged -= OnLightChanged;
        Layers.Remove(_window);
    }
}
