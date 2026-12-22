using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using InternetRadio.Services;

namespace InternetRadio.Controls;

/// <summary>
/// The words of the song that's playing: text in a column down the middle, on a band of color (dark unless another is
/// chosen), scrolled with the mouse wheel or by dragging. With auto-scroll on, a music file's synced lyrics light the
/// line being sung and keep it in the middle; a station's scroll on their own, keeping pace with the song (its synced
/// times, or its length) or at a chosen speed. Scroll by hand and they wait a few seconds before going on. Their color,
/// size, font and background are the user's (see <see cref="LyricsService.ChangeStyle"/>). It uses no effects
/// (shadows, masks): the radio is see-through, so they would cost something on every frame of the visualizer under it.
/// </summary>
public sealed class LyricsPanel : Grid
{
    public static readonly DependencyProperty TextSizeProperty = DependencyProperty.Register(nameof(TextSize), typeof(double),
        typeof(LyricsPanel), new PropertyMetadata(12.5, (d, _) => ((LyricsPanel)d).Rebuild()));

    public static readonly DependencyProperty ColumnWidthProperty = DependencyProperty.Register(nameof(ColumnWidth), typeof(double),
        typeof(LyricsPanel), new PropertyMetadata(380.0, (d, _) => ((LyricsPanel)d).Fit()));

    public static readonly DependencyProperty TopRoomProperty = DependencyProperty.Register(nameof(TopRoom), typeof(double),
        typeof(LyricsPanel), new PropertyMetadata(12.0, (d, _) => ((LyricsPanel)d).Fit()));

    public static readonly DependencyProperty FadeSidesProperty = DependencyProperty.Register(nameof(FadeSides), typeof(bool),
        typeof(LyricsPanel), new PropertyMetadata(true, (d, _) => ((LyricsPanel)d).Fit()));

    public static readonly DependencyProperty IdleTextProperty = DependencyProperty.Register(nameof(IdleText), typeof(string),
        typeof(LyricsPanel), new PropertyMetadata(null, (d, _) => ((LyricsPanel)d).Rebuild()));

    // Scrolls the lyrics as it's animated (a ScrollViewer's offset can't be animated itself)
    private static readonly DependencyProperty OffsetProperty = DependencyProperty.Register("Offset", typeof(double),
        typeof(LyricsPanel), new PropertyMetadata(0.0, (d, e) => ((LyricsPanel)d)._scroll.ScrollToVerticalOffset((double)e.NewValue)));

    private static readonly TimeSpan FollowAgain = TimeSpan.FromSeconds(4);
    /// <summary>At a chosen speed, the words wait this long after they show before they start to move.</summary>
    private static readonly TimeSpan CrawlLead = TimeSpan.FromSeconds(8);
    /// <summary>The speed used to keep pace with a song whose length isn't known, in lines a minute.</summary>
    private const double UsualPace = 15;
    /// <summary>The line being sung (or reached) sits this far down the lyrics.</summary>
    private const double Reading = 0.45;

    private readonly Border _band = new() { IsHitTestVisible = false };
    private readonly ScrollViewer _scroll;
    private readonly StackPanel _column = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _message = new()
    {
        TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly List<TextBlock> _lines = new();   // one for each of the service's lines
    private readonly DispatcherTimer _crawl;
    private LyricsService? _service;
    private int _lit = -1;
    private DateTime _scrolledByHand = DateTime.MinValue;
    private Point? _dragFrom;
    private double _dragOffset;
    private bool _dragged;

    // A chosen speed: where the crawl started from, and when
    private double _crawlFrom;
    private DateTime _crawlSince;
    // Scrolled by hand since the lyrics last moved on their own
    private bool _handScrolled;

    // The words' colors, in their strengths, and the band's
    private Brush _words = Brushes.White, _litBrush = Brushes.White, _waiting = Brushes.White, _faint = Brushes.White;
    private Color _bandColor = Color.FromArgb(0x99, 0, 0, 0);

    public LyricsPanel()
    {
        // The whole panel takes the wheel and drags, not only the words
        Background = Brushes.Transparent;
        ClipToBounds = true;
        _scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            CanContentScroll = false,
            PanningMode = PanningMode.VerticalOnly,
            Focusable = false,
            Content = _column,
        };
        Children.Add(_band);
        Children.Add(_scroll);
        Children.Add(_message);
        _crawl = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(1000 / 30.0) };
        _crawl.Tick += (_, _) => Crawl();
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
        SizeChanged += (_, _) => Fit();
        OnScreen.Watch(this, () =>
        {
            UpdateCrawl();
            if (OnScreen.Is(this)) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => FollowLine(animate: false));
        });
    }

    /// <summary>The size of the words this place gives them, before the size chosen for the lyrics.</summary>
    public double TextSize
    {
        get => (double)GetValue(TextSizeProperty);
        set => SetValue(TextSizeProperty, value);
    }

    /// <summary>The widest the column of words gets.</summary>
    public double ColumnWidth
    {
        get => (double)GetValue(ColumnWidthProperty);
        set => SetValue(ColumnWidthProperty, value);
    }

    /// <summary>Room above the first line (for the keys over it).</summary>
    public double TopRoom
    {
        get => (double)GetValue(TopRoomProperty);
        set => SetValue(TopRoomProperty, value);
    }

    /// <summary>
    /// On a wide screen the band behind the words fades out at its sides, so the visualizer still fills the rest. A
    /// panel of the lyrics' own is filled with it instead.
    /// </summary>
    public bool FadeSides
    {
        get => (bool)GetValue(FadeSidesProperty);
        set => SetValue(FadeSidesProperty, value);
    }

    /// <summary>What to say while nothing is playing, or null for nothing.</summary>
    public string? IdleText
    {
        get => (string?)GetValue(IdleTextProperty);
        set => SetValue(IdleTextProperty, value);
    }

    /// <summary>The words' size here: this place's, times the size chosen.</summary>
    private double Size => TextSize * Math.Clamp(App.Instance.Settings.Current.LyricsSize, 0.5, 3);

    private static bool AutoScroll => App.Instance.Settings.Current.LyricsAutoScroll;

    private void Attach()
    {
        if (_service != null) return;
        _service = App.Instance.Lyrics;
        _service.Changed += OnChanged;
        _service.StyleChanged += OnStyleChanged;
        _service.PropertyChanged += OnServiceChanged;
        Rebuild();
    }

    private void Detach()
    {
        if (_service == null) return;
        _service.Changed -= OnChanged;
        _service.StyleChanged -= OnStyleChanged;
        _service.PropertyChanged -= OnServiceChanged;
        _service = null;
        UpdateCrawl();
    }

    private void OnChanged(object? sender, EventArgs e) => Rebuild();

    /// <summary>Restyled (or the auto-scroll changed): the words are drawn again, staying where they were scrolled to.</summary>
    private void OnStyleChanged(object? sender, EventArgs e)
    {
        double at = _scroll.ScrollableHeight > 0 ? _scroll.VerticalOffset / _scroll.ScrollableHeight : 0;
        Rebuild();
        if (at <= 0 || _scroll.Visibility != Visibility.Visible) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (_service is { Follows: true } && AutoScroll) return;
            ScrollTo(at * _scroll.ScrollableHeight, animate: false);
            _crawlFrom = _scroll.VerticalOffset;
            _crawlSince = DateTime.UtcNow;
        });
    }

    private void OnServiceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LyricsService.CurrentLine)) Light(_service?.CurrentLine ?? -1);
    }

    // ------------------------------------------------------------------ the look

    /// <summary>The words' colors and font, and the band's color, from the settings.</summary>
    private void ApplyStyle()
    {
        var s = App.Instance.Settings.Current;
        double opacity = Math.Clamp(s.LyricsBackgroundOpacity, 0, 1);
        var (text, back) = ColorsFor(s.LyricsColor, s.LyricsBackground, opacity, App.Instance.AlbumArt.Accent);
        _words = Frozen(new SolidColorBrush(RadioText.WithAlpha(text, 0xEB)));
        _litBrush = Frozen(new SolidColorBrush(RadioText.WithAlpha(text, 0xFF)));
        _waiting = Frozen(new SolidColorBrush(RadioText.WithAlpha(text, 0x80)));
        _faint = Frozen(new SolidColorBrush(RadioText.WithAlpha(text, 0x99)));
        _message.Foreground = _faint;

        _bandColor = RadioText.WithAlpha(back, (byte)Math.Round(opacity * 255));

        if (string.IsNullOrWhiteSpace(s.LyricsFont)) ClearValue(TextElement.FontFamilyProperty);
        else TextElement.SetFontFamily(this, new FontFamily(s.LyricsFont));
    }

    /// <summary>
    /// The words' color and the band's for these choices (a color, "Album" or nothing for the usual white on black).
    /// The cover's color is shaded to stand apart from the other: light words on a dark band, dark words on a light
    /// band someone chose, and a light band behind dark words.
    /// </summary>
    public static (Color Text, Color Back) ColorsFor(string? textSpec, string? backSpec, double opacity, Color accent)
    {
        Color? chosenText = LyricsService.IsAlbum(textSpec) ? null : RadioText.TryParse(textSpec, out var t) ? t : Colors.White;
        Color? chosenBack = LyricsService.IsAlbum(backSpec) ? null : RadioText.TryParse(backSpec, out var b) ? b : Colors.Black;
        bool lightBand = chosenBack is { } band && Luma(band) > 0.5 && opacity >= 0.5;
        var text = chosenText ?? (lightBand ? AtMost(accent, 0.28) : AtLeast(accent, 0.78));
        var back = chosenBack ?? (Luma(text) < 0.4 ? AtLeast(accent, 0.88) : AtMost(accent, 0.09));
        return (text, back);
    }

    private static double Luma(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255;

    /// <summary>A color made at least this light (0 to 1), by mixing in white: the same hue, paler.</summary>
    private static Color AtLeast(Color c, double least)
    {
        double l = Luma(c);
        return l >= least ? c : Mix(c, Colors.White, (least - l) / (1 - l));
    }

    /// <summary>A color made at most this light (0 to 1), by mixing in black: the same hue, deeper.</summary>
    private static Color AtMost(Color c, double most)
    {
        double l = Luma(c);
        return l <= most ? c : Mix(c, Colors.Black, (l - most) / l);
    }

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

    // ------------------------------------------------------------------ the words

    private void Rebuild()
    {
        ApplyStyle();
        _column.Children.Clear();
        _lines.Clear();
        _lit = -1;
        _target = null;
        _handScrolled = false;
        SetValue(OffsetProperty, 0.0);
        BeginAnimation(OffsetProperty, null);
        _scroll.ScrollToVerticalOffset(0);
        _crawlFrom = 0;
        _crawlSince = DateTime.UtcNow + CrawlLead;
        var s = _service;
        if (s == null)
        {
            UpdateCrawl();
            return;
        }
        double size = Size;

        if (s.State != LyricsState.Found)
        {
            _scroll.Visibility = Visibility.Collapsed;
            _message.Visibility = Visibility.Visible;
            _message.FontSize = size * 0.92;
            _message.Inlines.Clear();
            if (s.State == LyricsState.Off)
                _message.Inlines.Add(new Run(IdleText ?? ""));
            else
            {
                if (s.Song is { } song && s.State != LyricsState.NoSong)
                {
                    _message.Inlines.Add(new Run(song) { FontWeight = FontWeights.SemiBold, Foreground = _words });
                    _message.Inlines.Add(new LineBreak());
                }
                _message.Inlines.Add(new Run(s.Message ?? ""));
            }
            Fit();
            UpdateCrawl();
            return;
        }

        _message.Visibility = Visibility.Collapsed;
        _scroll.Visibility = Visibility.Visible;
        bool follow = s.Follows && AutoScroll;
        // Which song these are the words of, since a station's title can change a little before or after the song
        _column.Children.Add(new TextBlock
        {
            Text = s.Song,
            FontSize = size * 0.85,
            FontWeight = FontWeights.SemiBold,
            Foreground = _faint,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, size),
        });
        foreach (var line in s.Lines)
        {
            var block = new TextBlock
            {
                Text = line.Text,
                FontSize = size,
                Foreground = s.Follows ? _waiting : _words,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 0, 0, size * 0.3),
            };
            // A blank line is a pause between verses
            if (line.Text.Length == 0) block.Height = size * 0.5;
            _lines.Add(block);
            _column.Children.Add(block);
        }
        _column.Children.Add(new TextBlock
        {
            Text = "Lyrics from LRCLIB",
            FontSize = size * 0.75,
            Foreground = _faint,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, size * 0.9, 0, 0),
        });
        Fit();
        UpdateCrawl();
        if (!s.Follows) return;
        Light(s.CurrentLine);
        // Once the lines are laid out, the one being sung moves to the middle
        if (follow) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => FollowLine(animate: false));
    }

    /// <summary>Lights the line being sung, and with auto-scroll keeps it in the middle unless the lyrics were just scrolled by hand.</summary>
    private void Light(int index)
    {
        if (_lit >= 0 && _lit < _lines.Count) _lines[_lit].Foreground = _waiting;
        _lit = index;
        if (index < 0 || index >= _lines.Count) return;
        _lines[index].Foreground = _litBrush;
        if (AutoScroll && DateTime.UtcNow - _scrolledByHand > FollowAgain) FollowLine(animate: true);
    }

    private void FollowLine(bool animate)
    {
        if (!IsVisible || !AutoScroll || _lit < 0 || _lit >= _lines.Count || _service is not { Follows: true }) return;
        var line = _lines[_lit];
        if (line.ActualHeight <= 0) return;
        double y = line.TranslatePoint(new Point(0, 0), _column).Y + _column.Margin.Top;
        ScrollTo(y + line.ActualHeight / 2 - _scroll.ViewportHeight * Reading, animate);
    }

    /// <summary>The column's width and room around it, and the band under it.</summary>
    private void Fit()
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        double size = Size;
        double column = Math.Max(0, Math.Min(ColumnWidth, w - 2 * Math.Max(12, size)));
        _column.Width = column;
        _message.MaxWidth = column;
        // Room below the last line, so it can be scrolled up to the middle
        _column.Margin = new Thickness(0, TopRoom, 0, Math.Max(size * 2, h * Reading));

        // The band darkens (or colors) what's under the words. On a wide screen it fades out at its sides, so the
        // visualizer still fills the rest; on a narrow one, or a panel of the lyrics' own, it covers it all.
        double half = column / 2 + size * 1.6, fade = size * 3;
        if (!FadeSides || w - 2 * half < fade)
        {
            _band.Background = Frozen(new SolidColorBrush(_bandColor));
            return;
        }
        double c = w / 2;
        var clear = Color.FromArgb(0, _bandColor.R, _bandColor.G, _bandColor.B);
        _band.Background = Frozen(new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0),
            GradientStops =
            {
                new GradientStop(clear, Math.Max(0, (c - half - fade) / w)),
                new GradientStop(_bandColor, (c - half) / w),
                new GradientStop(_bandColor, (c + half) / w),
                new GradientStop(clear, Math.Min(1, (c + half + fade) / w)),
            },
        });
    }

    // ------------------------------------------------------------------ scrolling by themselves

    /// <summary>A station's lyrics scroll on their own while they're shown and auto-scroll is on.</summary>
    private void UpdateCrawl()
    {
        bool run = _service is { State: LyricsState.Found, Follows: false } && AutoScroll && OnScreen.Is(this) && _lines.Count > 0;
        if (run == _crawl.IsEnabled) return;
        if (run) _crawl.Start();
        else _crawl.Stop();
    }

    /// <summary>
    /// Moves the lyrics on: to where the song should be by now (paced by its synced times, or spread over its length),
    /// or at the chosen speed. They move in half-pixel steps, so the radio redraws only as often as they really move.
    /// </summary>
    private void Crawl()
    {
        if (_service == null || _scroll.ViewportHeight <= 0 || _lines.Count == 0 || _lines[0].ActualHeight <= 0) return;
        var now = DateTime.UtcNow;
        if (now - _scrolledByHand < FollowAgain || _dragFrom != null) return;
        if (_target != null) return; // a glide is on its way
        double speed = App.Instance.Settings.Current.LyricsScrollSpeed;
        bool back = _handScrolled;
        _handScrolled = false;
        double to;
        if (speed <= 0)
        {
            to = Math.Clamp(OffsetFor(LineAt(_service.SongSeconds)), 0, Math.Max(0, _scroll.ScrollableHeight));
            // Back from a scroll by hand: glide back to the song, then follow it
            if (back)
            {
                ScrollTo(to, animate: true);
                return;
            }
        }
        else
        {
            // Back from a scroll by hand: carry on from there
            if (back)
            {
                _crawlFrom = _scroll.VerticalOffset;
                _crawlSince = now;
            }
            // A line's height, more or less, times the lines a minute
            double pitch = Size * 1.33 + Size * 0.3;
            to = _crawlFrom + Math.Max(0, (now - _crawlSince).TotalSeconds) * speed / 60 * pitch;
        }
        to = Math.Clamp(to, 0, Math.Max(0, _scroll.ScrollableHeight));
        if (Math.Abs(to - _scroll.VerticalOffset) < 0.5) return;
        StopScrolling();
        _scroll.ScrollToVerticalOffset(to);
    }

    /// <summary>
    /// How far into the lyrics the song is, in lines (2.5 is halfway from the third line to the fourth), at
    /// <paramref name="seconds"/> into it: by the lines' times when they're synced; otherwise spread over the song's
    /// length, past the start and before the end; or, without that, at a usual pace after a moment.
    /// </summary>
    private double LineAt(double seconds)
    {
        var lines = _service!.Lines;
        int n = lines.Count;
        if (n == 0) return 0;
        if (lines[0].Time != null)
        {
            if (seconds <= (lines[0].Time ?? 0)) return 0;
            for (int i = 0; i < n - 1; i++)
            {
                double from = lines[i].Time ?? 0, to = lines[i + 1].Time ?? from;
                if (seconds < to) return i + (to > from ? (seconds - from) / (to - from) : 0);
            }
            return n - 1;
        }
        if (_service.Duration is { } length && length > 30)
            return Math.Clamp((seconds - length * 0.06) / (length * 0.86), 0, 1) * (n - 1);
        return Math.Clamp((seconds - 10) * UsualPace / 60, 0, n - 1);
    }

    /// <summary>The scroll that puts a place in the lyrics (in lines, as <see cref="LineAt"/> gives) at the reading height.</summary>
    private double OffsetFor(double line)
    {
        int i = (int)Math.Floor(Math.Clamp(line, 0, _lines.Count - 1));
        double Middle(int k) => _lines[k].TranslatePoint(new Point(0, 0), _column).Y + _column.Margin.Top + _lines[k].ActualHeight / 2;
        double y = Middle(i);
        if (i + 1 < _lines.Count) y += (Middle(i + 1) - y) * (line - i);
        return y - _scroll.ViewportHeight * Reading;
    }

    // ------------------------------------------------------------------ scrolling by hand

    /// <summary>Scrolls by a turn of the mouse wheel (also when the wheel is turned over the keys above the lyrics).</summary>
    public void Wheel(int delta)
    {
        if (_scroll.Visibility != Visibility.Visible) return;
        _scrolledByHand = DateTime.UtcNow;
        _handScrolled = true;
        ScrollTo((_target ?? _scroll.VerticalOffset) - delta / 120.0 * Size * 4.2, animate: true);
    }

    private double? _target;

    private void ScrollTo(double offset, bool animate)
    {
        offset = Math.Clamp(offset, 0, Math.Max(0, _scroll.ScrollableHeight));
        _target = offset;
        if (!animate)
        {
            StopScrolling();
            _scroll.ScrollToVerticalOffset(offset);
            _target = null;
            return;
        }
        var anim = new DoubleAnimation(_scroll.VerticalOffset, offset, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        anim.Completed += (_, _) =>
        {
            if (_target == offset) _target = null;
        };
        BeginAnimation(OffsetProperty, anim);
    }

    /// <summary>
    /// Stops a scroll on its way. Its offset is set where the lyrics are first, so they stay there (without, the offset
    /// would fall back to its old value as the animation goes, and scroll the lyrics there).
    /// </summary>
    private void StopScrolling()
    {
        SetValue(OffsetProperty, _scroll.VerticalOffset);
        BeginAnimation(OffsetProperty, null);
    }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        base.OnPreviewMouseWheel(e);
        // Ctrl and the wheel resize the radio
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
        Wheel(e.Delta);
        e.Handled = true;
    }

    // A drag scrolls the lyrics (instead of moving the radio). A double-click still does what it does on the screen.
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.ClickCount != 1 || _scroll.Visibility != Visibility.Visible || _scroll.ScrollableHeight <= 0) return;
        _dragFrom = e.GetPosition(this);
        _dragOffset = _scroll.VerticalOffset;
        _dragged = false;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragFrom is not { } from || !IsMouseCaptured) return;
        double dy = e.GetPosition(this).Y - from.Y;
        if (!_dragged && Math.Abs(dy) < 3) return;
        _dragged = true;
        _scrolledByHand = DateTime.UtcNow;
        _handScrolled = true;
        StopScrolling();
        _target = null;
        _scroll.ScrollToVerticalOffset(Math.Clamp(_dragOffset - dy, 0, _scroll.ScrollableHeight));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragFrom == null) return;
        _dragFrom = null;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _dragFrom = null;
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
