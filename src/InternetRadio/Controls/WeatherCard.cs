using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using InternetRadio.Infrastructure;
using InternetRadio.Services;
using Clock = InternetRadio.Infrastructure.Clock;

namespace InternetRadio.Controls;

/// <summary>
/// The local forecast in the modern radio's album art window while the weather plays, a page at a time: first the
/// conditions now with the moon's phase beside them, over the next five days by day and by night in icons and
/// temperatures, then the forecast a part at a time ("Tonight", "Saturday", …) in the weather service's own words, as the
/// weather radio reads it. A page has as many parts as fit whole, and a part too long for one page goes on over the next.
/// On a card bigger than usual (with more than 20 presets on the radio) the words can be a little bigger. A page stays
/// until it's turned: with the arrows at the bottom, the wheel, or a click on a dot. The town and any alert stay at the
/// top.
/// Its sky is colored for the weather, by day or by night, or for an alert: yellow, or red for a severe one.
/// </summary>
public sealed class WeatherCard : Grid
{
    private const int MaxPeriods = 14;
    // The forecast's words, at the usual size (see RoomChanged)
    private const double WordsSize = 13, WordsLine = 17;
    // How many points bigger they are on a card twice the usual size
    private const double WordsGrow = 3.4;
    // How strong the softer and dimmer words are, against the ink
    private const double Soft = 0.82, Dim = 0.62;

    /// <summary>The colors for the words, the dots and the alert's strip, on a sky of one kind.</summary>
    private sealed record Palette(Brush Ink, Brush DayName, Brush NightName, Brush DotOn, Brush DotOff, Brush? Strip);

    // White on the weather's skies, and on a severe alert's red (where the alert's own red strip goes dark)
    private static readonly Palette OnSky = new(Solid(0xF4FFFFFF), Solid(0xFFFFE29C), Solid(0xFFB8CCFF), Solid(0xE0FFFFFF), Solid(0x48FFFFFF), null);
    private static readonly Palette OnRed = OnSky with { Strip = Solid(0x5C000000) };
    // Dark on an alert's yellow, to be read
    private static readonly Palette OnYellow = new(Solid(0xFF231B06), Solid(0xFF6E3600), Solid(0xFF1E3570), Solid(0xE0231B06), Solid(0x52231B06), Solid(0xFF2E2404));

    private static readonly Brush RedSky = Gradient(0xC62A22, 0x5A0D0B);
    // The pale moon, sun and clouds would fade into the yellow: a soft shadow sets them off
    private static readonly System.Windows.Media.Effects.DropShadowEffect IconShadow =
        Frozen(new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, ShadowDepth = 0, BlurRadius = 7, Opacity = 0.5 });
    private static readonly Brush YellowSky = Gradient(0xF7CD45, 0xD59B14);
    private static readonly FontFamily Ui = new("Segoe UI");
    private static readonly FontFamily Light = new("Segoe UI Light");
    private static readonly FontFamily Glyphs = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly Typeface WordsFace = new(Ui, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Regex Sentences = new(@"(?<=[.!?])\s+", RegexOptions.Compiled);

    // Every word on the card in the ink's color, to change with the sky
    private readonly List<TextBlock> _inked = new();

    // The top, on every page: the town, and on the right when it was reported (first page) or the temperature now
    private readonly TextBlock _place, _time, _miniTemp;
    private readonly Image _miniIcon = new() { Width = 16, Height = 16, Margin = new Thickness(0, -2, 2, -2) };
    private readonly StackPanel _mini = new() { Orientation = Orientation.Horizontal };
    private readonly Border _alert = new() { CornerRadius = new CornerRadius(3), Padding = new Thickness(5, 1, 5, 2), Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock _alertText = new() { FontFamily = Ui, FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White };

    // The first page: the conditions now
    private readonly Image _icon = new() { Width = 44, Height = 44 };
    private readonly TextBlock _temp, _sky;
    // The moon tonight, on the right of them: its face and its phase's name, on two lines (sized to leave the facts under
    // them their room)
    private readonly Image _moon = new() { Width = 36, Height = 36, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _moonName, _moonFull;
    private readonly StackPanel _moonPart = new() { VerticalAlignment = VerticalAlignment.Top, Background = Brushes.Transparent };
    private const double MoonGap = 22;
    // What's under the moon's name goes on beside the first facts, which are short: the wind, which can be long, has the
    // whole width under them (or no room, with an alert showing)
    private const double FactRow = 16;
    private List<(string Label, string Value)> _factList = new();
    private int _factsFit = -1;
    private readonly Grid _facts = new() { Margin = new Thickness(1, 2, 0, 0), VerticalAlignment = VerticalAlignment.Top };
    // The facts take the room between the conditions and the days: the last that don't fit (with an alert showing) go
    private readonly Border _factsRoom = new() { ClipToBounds = true };
    private readonly DockPanel _nowPage = new();
    // The conditions and the moon, in the middle of the page's width
    private readonly Grid _now = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(-3, 0, -3, 0) };
    private readonly StackPanel _reading = new() { VerticalAlignment = VerticalAlignment.Center };
    // The size it's laid out for, with up to 20 presets on the radio. With more, the picture is bigger, and the first page
    // grows with it.
    private const double UsualSize = 212;

    // At the first page's foot, the next five days: a column a day, its name, then its day's and its night's icon and
    // temperature (the day's gone by tonight: only the night)
    private const int Days = 5;
    private readonly Grid _days = new() { Margin = new Thickness(-2, 3, -2, 0) };
    private readonly List<Image> _dayIcons = new();
    private readonly List<(TextBlock Text, bool Day)> _dayTemps = new();

    // A page of the forecast: the parts of it that fit, one under the other
    private readonly DockPanel _periodPage = new();
    private readonly List<PartView> _parts = new();
    // How big the words are, their lines, and the space between two parts, for the card's size
    private double _wordsSize = WordsSize, _wordsLine = WordsLine, _partsGap = 6;

    private readonly Grid _pageArea = new() { Margin = new Thickness(0, 4, 0, 0), ClipToBounds = true };
    // The bottom: back, a dot for each page (the conditions now, then the forecast's) to go to it, on
    private readonly StackPanel _dots = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _back, _next;
    private readonly DockPanel _content = new() { Margin = new Thickness(10, 7, 10, 4) };
    private readonly StackPanel _messagePanel = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 16, 0), Visibility = Visibility.Collapsed };
    private readonly Image _messageIcon = new() { Width = 44, Height = 44, Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBlock _message;
    private WeatherReportService? _service;
    private WeatherAlertService? _alerts;
    private WeatherReport? _report;
    private WeatherAlert? _shownAlert;
    private Palette _palette = OnSky;
    private (WeatherSky Kind, bool Day) _weather = (WeatherSky.Clear, false);

    // The pages: the conditions now (no pieces), then the forecast's parts, each whole on a page, or in pieces over as many
    // as its words need
    private readonly record struct Piece(int Period, string Words, bool GoesOn = false);
    private readonly record struct Page(IReadOnlyList<Piece> Pieces)
    {
        /// <summary>The part it starts with: -1 for the conditions now.</summary>
        public int Period => Pieces.Count == 0 ? -1 : Pieces[0].Period;

        public bool Has(int period) => Period == period || Pieces.Any(p => p.Period == period);
    }

    private readonly List<Page> _pages = new();
    // The pages with a dot: all but those that go on with the part before them
    private readonly List<int> _stops = new();
    private int _at;
    private bool _hasNow;
    private Size _room;

    public WeatherCard()
    {
        ClipToBounds = true;
        AutomationProperties.SetName(this, "Local forecast");
        _place = Inked(10.5, Soft, FontWeights.SemiBold);
        _time = Inked(10, Dim, FontWeights.Normal);
        _miniTemp = Inked(10.5, 1, FontWeights.SemiBold);
        _temp = Inked(38, 1, FontWeights.Light);
        _sky = Inked(13, 1, FontWeights.SemiBold);
        _moonName = Inked(11.5, 0.92, FontWeights.SemiBold);
        _moonName.TextAlignment = TextAlignment.Center;
        _moonName.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        _moonFull = Inked(11, Soft, FontWeights.Normal);
        _moonFull.TextAlignment = TextAlignment.Center;
        _moonFull.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        RenderOptions.SetBitmapScalingMode(_moon, BitmapScalingMode.HighQuality);
        _message = Inked(12, Soft, FontWeights.Normal);
        _message.TextWrapping = TextWrapping.Wrap;
        _message.TextAlignment = TextAlignment.Center;

        // The top
        var top = new DockPanel();
        _mini.Children.Add(_miniIcon);
        _mini.Children.Add(_miniTemp);
        var topRight = new Grid { Margin = new Thickness(6, 0, 0, 0) };
        topRight.Children.Add(_time);
        topRight.Children.Add(_mini);
        DockPanel.SetDock(topRight, Dock.Right);
        _place.TextTrimming = TextTrimming.CharacterEllipsis;
        top.Children.Add(topRight);
        top.Children.Add(_place);
        _alertText.TextTrimming = TextTrimming.CharacterEllipsis;
        _alert.Child = _alertText;
        _alert.Visibility = Visibility.Collapsed;

        // Now: the sky's icon and the temperature, over the sky in words, and the moon; then what it feels like, the wind
        // and humidity. The conditions and the moon sit together in the middle, with a gap between them.
        _now.ColumnDefinitions.Add(new ColumnDefinition());
        _now.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var figures = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        _temp.FontFamily = Light;
        _temp.Margin = new Thickness(6, -8, 0, -4);
        _icon.Margin = new Thickness(0, -2, 0, -2);
        _sky.TextAlignment = TextAlignment.Center;
        _sky.TextWrapping = TextWrapping.Wrap;
        _sky.TextTrimming = TextTrimming.CharacterEllipsis;
        _sky.MaxHeight = 36;
        figures.Children.Add(_icon);
        figures.Children.Add(_temp);
        _reading.Children.Add(figures);
        _reading.Children.Add(_sky);
        _now.Children.Add(_reading);
        _moonPart.Children.Add(_moon);
        _moonPart.Children.Add(_moonName);
        _moonPart.Children.Add(_moonFull);
        Grid.SetColumn(_moonPart, 1);
        _now.Children.Add(_moonPart);
        _facts.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _facts.ColumnDefinitions.Add(new ColumnDefinition());
        _factsRoom.Child = _facts;
        _factsRoom.SizeChanged += (_, _) => FitFacts();
        for (int i = 0; i < Days; i++) _days.ColumnDefinitions.Add(new ColumnDefinition());
        DockPanel.SetDock(_days, Dock.Bottom);
        DockPanel.SetDock(_now, Dock.Top);
        _nowPage.Children.Add(_days);
        _nowPage.Children.Add(_now);
        _nowPage.Children.Add(_factsRoom);
        SizeChanged += (_, _) => FillPage();
        foreach (var part in new FrameworkElement[] { _nowPage, _now, _reading, _moonPart, _facts, _days }) part.SizeChanged += (_, _) => FillPage();

        // The room for a page decides where a long part goes on to the next page, and how many parts it has
        _pageArea.SizeChanged += (_, e) => RoomChanged(e.NewSize);
        _periodPage.Visibility = Visibility.Hidden;
        _pageArea.Children.Add(_nowPage);
        _pageArea.Children.Add(_periodPage);

        // The bottom
        _back = Arrow("", "Previous page of the forecast", -1);
        _next = Arrow("", "Next page of the forecast", 1);
        var bottom = new Grid { Margin = new Thickness(-5, 3, -5, 0) };
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottom.ColumnDefinitions.Add(new ColumnDefinition());
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_dots, 1);
        Grid.SetColumn(_next, 2);
        bottom.Children.Add(_back);
        bottom.Children.Add(_dots);
        bottom.Children.Add(_next);

        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(_alert, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        _content.Children.Add(top);
        _content.Children.Add(_alert);
        _content.Children.Add(bottom);
        _content.Children.Add(_pageArea);
        Children.Add(_content);

        // While there's no report: why, under a cloud
        _messageIcon.Source = WeatherIcons.For(WeatherSky.Cloudy, day: true);
        _messagePanel.Children.Add(_messageIcon);
        _messagePanel.Children.Add(_message);
        Children.Add(_messagePanel);

        IsVisibleChanged += (_, _) => Attach(IsVisible);
        Unloaded += (_, _) => Attach(false);
        Paint();
    }

    /// <summary>Goes forward a page (or back, for a negative step).</summary>
    public void Step(int by)
    {
        if (_pages.Count < 2) return;
        _at = ((_at + by) % _pages.Count + _pages.Count) % _pages.Count;
        ShowPage(animate: true);
    }

    /// <summary>The wheel: down for the next page, up for the one before.</summary>
    public void Wheel(int delta) => Step(delta < 0 ? 1 : -1);

    /// <summary>Goes to a dot's page: 0 is the conditions now, then the forecast's in turn.</summary>
    public void GoToStop(int stop)
    {
        if (stop < 0 || stop >= _stops.Count || _stops[stop] == _at) return;
        _at = _stops[stop];
        ShowPage(animate: true);
    }

    /// <summary>Shows a report (or, with none, the message), and an alert over it when there's one.</summary>
    public void Present(WeatherReport? report, string? message, WeatherAlert? alert)
    {
        // The same place again: stay on the part being read
        int keep = _report != null && report != null && _report.Point == report.Point && _at < _pages.Count ? _pages[_at].Period : -1;
        _report = report;
        _shownAlert = alert;
        if (report == null)
        {
            _pages.Clear();
            _content.Visibility = Visibility.Collapsed;
            _messagePanel.Visibility = Visibility.Visible;
            _message.Text = message ?? "";
            _weather = (WeatherSky.Cloudy, false);
            Paint();
            return;
        }
        _content.Visibility = Visibility.Visible;
        _messagePanel.Visibility = Visibility.Collapsed;

        _place.Text = (report.Place.Length > 0 ? report.Place : "Local forecast").ToUpperInvariant();
        _time.Text = Clock.Time((report.Now?.Observed.LocalDateTime ?? report.Fetched));
        _time.ToolTip = report.Now is { } n ? $"Conditions at {n.Station}" : $"Forecast from {Clock.Time(report.Fetched)}";
        bool day = report.IsDay;
        var facts = new List<(string Label, string Value)>();
        if (report.Now is { } now)
        {
            // A station that says nothing of the sky: the forecast's words and icon for now
            var (kind, sky) = now.Sky.Length == 0 && report.Periods.Count > 0 ? (report.Periods[0].Kind, report.Periods[0].Short) : (now.Kind, now.Sky);
            _weather = (kind, day);
            _icon.Source = WeatherIcons.For(kind, day);
            _temp.Text = now.Temperature is { } t ? $"{Math.Round(t)}°" : "—";
            _sky.Text = sky;
            if (now.FeelsLike is { } f && now.Temperature is { } t2 && Math.Abs(f - t2) >= 2) facts.Add(("Feels like", $"{Math.Round(f)}°"));
            if (now.Humidity is { } h) facts.Add(("Humidity", $"{Math.Round(h)}%"));
            if (now.Wind != null) facts.Add((Wind, now.Wind));
        }
        else if (report.Periods.Count > 0)
        {
            // No station has reported lately: the forecast for now stands in
            var first = report.Periods[0];
            _weather = (first.Kind, day);
            _icon.Source = WeatherIcons.For(first.Kind, day);
            _temp.Text = first.Temperature is { } t ? $"{t}°" : "—";
            _sky.Text = first.Short;
            if (first.Wind != null) facts.Add((Wind, first.Wind));
        }
        _miniIcon.Source = _icon.Source;
        _miniTemp.Text = _temp.Text;
        Moon();
        _factList = facts;
        _factsFit = -1;
        MoonRoom();
        FitFacts();
        Outlook(report);

        Paginate();
        _at = Math.Max(0, _pages.FindIndex(p => p.Has(keep)));
        Paint();
    }

    /// <summary>The moon's phase today, by the date: its face, its name, how full it is and when it's next full (and in the tip, new).</summary>
    private void Moon()
    {
        var now = DateTimeOffset.Now;
        var phase = MoonPhase.At(now);
        _moon.Source = MoonPicture.Draw(phase.Lit, phase.Waxing);
        _moonName.Text = phase.Name.Replace(' ', '\n');
        string lit = $"{phase.Name}, {phase.Percent}% full";
        DateTimeOffset full = MoonPhase.NextFull(now), fresh = MoonPhase.NextNew(now);
        _moonFull.Text = $"{phase.Percent}% full\nFull {full:MMM d}";
        string fullOn = $"Full moon: {full:ddd, MMM d}", newOn = $"New moon: {fresh:ddd, MMM d}";
        _moonPart.ToolTip = $"{lit}\n{(full < fresh ? fullOn : newOn)}\n{(full < fresh ? newOn : fullOn)}\nMoon picture: NASA";
        AutomationProperties.SetName(_moon, $"Moon: {lit}");
    }

    private int Periods => Math.Min(MaxPeriods, _report?.Periods.Count ?? 0);

    private const string Wind = "Wind";

    // The moon's part reaches down beside the facts over the wind, and no further. An alert leaves less room: the moon goes
    // up and its words are smaller, to stay clear of the days, with only the short facts beside them.
    private void MoonRoom()
    {
        bool alert = _shownAlert != null;
        int beside = _factList.TakeWhile(f => f.Label != Wind).Count();
        _moonPart.Margin = alert ? new Thickness(MoonGap, 1, 0, -30)
            : new Thickness(MoonGap, 4, 0, beside > 0 ? -beside * FactRow - 3 : 0);
        _moon.Margin = new Thickness(0, 0, 0, alert ? 3 : 4);
        (_moonName.FontSize, _moonName.LineHeight) = alert ? (10, 11) : (11.5, 12.5);
        (_moonFull.FontSize, _moonFull.LineHeight) = alert ? (9.5, 11) : (11, 13);
    }

    // An alert came or went, over the same report
    private void ShowAlert(WeatherAlert? alert)
    {
        _shownAlert = alert;
        MoonRoom();
        _factsFit = -1;
        FitFacts();
        FillPage();
        Paint();
    }

    private void Facts(List<(string Label, string Value)> facts)
    {
        foreach (var old in _facts.Children.OfType<TextBlock>()) _inked.Remove(old);
        _facts.Children.Clear();
        _facts.RowDefinitions.Clear();
        for (int i = 0; i < facts.Count; i++)
        {
            _facts.RowDefinitions.Add(new RowDefinition { Height = new GridLength(FactRow) });
            var label = Inked(11.5, Soft, FontWeights.Normal);
            label.Text = facts[i].Label;
            label.Margin = new Thickness(0, 0, 10, 0);
            label.VerticalAlignment = VerticalAlignment.Center;
            var value = Inked(12.5, 1, FontWeights.SemiBold);
            value.Text = facts[i].Value;
            value.TextTrimming = TextTrimming.CharacterEllipsis;
            value.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(label, i);
            Grid.SetRow(value, i);
            Grid.SetColumn(value, 1);
            _facts.Children.Add(label);
            _facts.Children.Add(value);
        }
        _facts.Visibility = facts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // Only the facts that fit whole: the humidity goes first (with an alert showing, the wind: it could run into the moon's
    // words)
    private void FitFacts()
    {
        if (_factsRoom.ActualHeight <= 0) return;
        // The space over the conditions is only there to center them: the facts can have it
        double height = _factsRoom.ActualHeight + _now.Margin.Top;
        int fit = Math.Max(0, (int)Math.Floor((height - _facts.Margin.Top + 0.5) / FactRow));
        if (fit == _factsFit) return;
        _factsFit = fit;
        var shown = _factList.ToList();
        if (_shownAlert != null) shown.RemoveAll(f => f.Label == Wind);
        else if (shown.Count > fit) shown.RemoveAll(f => f.Label == "Humidity");
        Facts(shown.Take(fit).ToList());
        Paint();
    }

    /// <summary>
    /// On a card bigger than usual, the first page is bigger by as much, and what's over the days is in the middle of its
    /// room: the conditions and the moon as one, and the facts under the temperature (from its left edge, if they're wider).
    /// </summary>
    private void FillPage()
    {
        double scale = Bigger;
        double before = (_nowPage.LayoutTransform as ScaleTransform)?.ScaleX ?? 1;
        if (Math.Abs(before - scale) > 0.001)
            _nowPage.LayoutTransform = scale > 1 ? new ScaleTransform(scale, scale) : Transform.Identity;

        double top = 0, left = 1;
        if (scale > 1 && _nowPage.ActualHeight > 0)
        {
            int rows = _facts.RowDefinitions.Count;
            double facts = _now.ActualHeight + (rows > 0 ? _facts.Margin.Top + rows * FactRow : 0);
            double moon = _moonPart.Margin.Top + _moonPart.ActualHeight;
            double room = _nowPage.ActualHeight - _days.ActualHeight - _days.Margin.Top;
            top = Math.Max(0, Math.Round((room - Math.Max(facts, moon)) / 2));
            left = Math.Round(Math.Max(0, (_nowPage.ActualWidth - _now.ActualWidth) / 2) + Math.Max(4, (_reading.ActualWidth - _facts.ActualWidth) / 2));
        }
        _facts.HorizontalAlignment = scale > 1 ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        _facts.Margin = new Thickness(left, 2, 0, 0);
        _now.Margin = new Thickness(-3, top, -3, 0);
    }

    /// <summary>The next five days, by day and by night: each part's icon and temperature, under the day's name.</summary>
    private void Outlook(WeatherReport report)
    {
        // The days' names are inked (their temperatures are colored apart, in Paint)
        foreach (var old in _days.Children.OfType<StackPanel>().SelectMany(c => c.Children.OfType<TextBlock>())) _inked.Remove(old);
        _days.Children.Clear();
        _dayIcons.Clear();
        _dayTemps.Clear();

        // A day and the night after it, from the forecast's parts in turn (a night before dawn, "Overnight", is the end
        // of the one before, so it's left out)
        var columns = new List<(WeatherPeriod? Day, WeatherPeriod? Night)>();
        for (int i = 0; i < report.Periods.Count && columns.Count <= Days; i++)
        {
            var p = report.Periods[i];
            if (i == 0 && !p.IsDaytime && report.Periods.Count > 1 && p.Start is { Hour: < 12 }) continue;
            if (p.IsDaytime) columns.Add((p, null));
            else if (columns.Count > 0 && columns[^1].Night == null && columns[^1].Day != null) columns[^1] = (columns[^1].Day, p);
            else columns.Add((null, p));
        }
        if (columns.Count > Days) columns.RemoveRange(Days, columns.Count - Days);
        _days.Visibility = columns.Count >= 2 ? Visibility.Visible : Visibility.Collapsed;

        var today = (report.Periods.FirstOrDefault()?.Start?.DateTime ?? DateTime.Now).Date;
        for (int c = 0; c < columns.Count; c++)
        {
            var (day, night) = columns[c];
            var column = new StackPanel { Background = Brushes.Transparent };
            Grid.SetColumn(column, c);
            var name = Inked(9.5, Soft, FontWeights.SemiBold);
            name.Text = DayName(day, night, today, c);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            column.Children.Add(name);
            column.Children.Add(Part(day));
            column.Children.Add(Part(night));
            column.ToolTip = string.Join("\n", new[] { day, night }.OfType<WeatherPeriod>()
                .Select(p => p.Temperature is { } t ? $"{p.Name}: {p.Short}, {(p.IsDaytime ? "high" : "low")} {t}°" : $"{p.Name}: {p.Short}"));
            _days.Children.Add(column);
        }
    }

    // "TODAY", then "SAT", "SUN", … by the day's date (or the part's own name, if the service gave no time)
    private static string DayName(WeatherPeriod? day, WeatherPeriod? night, DateTime today, int column)
    {
        var date = day?.Start?.DateTime.Date ?? night?.Start?.DateTime.AddHours(-12).Date;
        if (date == today || (date == null && column == 0)) return "TODAY";
        if (date is { } d) return d.ToString("ddd", CultureInfo.CurrentCulture).ToUpper(CultureInfo.CurrentCulture);
        string name = (day ?? night)!.Name;
        return (name.Length > 3 ? name[..3] : name).ToUpper(CultureInfo.CurrentCulture);
    }

    // A part's icon and temperature in a row, or the same room left empty
    private FrameworkElement Part(WeatherPeriod? period)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Height = 17 };
        if (period == null) return row;
        var icon = new Image { Width = 16, Height = 16, Margin = new Thickness(0, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center,
            Source = WeatherIcons.For(period.Kind, period.IsDaytime) };
        _dayIcons.Add(icon);
        row.Children.Add(icon);
        var temp = new TextBlock { FontFamily = Ui, FontSize = 11, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            Text = period.Temperature is { } t ? $"{t}°" : "—" };
        _dayTemps.Add((temp, period.IsDaytime));
        row.Children.Add(temp);
        return row;
    }

    /// <summary>
    /// The sky and the colors on it: the weather's, or with an alert showing, yellow, or red for a severe one (a
    /// warning the service rates severe or extreme, such as a tornado or severe thunderstorm warning).
    /// </summary>
    private void Paint()
    {
        var alert = _report != null ? _shownAlert : null;
        _alert.Visibility = alert != null ? Visibility.Visible : Visibility.Collapsed;
        if (alert != null)
        {
            _alertText.Text = alert.Summary;
            _alert.ToolTip = alert.Headline ?? alert.Summary;
        }
        bool severe = alert is { } a && (a.IsSevere || a.IsExtreme);
        _palette = alert == null ? OnSky : severe ? OnRed : OnYellow;
        Background = alert == null ? Sky(_weather.Kind, _weather.Day) : severe ? RedSky : YellowSky;
        _alert.Background = _palette.Strip ?? alert?.Brush;
        foreach (var text in _inked) text.Foreground = _palette.Ink;
        _icon.Effect = _miniIcon.Effect = _moon.Effect = _palette == OnYellow ? IconShadow : null;
        foreach (var icon in _dayIcons) icon.Effect = _icon.Effect;
        foreach (var part in _parts) part.Icon.Effect = _icon.Effect;
        // The days' highs in the day's color, the nights' lows in the night's
        foreach (var (text, day) in _dayTemps) text.Foreground = day ? _palette.DayName : _palette.NightName;
        _back.Foreground = _next.Foreground = _palette.Ink;
        ShowPage(animate: false);
    }

    // ------------------------------------------------------------------ pages

    private void Paginate()
    {
        _pages.Clear();
        _stops.Clear();
        if (_report == null) return;
        _hasNow = _report.Now != null || _report.Periods.Count > 0;
        if (_hasNow) _pages.Add(new Page(Array.Empty<Piece>()));
        // A page has a part, and the next ones too while they fit whole
        List<Piece>? page = null;
        double left = 0;
        for (int i = 0; i < Periods; i++)
        {
            string text = _report.Periods[i].Detailed.Trim();
            double whole = _partsGap + _headHeight + WordsHeight(text);
            if (page != null && whole <= left - Spare)
            {
                page.Add(new Piece(i, text));
                left -= whole;
                continue;
            }
            bool goesOn = false;
            foreach (var words in Split(text))
            {
                page = new List<Piece> { new(i, words, goesOn) };
                _pages.Add(new Page(page));
                left = _room.Height - _headHeight - WordsHeight(words);
                goesOn = true;
            }
        }
        for (int i = 0; i < _pages.Count; i++)
            if (_pages[i].Pieces.Count == 0 || !_pages[i].Pieces[0].GoesOn) _stops.Add(i);
        Dots();
    }

    /// <summary>How much bigger than usual the card is: 1 with up to 20 presets on the radio.</summary>
    private double Bigger
    {
        get
        {
            double size = Math.Min(ActualWidth, ActualHeight);
            return size > UsualSize + 1 ? size / UsualSize : 1;
        }
    }

    // The room for a page changed (an alert came or went, or the card's size): the words' size goes with the card's, and
    // the parts are laid out again to fit
    private void RoomChanged(Size room)
    {
        if (Math.Abs(room.Width - _room.Width) < 0.5 && Math.Abs(room.Height - _room.Height) < 0.5) return;
        _room = room;
        // A point bigger with 40 or 50 presets on the radio. The rest of a bigger card's room is for having fewer pages.
        _wordsSize = Math.Round(WordsSize + (Bigger - 1) * WordsGrow);
        // At the usual size, room is short: the lines and the parts are a little closer, for fewer pages
        bool roomy = Bigger > 1;
        _wordsLine = roomy ? Math.Round(_wordsSize * WordsLine / WordsSize) : WordsLine - 1;
        _partsGap = roomy ? 9 : 6;
        if (_parts.Count == 0) AddPart();
        foreach (var part in _parts) part.Resize(_wordsSize, _wordsLine);
        _headHeight = _parts[0].HeadHeight;
        if (_report == null) return;
        int keep = _at < _pages.Count ? _pages[_at].Period : -1;
        Paginate();
        _at = Math.Max(0, _pages.FindIndex(p => p.Has(keep)));
        ShowPage(animate: false);
    }

    // A part's name and temperature, with the space under them
    private double _headHeight = 21;

    /// <summary>One part on a page of the forecast: its name, its high or low, then the service's words.</summary>
    private sealed class PartView : DockPanel
    {
        public readonly TextBlock Title = new() { FontFamily = Ui, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis };
        public readonly Image Icon = new();
        public readonly TextBlock Temp, Words;
        private readonly DockPanel _head = new() { Margin = new Thickness(0, 0, 0, 4) };

        public PartView(TextBlock temp, TextBlock words)
        {
            (Temp, Words) = (temp, words);
            Words.TextWrapping = TextWrapping.Wrap;
            Words.TextTrimming = TextTrimming.WordEllipsis;
            Words.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            right.Children.Add(Icon);
            right.Children.Add(Temp);
            SetDock(right, Dock.Right);
            _head.Children.Add(right);
            _head.Children.Add(Title);
            SetDock(_head, Dock.Top);
            Children.Add(_head);
            Children.Add(Words);
        }

        /// <summary>The name's row and the space under it.</summary>
        public double HeadHeight
        {
            get
            {
                _head.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                return _head.DesiredSize.Height;
            }
        }

        /// <summary>Sizes it for the words' size.</summary>
        public void Resize(double size, double line)
        {
            double k = size / WordsSize;
            Words.FontSize = size;
            Words.LineHeight = line;
            Title.FontSize = 12 * k;
            Temp.FontSize = 13 * k;
            Icon.Width = Icon.Height = 22 * k;
            Icon.Margin = new Thickness(0, -3 * k, 3, -3 * k);
        }
    }

    private void AddPart()
    {
        var part = new PartView(Inked(WordsSize, 1, FontWeights.SemiBold), Inked(WordsSize, 1, FontWeights.Normal));
        part.Resize(_wordsSize, _wordsLine);
        part.Temp.Foreground = part.Words.Foreground = _palette.Ink;
        part.Icon.Effect = _icon.Effect;
        DockPanel.SetDock(part, Dock.Top);
        _parts.Add(part);
        _periodPage.Children.Add(part);
    }

    /// <summary>A part's words over as many pages as they need, broken between sentences (or, for a long one, words).</summary>
    private List<string> Split(string text)
    {
        text = text.Trim();
        var pages = new List<string>();
        if (_room.Width < 40 || _room.Height < _headHeight + _wordsLine || Fits(text))
        {
            pages.Add(text);
            return pages;
        }
        var page = "";
        foreach (var sentence in Sentences.Split(text))
        {
            if (sentence.Length == 0) continue;
            string longer = page.Length == 0 ? sentence : page + " " + sentence;
            if (Fits(longer))
            {
                page = longer;
                continue;
            }
            if (page.Length > 0) pages.Add(page);
            page = "";
            if (Fits(sentence))
            {
                page = sentence;
                continue;
            }
            foreach (var word in sentence.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string more = page.Length == 0 ? word : page + " " + word;
                if (page.Length > 0 && !Fits(more))
                {
                    pages.Add(page);
                    page = word;
                }
                else page = more;
            }
        }
        if (page.Length > 0) pages.Add(page);
        return pages;
    }

    // On a page of their own, under their part's name
    private bool Fits(string text) => _headHeight + WordsHeight(text) <= _room.Height - Spare;

    // A last line without its whole height would be left out: words fit with a little to spare
    private const double Spare = 0.5;

    private double WordsHeight(string text) =>
        new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, WordsFace, _wordsSize, Brushes.White,
            VisualTreeHelper.GetDpi(this).PixelsPerDip)
        {
            MaxTextWidth = Math.Max(1, _room.Width),
            LineHeight = _wordsLine,
        }.Height;

    private void ShowPage(bool animate)
    {
        if (_report == null || _pages.Count == 0)
        {
            _nowPage.Visibility = Visibility.Hidden;
            _periodPage.Visibility = Visibility.Hidden;
            _mini.Visibility = Visibility.Collapsed;
            _back.Visibility = _next.Visibility = Visibility.Hidden;
            return;
        }
        _at = Math.Clamp(_at, 0, _pages.Count - 1);
        var page = _pages[_at];
        bool first = page.Period < 0;
        _nowPage.Visibility = first ? Visibility.Visible : Visibility.Hidden;
        _periodPage.Visibility = first ? Visibility.Hidden : Visibility.Visible;
        // On the forecast's pages, the temperature now stays in sight at the top
        _time.Visibility = first || !_hasNow ? Visibility.Visible : Visibility.Hidden;
        _mini.Visibility = first || !_hasNow ? Visibility.Collapsed : Visibility.Visible;
        if (!first)
        {
            while (_parts.Count < page.Pieces.Count) AddPart();
            for (int i = 0; i < _parts.Count; i++)
            {
                var part = _parts[i];
                part.Visibility = i < page.Pieces.Count ? Visibility.Visible : Visibility.Collapsed;
                if (i >= page.Pieces.Count) continue;
                var p = _report.Periods[page.Pieces[i].Period];
                part.Margin = new Thickness(0, i > 0 ? _partsGap : 0, 0, 0);
                part.Title.Text = p.Name.ToUpperInvariant();
                part.Title.Foreground = p.IsDaytime ? _palette.DayName : _palette.NightName;
                part.Icon.Source = WeatherIcons.For(p.Kind, p.IsDaytime);
                part.Temp.Text = p.Temperature is { } t ? $"{(p.IsDaytime ? "High" : "Low")} {t}°" : "";
                part.Words.Text = page.Pieces[i].Words;
            }
        }
        int on = _stops.FindLastIndex(s => s <= _at);
        for (int i = 0; i < _dots.Children.Count; i++)
            if (_dots.Children[i] is Button { Content: Ellipse dot }) dot.Fill = i == on ? _palette.DotOn : _palette.DotOff;
        _back.Visibility = _next.Visibility = _pages.Count > 1 ? Visibility.Visible : Visibility.Hidden;
        if (animate)
            _pageArea.BeginAnimation(OpacityProperty, new DoubleAnimation(0.15, 1, TimeSpan.FromMilliseconds(380)) { EasingFunction = new QuadraticEase() });
    }

    /// <summary>
    /// A dot for each page, to click to go to it (a part that goes on over more pages has one): the first and the last a
    /// little bigger, for the ends.
    /// </summary>
    private void Dots()
    {
        _dots.Children.Clear();
        if (_stops.Count < 2) return;
        for (int i = 0; i < _stops.Count; i++)
        {
            bool end = i == 0 || i == _stops.Count - 1;
            var names = _pages[_stops[i]].Pieces.Select(p => _report!.Periods[p.Period].Name).ToList();
            string name = names.Count switch { 0 => "Now", 1 => names[0], 2 => $"{names[0]} and {names[1]}", _ => $"{names[0]} to {names[^1]}" };
            _dots.Children.Add(Dot(i, name, end ? 8 : 6, end ? 12 : 9));
        }
    }

    private Button Dot(int stop, string name, double size, double width)
    {
        var face = new FrameworkElementFactory(typeof(ContentPresenter), "Face");
        face.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        face.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        face.SetValue(RenderTransformOriginProperty, new Point(0.5, 0.5));
        var bg = new FrameworkElementFactory(typeof(Border));
        bg.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        bg.AppendChild(face);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = bg };
        // Pointed at, the dot grows, to say it can be clicked
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(RenderTransformProperty, Frozen(new ScaleTransform(1.4, 1.4)), "Face"));
        template.Triggers.Add(hover);
        var dot = new Button
        {
            Template = template, Width = width, Height = 19, Focusable = false, Cursor = Cursors.Hand, ToolTip = name,
            Content = new Ellipse { Width = size, Height = size, Fill = _palette.DotOff },
        };
        AutomationProperties.SetName(dot, name);
        dot.Click += (_, e) =>
        {
            GoToStop(stop);
            e.Handled = true;
        };
        return dot;
    }

    private Button Arrow(string glyph, string name, int by)
    {
        // A faint backing of the ink's own color shows under the arrow when pointed at, on any sky
        var bg = new FrameworkElementFactory(typeof(Border), "Bg");
        bg.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        bg.SetValue(OpacityProperty, 0.0);
        bg.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.ForegroundProperty));
        var mark = new FrameworkElementFactory(typeof(TextBlock), "Mark");
        mark.SetValue(TextBlock.TextProperty, glyph);
        mark.SetValue(TextBlock.FontFamilyProperty, Glyphs);
        mark.SetValue(TextBlock.FontSizeProperty, 12.0);
        mark.SetValue(OpacityProperty, Soft);
        mark.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        mark.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        mark.SetValue(TextBlock.ForegroundProperty, new TemplateBindingExtension(Control.ForegroundProperty));
        var root = new FrameworkElementFactory(typeof(Grid));
        root.SetValue(BackgroundProperty, Brushes.Transparent);
        root.AppendChild(bg);
        root.AppendChild(mark);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = root };
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(OpacityProperty, 0.17, "Bg"));
        hover.Setters.Add(new Setter(OpacityProperty, 1.0, "Mark"));
        var press = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
        press.Setters.Add(new Setter(OpacityProperty, 0.3, "Bg"));
        template.Triggers.Add(hover);
        template.Triggers.Add(press);
        var key = new Button
        {
            Template = template, Width = 26, Height = 19, Focusable = false, Cursor = Cursors.Hand, Visibility = Visibility.Hidden,
        };
        AutomationProperties.SetName(key, name);
        key.Click += (_, e) =>
        {
            Step(by);
            e.Handled = true;
        };
        return key;
    }

    // ------------------------------------------------------------------ the service

    private void Attach(bool on)
    {
        var app = App.Instance;
        if (app?.WeatherReport == null) return;
        if (on && _service == null)
        {
            _service = app.WeatherReport;
            _alerts = app.Alerts;
            _service.ReportChanged += OnReportChanged;
            _alerts.PropertyChanged += OnAlertsChanged;
            _service.Watch(this, true);
            // Opened again: from the first page, the conditions now
            _at = 0;
            ShowPage(animate: false);
            Refresh();
        }
        else if (!on && _service != null)
        {
            _service.ReportChanged -= OnReportChanged;
            if (_alerts != null) _alerts.PropertyChanged -= OnAlertsChanged;
            _service.Watch(this, false);
            _service = null;
            _alerts = null;
        }
    }

    private void OnReportChanged(object? sender, EventArgs e) => Refresh();

    private void OnAlertsChanged(object? sender, PropertyChangedEventArgs e) => Refresh();

    private void Refresh()
    {
        if (_service == null) return;
        var alert = _alerts is { IsEnabled: true } a ? a.Top : null;
        var report = _service.Report;
        // The same report again (an alert came or went): stay on the page being read
        if (ReferenceEquals(report, _report) && report != null)
        {
            if (!ReferenceEquals(alert, _shownAlert)) ShowAlert(alert);
            return;
        }
        Present(report, _service.Message, alert);
    }

    // ------------------------------------------------------------------ looks

    private TextBlock Inked(double size, double strength, FontWeight weight)
    {
        var text = new TextBlock { FontFamily = Ui, FontSize = size, FontWeight = weight, Opacity = strength, Foreground = _palette.Ink };
        _inked.Add(text);
        return text;
    }

    private static SolidColorBrush Solid(uint argb) =>
        Frozen(new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb)));

    private static Brush Gradient(uint top, uint bottom) => Frozen(new LinearGradientBrush(Hex(top), Hex(bottom), 90));

    /// <summary>The card's sky: blue by a clear day, deep by night, gray under clouds, darker in storms.</summary>
    public static Brush Sky(WeatherSky kind, bool day)
    {
        (uint top, uint bottom) = (kind, day) switch
        {
            (WeatherSky.Clear, true) => (0x2F6DB5u, 0x103462u),
            (WeatherSky.PartlyCloudy or WeatherSky.Wind, true) => (0x3E6894u, 0x16304Eu),
            (WeatherSky.Cloudy, true) => (0x515C69u, 0x1C232Bu),
            (WeatherSky.Rain, _) => (0x2F4255u, 0x0E1721u),
            (WeatherSky.Thunder, _) => (0x352B4Eu, 0x0E0B17u),
            (WeatherSky.Snow, true) => (0x627790u, 0x243245u),
            (WeatherSky.Snow, false) => (0x3A4A5Eu, 0x121A26u),
            (WeatherSky.Fog, true) => (0x5E646Cu, 0x24282Du),
            (WeatherSky.Fog, false) => (0x3A3F46u, 0x15181Cu),
            (WeatherSky.Cloudy, false) => (0x2E3540u, 0x10141Au),
            _ => (0x16224Au, 0x060914u), // a clear or partly cloudy night
        };
        return Gradient(top, bottom);
    }

    private static Color Hex(uint rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}

/// <summary>Small drawn weather icons: sun or moon, clouds, rain, storms, snow, fog and wind, by day or by night.</summary>
public static class WeatherIcons
{
    private static readonly Dictionary<(WeatherSky, bool), DrawingImage> Made = new();

    private static readonly Brush SunFill = Frozen(new RadialGradientBrush(Color.FromRgb(0xFF, 0xE6, 0x80), Color.FromRgb(0xFF, 0xB0, 0x1E)));
    private static readonly Pen SunRay = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0xC4, 0x38)), 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
    private static readonly Brush MoonFill = Frozen(new LinearGradientBrush(Color.FromRgb(0xF4, 0xF0, 0xDC), Color.FromRgb(0xCF, 0xC8, 0xA8), 45));
    private static readonly Brush CloudLight = Frozen(new LinearGradientBrush(Color.FromRgb(0xFA, 0xFC, 0xFF), Color.FromRgb(0xC9, 0xD3, 0xDE), 90));
    private static readonly Brush CloudGray = Frozen(new LinearGradientBrush(Color.FromRgb(0xC4, 0xCC, 0xD6), Color.FromRgb(0x8E, 0x99, 0xA6), 90));
    private static readonly Brush CloudDark = Frozen(new LinearGradientBrush(Color.FromRgb(0x9A, 0xA2, 0xB0), Color.FromRgb(0x5E, 0x66, 0x74), 90));
    private static readonly Pen Rain = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x62, 0xB6, 0xFF)), 2.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
    private static readonly Brush Flake = Frozen(new SolidColorBrush(Colors.White));
    private static readonly Brush Bolt = Frozen(new LinearGradientBrush(Color.FromRgb(0xFF, 0xE8, 0x6A), Color.FromRgb(0xFF, 0xB8, 0x1C), 90));
    private static readonly Pen Mist = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0xC2, 0xCA, 0xD2)), 2.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
    private static readonly Pen Gust = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0xE4, 0xEC, 0xF4)), 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round });

    /// <summary>The icon for a sky, by day or by night, in a 48 by 48 box.</summary>
    public static DrawingImage For(WeatherSky kind, bool day)
    {
        if (Made.TryGetValue((kind, day), out var made)) return made;
        var g = new DrawingGroup();
        using (var dc = g.Open())
        {
            // An empty box, so every icon takes the same room
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 48, 48));
            switch (kind)
            {
                case WeatherSky.Clear:
                    if (day) Sun(dc, 24, 24, 1);
                    else Moon(dc, 24, 24, 1);
                    break;
                case WeatherSky.PartlyCloudy:
                    if (day) Sun(dc, 17, 17, 0.72);
                    else Moon(dc, 17, 17, 0.72);
                    Cloud(dc, 26, 30, 0.82, CloudLight);
                    break;
                case WeatherSky.Cloudy:
                    Cloud(dc, 30, 21, 0.62, CloudGray);
                    Cloud(dc, 22, 28, 0.9, CloudLight);
                    break;
                case WeatherSky.Rain:
                    Cloud(dc, 24, 20, 0.9, CloudGray);
                    for (int i = 0; i < 3; i++) dc.DrawLine(Rain, new Point(17 + 8 * i, 33), new Point(14 + 8 * i, 42));
                    break;
                case WeatherSky.Thunder:
                    Cloud(dc, 24, 19, 0.92, CloudDark);
                    dc.DrawGeometry(Bolt, null, Geometry.Parse("M 26,26 L 18,37 L 23.5,37 L 20,46 L 31,33 L 25.5,33 L 29,26 Z"));
                    break;
                case WeatherSky.Snow:
                    Cloud(dc, 24, 20, 0.9, CloudLight);
                    foreach (var (x, y) in new[] { (16.0, 36.0), (24.0, 39.0), (32.0, 36.0), (20.0, 44.0), (28.0, 44.0) })
                        dc.DrawEllipse(Flake, null, new Point(x, y), 2.1, 2.1);
                    break;
                case WeatherSky.Fog:
                    Cloud(dc, 24, 18, 0.78, CloudGray);
                    dc.DrawLine(Mist, new Point(9, 32), new Point(37, 32));
                    dc.DrawLine(Mist, new Point(13, 38), new Point(40, 38));
                    dc.DrawLine(Mist, new Point(8, 44), new Point(33, 44));
                    break;
                case WeatherSky.Wind:
                    dc.DrawGeometry(null, Gust, Geometry.Parse("M 6,19 L 29,19 A 5,5 0 1 0 24,14"));
                    dc.DrawGeometry(null, Gust, Geometry.Parse("M 6,27 L 35,27 A 5.5,5.5 0 1 1 30,32.5"));
                    dc.DrawGeometry(null, Gust, Geometry.Parse("M 10,35 L 24,35"));
                    break;
            }
        }
        g.Freeze();
        var image = new DrawingImage(g);
        image.Freeze();
        Made[(kind, day)] = image;
        return image;
    }

    private static void Sun(DrawingContext dc, double cx, double cy, double s)
    {
        for (int i = 0; i < 8; i++)
        {
            double a = i * Math.PI / 4;
            dc.DrawLine(SunRay, new Point(cx + Math.Cos(a) * 13 * s, cy + Math.Sin(a) * 13 * s), new Point(cx + Math.Cos(a) * 18.5 * s, cy + Math.Sin(a) * 18.5 * s));
        }
        dc.DrawEllipse(SunFill, null, new Point(cx, cy), 9 * s, 9 * s);
    }

    private static void Moon(DrawingContext dc, double cx, double cy, double s)
    {
        var moon = new CombinedGeometry(GeometryCombineMode.Exclude,
            new EllipseGeometry(new Point(cx, cy), 13 * s, 13 * s),
            new EllipseGeometry(new Point(cx + 7 * s, cy - 6 * s), 11 * s, 11 * s));
        dc.DrawGeometry(MoonFill, null, moon);
    }

    /// <summary>A puffy cloud centered on (cx, cy), about 34 wide at size 1.</summary>
    private static void Cloud(DrawingContext dc, double cx, double cy, double s, Brush fill)
    {
        var cloud = new GeometryGroup { FillRule = FillRule.Nonzero };
        cloud.Children.Add(new EllipseGeometry(new Point(cx - 3 * s, cy - 2 * s), 9 * s, 9 * s));
        cloud.Children.Add(new EllipseGeometry(new Point(cx + 7 * s, cy + 1 * s), 7.5 * s, 7.5 * s));
        cloud.Children.Add(new EllipseGeometry(new Point(cx - 11 * s, cy + 3 * s), 6 * s, 6 * s));
        cloud.Children.Add(new RectangleGeometry(new Rect(cx - 11 * s, cy + 1 * s, 18 * s, 8 * s)));
        cloud.Children.Add(new RectangleGeometry(new Rect(cx - 17 * s, cy + 3 * s, 31.5 * s, 6 * s), 6 * s, 6 * s));
        dc.DrawGeometry(fill, null, cloud);
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
