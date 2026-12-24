using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using InternetRadio.Services;

namespace InternetRadio.Views;

/// <summary>
/// The window with a world map's filters: "Include every station", ticked while none is on, to turn them all off; "Station title
/// exclude filter", to leave out the stations whose name has one of the entries typed under it; and the languages of its
/// stations, to tick the ones it shows (none ticked, it shows them all), with "Exclude languages not listed" for the stations
/// that don't say, and "Strict filter" to leave out the stations with a name in another language. A box finds a language
/// among many. Each choice takes effect at once, on both maps, and the window
/// stays open for more.
/// </summary>
public partial class MapFilterPicker : UserControl
{
    private const double Shadow = 12; // the see-through margin the card's shadow is drawn in

    // The theme's colors for the World map page, in place of the dark card's
    private static readonly (string Name, string Theme)[] Themed =
    {
        ("PickBack", "SolidBackgroundFillColorTertiaryBrush"), ("PickEdge", "ControlStrokeColorDefaultBrush"),
        ("PickInk", "TextFillColorPrimaryBrush"), ("PickSoft", "TextFillColorSecondaryBrush"), ("PickFaint", "TextFillColorSecondaryBrush"),
        ("PickField", "ControlFillColorDefaultBrush"), ("PickBox", "TextFillColorSecondaryBrush"),
        ("PickHover", "SubtleFillColorSecondaryBrush"), ("PickPressed", "SubtleFillColorTertiaryBrush"),
    };

    private readonly MapFiltersService _service = App.Instance.MapFilters;
    private readonly Func<IReadOnlyList<MapStation>> _stations;
    private readonly bool _everywhere;
    private List<MapLanguage> _languages = new();
    // The entries go to work once the typing pauses: the start of a word is in many more names than the word
    private readonly DispatcherTimer _typed = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private MapLanguage _notListed = new(MapFiltersService.NotListed, 0, false);

    /// <param name="stations">The stations to filter, before the filters.</param>
    /// <param name="everywhere">They're all the world's, whatever a map shows.</param>
    public MapFilterPicker(Func<IReadOnlyList<MapStation>> stations, bool everywhere = false)
    {
        InitializeComponent();
        _stations = stations;
        _everywhere = everywhere;
        AutomationProperties.SetName(this, "Filters on the map");
        Entries.Text = _service.MatchText;
        _typed.Tick += (_, _) => ApplyEntries();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            Close();
            e.Handled = true;
        };
        Reload();
        // Read now, so that ticking the strict filter doesn't have to wait for it
        var names = stations().Select(s => s.Name).ToList();
        _ = Task.Run(() =>
        {
            foreach (var name in names) NameLanguages.Of(name);
        });
    }

    /// <summary>Its × or Esc: what was typed has gone to work by then.</summary>
    public event EventHandler? CloseRequested;

    /// <summary>Opens the window by a map.</summary>
    /// <param name="stations">The map's stations, before the filters.</param>
    /// <param name="themed">In the app's theme rather than dark.</param>
    /// <param name="place">Where it goes: given its size and its target's in screen pixels, and the shadow's in both.</param>
    public static (Popup Popup, MapFilterPicker Picker) Open(FrameworkElement target, Func<IReadOnlyList<MapStation>> stations, bool themed,
        Func<Size, Size, double, Point[]> place)
    {
        var picker = new MapFilterPicker(stations);
        if (themed)
            foreach (var (name, theme) in Themed)
                if (target.TryFindResource(theme) is Brush brush) picker.Resources[name] = brush;
        var card = new Border
        {
            Child = RadioPresets.Plain(picker),
            Margin = new Thickness(Shadow),
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Direction = 270, Opacity = themed ? 0.3 : 0.5, Color = Colors.Black },
            UseLayoutRounding = true,
        };
        var popup = new Popup
        {
            PlacementTarget = target,
            Placement = PlacementMode.Custom,
            // The sizes are in screen pixels, but the points are in the target's own units, which the radio's size scales
            CustomPopupPlacementCallback = (size, over, _) =>
            {
                double units = over.Width > 0 ? target.ActualWidth / over.Width : 1;
                return place(size, over, Shadow * VisualTreeHelper.GetDpi(target).DpiScaleY)
                    .Select(p => new CustomPopupPlacement(new Point(p.X * units, p.Y * units), PopupPrimaryAxis.Vertical)).ToArray();
            },
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
            StaysOpen = false,
            Child = card,
        };
        picker.CloseRequested += (_, _) => popup.IsOpen = false;
        popup.Opened += (_, _) => picker.Focus();
        popup.Closed += (_, _) => picker.ApplyEntries();
        popup.IsOpen = true;
        return (popup, picker);
    }

    /// <summary>The map's stations changed (they arrived, say, or it shows others).</summary>
    public void Reload()
    {
        (_languages, _notListed) = _service.Choices(_stations());
        // The ones ticked are on top, to untick them without looking for them
        _languages = _languages.OrderByDescending(l => l.IsChosen).ToList();
        ShowLanguages();
        Refresh();
    }

    /// <summary>The languages whose name has what's typed in the find box (all of them, with nothing typed).</summary>
    private void ShowLanguages()
    {
        string find = Find.Text.Trim();
        FindHint.Visibility = Find.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        // What's typed can be another name for it, too: "español"
        var named = StationLanguages.Of(find);
        var shown = find.Length == 0 ? _languages
            : _languages.Where(l => l.Name.Contains(find, StringComparison.CurrentCultureIgnoreCase) || named.Contains(l.Name)).ToList();
        Languages.ItemsSource = shown;
        string? none = _languages.Count == 0 ? "None of the map's stations name their language."
            : shown.Count == 0 ? $"No language here has “{find}” in its name."
            : null;
        NoLanguages.Text = none ?? "";
        NoLanguages.Visibility = none != null ? Visibility.Visible : Visibility.Collapsed;
        Scroller.Visibility = shown.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Refresh()
    {
        var all = _stations();
        var (byUnlisted, byStrict, byMatch) = _service.LeftOut(all);
        bool every = !_service.IsOn;
        EveryCheck.Visibility = every ? Visibility.Visible : Visibility.Hidden;
        EveryName.FontWeight = every ? FontWeights.SemiBold : FontWeights.Normal;
        EveryDetail.Text = all.Count == 1 ? "1 station" : $"{all.Count:N0} stations";
        ClearLink.Visibility = _service.HasLanguages ? Visibility.Visible : Visibility.Collapsed;
        // A first language ticked leaves them out by itself
        bool unlistedOut = _service.IsUnlistedOut;
        NotListedCheck.Visibility = unlistedOut ? Visibility.Visible : Visibility.Hidden;
        NotListedName.FontWeight = unlistedOut ? FontWeights.SemiBold : FontWeights.Normal;
        NotListedDetail.Text = unlistedOut ? LeftOut(byUnlisted) : _notListed.Detail;
        bool strict = _service.IsStrict;
        StrictRow.Opacity = _service.HasLanguages ? 1 : 0.5;
        StrictCheck.Visibility = strict ? Visibility.Visible : Visibility.Hidden;
        StrictName.FontWeight = strict ? FontWeights.SemiBold : FontWeights.Normal;
        StrictDetail.Text = byStrict > 0 ? $"{byStrict:N0} left out" : "";
        bool matching = _service.IsMatching;
        MatchCheck.Visibility = matching ? Visibility.Visible : Visibility.Hidden;
        MatchName.FontWeight = matching ? FontWeights.SemiBold : FontWeights.Normal;
        MatchDetail.Text = matching ? LeftOut(byMatch) : "";
        int shown = _service.Filter(all.ToList()).Count;
        Reach.Text = _everywhere
            ? !_service.IsOn ? $"All {all.Count:N0} stations in the world" : $"{shown:N0} of the world's {all.Count:N0} stations"
            : !_service.IsOn ? $"The map shows all {all.Count:N0} stations" : $"The map shows {shown:N0} of {all.Count:N0} stations";
    }

    private static string LeftOut(int count) => count == 0 ? "none left out" : $"{count:N0} left out";

    private void Find_TextChanged(object sender, TextChangedEventArgs e) => ShowLanguages();

    private void Language_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is MapLanguage language) Toggle(language);
    }

    private void NotListed_Click(object sender, RoutedEventArgs e)
    {
        _service.IsUnlistedOut = !_service.IsUnlistedOut;
        Refresh();
    }

    private void Strict_Click(object sender, RoutedEventArgs e)
    {
        _service.IsStrict = !_service.IsStrict;
        Recount();
    }

    // The languages' counts follow the other filters, and the list stays where it was
    private void Recount()
    {
        double at = Scroller.VerticalOffset;
        Reload();
        Scroller.ScrollToVerticalOffset(at);
    }

    private void Match_Click(object sender, RoutedEventArgs e)
    {
        // A click turns over what the box shows, also when entries were typed just before it
        bool matching = !_service.IsMatching;
        ApplyEntries();
        if (!_service.HasEntries)
        {
            Entries.Focus();
            return;
        }
        _service.IsMatching = matching;
        Recount();
    }

    private void Entries_TextChanged(object sender, TextChangedEventArgs e)
    {
        EntriesHint.Visibility = Entries.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _typed.Stop();
        if (Entries.Text != _service.MatchText) _typed.Start();
    }

    private void Entries_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ApplyEntries();
        e.Handled = true;
    }

    /// <summary>The entries go to work now, however little ago they were typed.</summary>
    public void ApplyEntries()
    {
        _typed.Stop();
        if (Entries.Text == _service.MatchText) return;
        _service.Match(Entries.Text);
        Recount();
    }

    private void Toggle(MapLanguage language)
    {
        language.IsChosen = !language.IsChosen;
        _service.Set(language.Name, language.IsChosen);
        Refresh();
    }

    private void Every_Click(object sender, RoutedEventArgs e)
    {
        ApplyEntries(); // typed just now, they're kept as well
        _service.Clear();
        Recount();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        _service.ClearLanguages();
        Recount();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Close()
    {
        ApplyEntries();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }
}
