using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace InternetRadio.Controls;

/// <summary>
/// The lyrics panel: a piece of the radio's stack, as wide as the panel, with a dark window like the analyzer's that
/// shows the song's words (a <see cref="LyricsPanel"/> filled with the lyrics' background). Pointing at it shows a grab
/// bar on its top edge: drag it up to make the panel taller, down to make it shorter, or double-click it for the usual
/// height. Whoever holds the panel sets <see cref="PanelHeight"/> as it's dragged (see <see cref="HeightDragged"/>).
/// </summary>
public sealed class LyricsDeck : Grid
{
    /// <summary>The usual height, and the least and most the grab bar makes it, in the radio's own units.</summary>
    public const double UsualHeight = 150, LeastHeight = 90, MostHeight = 480;
    private const double Bezel = 6;

    private readonly Border _grab, _pill;
    private bool _stretching;
    private double _pressY, _pressHeight, _pixelsPerUnit;

    public LyricsDeck()
    {
        Height = UsualHeight;
        // The same dark frame as the analyzer's window, and its black face
        Children.Add(new Border
        {
            CornerRadius = new CornerRadius(VuMeterDeck.WindowRadius),
            BorderBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0))),
            BorderThickness = new Thickness(1),
            Background = Frozen(new LinearGradientBrush(Color.FromRgb(0x2C, 0x2C, 0x2F), Color.FromRgb(0x0C, 0x0C, 0x0E), 90)),
        });
        Children.Add(new Border
        {
            CornerRadius = new CornerRadius(7),
            BorderBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF))),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(1.5),
            IsHitTestVisible = false,
        });
        var face = new Border { Margin = new Thickness(Bezel), CornerRadius = new CornerRadius(4), Background = Brushes.Black };
        Lyrics = new LyricsPanel
        {
            TextSize = 14,
            ColumnWidth = 540,
            TopRoom = 12,
            FadeSides = false,
            IdleText = "The song's lyrics show here while the radio plays.",
        };
        // The face's rounded corners, which the color behind the words follows
        Lyrics.SizeChanged += (_, e) => Lyrics.Clip = new RectangleGeometry(new Rect(e.NewSize), 4, 4);
        face.Child = Lyrics;
        Children.Add(face);
        _grab = MakeGrab(out _pill);
        Children.Add(_grab);
        AutomationProperties.SetName(this, "Lyrics");
    }

    /// <summary>The words in the panel's window.</summary>
    public LyricsPanel Lyrics { get; }

    /// <summary>The grab bar is being dragged: the height it asks for. Whoever handles it sets <see cref="PanelHeight"/>.</summary>
    public event EventHandler<double>? HeightDragged;

    /// <summary>The grab bar was let go (or double-clicked): <see cref="PanelHeight"/> is the height to keep.</summary>
    public event EventHandler? HeightPicked;

    /// <summary>How tall the panel is, from <see cref="LeastHeight"/> to <see cref="MostHeight"/>.</summary>
    public double PanelHeight
    {
        get => Height;
        set
        {
            double height = Math.Clamp(double.IsFinite(value) ? value : UsualHeight, LeastHeight, MostHeight);
            if (Math.Abs(height - Height) >= 0.01) Height = height;
        }
    }

    /// <summary>While it's being made taller or shorter, the radio keeps the height it was given (not the setting's).</summary>
    public bool IsStretching => _stretching;

    // ------------------------------------------------------------------ the grab bar

    private static readonly Brush GrabFill = Frozen(new SolidColorBrush(Color.FromArgb(0xCC, 0x10, 0x10, 0x13)));
    private static readonly Brush GrabEdge = Frozen(new SolidColorBrush(Color.FromArgb(0x48, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush GrabEdgeLit = Frozen(new SolidColorBrush(Color.FromArgb(0xA0, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush GrabLine = Frozen(new SolidColorBrush(Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush GrabLineLit = Frozen(new SolidColorBrush(Colors.White));

    /// <summary>A small pill with two ridges on the middle of the top edge, as on the analyzer, in a wider strip that's easy to catch.</summary>
    private Border MakeGrab(out Border pill)
    {
        var ridges = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false };
        for (int i = 0; i < 2; i++)
            ridges.Children.Add(new Border { Width = 24, Height = 1.2, Background = GrabLine, Margin = new Thickness(0, i == 0 ? 0 : 2, 0, 0) });
        pill = new Border
        {
            Width = 56, Height = 10, CornerRadius = new CornerRadius(5), Background = GrabFill, BorderBrush = GrabEdge,
            BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0), Child = ridges,
        };
        var grab = new Border
        {
            Width = 90, Height = 20, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top, Cursor = Cursors.SizeNS, Child = pill, Opacity = 0,
            ToolTip = "Drag up to make the lyrics panel taller, down to make it shorter. Double-click for its usual height.",
        };
        AutomationProperties.SetName(grab, "Lyrics panel height");
        var lit = pill;
        void Ink()
        {
            bool on = grab.IsMouseOver || _stretching;
            lit.BorderBrush = on ? GrabEdgeLit : GrabEdge;
            foreach (var ridge in ((Panel)lit.Child).Children.OfType<Border>()) ridge.Background = on ? GrabLineLit : GrabLine;
        }
        grab.MouseEnter += (_, _) => Ink();
        grab.MouseLeave += (_, _) => Ink();
        grab.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (e.ClickCount == 2)
            {
                Pick(UsualHeight);
                HeightPicked?.Invoke(this, EventArgs.Empty);
                return;
            }
            var top = PointToScreen(new Point(0, 0));
            var down = PointToScreen(new Point(0, 100));
            _pixelsPerUnit = Math.Max(0.01, (down.Y - top.Y) / 100);
            _pressY = PointToScreen(e.GetPosition(this)).Y;
            _pressHeight = Height;
            _stretching = true;
            grab.CaptureMouse();
            Ink();
        };
        grab.MouseMove += (_, e) =>
        {
            if (!_stretching || !grab.IsMouseCaptured) return;
            // On screen, so it doesn't matter that the radio moves up as the panel grows
            double y = PointToScreen(e.GetPosition(this)).Y;
            double height = Math.Clamp(_pressHeight + (_pressY - y) / _pixelsPerUnit, LeastHeight, MostHeight);
            if (Math.Abs(height - Height) >= 0.5) Pick(height);
        };
        grab.MouseLeftButtonUp += (_, e) =>
        {
            if (grab.IsMouseCaptured) grab.ReleaseMouseCapture();
            e.Handled = true;
        };
        grab.LostMouseCapture += (_, _) =>
        {
            if (!_stretching) return;
            _stretching = false;
            Ink();
            HeightPicked?.Invoke(this, EventArgs.Empty);
            if (!IsMouseOver) ShowGrab(false);
        };
        return grab;
    }

    private void Pick(double height)
    {
        if (HeightDragged != null) HeightDragged.Invoke(this, height);
        else PanelHeight = height;
    }

    /// <summary>The grab bar fades in while the pointer is over the panel, and out when it leaves.</summary>
    private void ShowGrab(bool show) =>
        _grab.BeginAnimation(OpacityProperty, new DoubleAnimation(show ? 1 : 0, TimeSpan.FromMilliseconds(160)));

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        ShowGrab(true);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (!_stretching) ShowGrab(false);
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
