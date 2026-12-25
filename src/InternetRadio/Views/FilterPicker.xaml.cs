using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using InternetRadio.Services;
using InternetRadio.ViewModels;

namespace InternetRadio.Views;

/// <summary>
/// The station filters: a window by a map or the random button ("Filter edit"), with the filters of the one it's opened from,
/// and what's on the library's Filters page, where two buttons go from the world map's to the random button's.
/// <para>
/// The languages ticked in their list, or every station with none ticked, and "Strict filter", to leave out the stations with a
/// name in another language. The random button also has "Include undefined stations", for those that don't say their language.
/// The countries ticked in theirs. "Station title exclude filter", to leave out the stations whose name has one of the keywords
/// typed under it, or with "Reverse", to leave only those. Each choice takes effect at once, and the window stays open for more.
/// </para>
/// <para>
/// In a window, the "Language filter" and "Country filter" buttons turn all of it into their list, with a box to find one among
/// many and a way back; what's ticked there shows under each button. On the Filters page there's room for both lists.
/// </para>
/// </summary>
public partial class FilterPicker : UserControl
{
    private const double Shadow = 12; // the see-through margin the card's shadow is drawn in
    private const double WindowHeight = 510; // a window stays this high whatever it shows, where there's room

    /// <summary>What a window shows: all the filters, or one of the lists over all of it.</summary>
    private enum Showing { Filters, Languages, Countries }

    // The theme's colors for the library, in place of the dark card's
    private static readonly (string Name, string Theme)[] Themed =
    {
        ("PickBack", "SolidBackgroundFillColorTertiaryBrush"), ("PickEdge", "ControlStrokeColorDefaultBrush"),
        ("PickInk", "TextFillColorPrimaryBrush"), ("PickSoft", "TextFillColorSecondaryBrush"), ("PickFaint", "TextFillColorSecondaryBrush"),
        ("PickField", "ControlFillColorDefaultBrush"), ("PickBox", "TextFillColorSecondaryBrush"),
        ("PickHover", "SubtleFillColorSecondaryBrush"), ("PickPressed", "SubtleFillColorTertiaryBrush"),
        ("PickKey", "ControlAltFillColorQuarternaryBrush"), ("PickEntry", "ControlAltFillColorTertiaryBrush"),
    };

    // Follows the app's theme, to tell when it changes
    private static readonly DependencyProperty ThemeInkProperty = DependencyProperty.Register(
        "ThemeInk", typeof(Brush), typeof(FilterPicker), new PropertyMetadata(null, (d, _) => ((FilterPicker)d).TakeTheme()));

    private readonly FiltersService _service = App.Instance.Filters;
    private readonly WidgetViewModel _radio = App.Instance.Radio;
    private readonly Func<IReadOnlyList<IFilterStation>>? _map;
    private IReadOnlyList<IFilterStation> _stations = [];
    private List<FilterChoice> _languages = new(), _countries = new();
    private bool _own, _loading, _stale, _isPage, _goesBack;
    private Showing _showing;
    private string? _backTo;
    // The keywords go to work once the typing pauses: the start of a word is in many more names than the word
    private readonly DispatcherTimer _typed = new() { Interval = TimeSpan.FromMilliseconds(600) };

    /// <param name="use">Whose filters it shows; on the page, whose first.</param>
    /// <param name="map">The stations of the map it's opened from, before the filters; every station in the world without.</param>
    public FilterPicker(FilterFor use, Func<IReadOnlyList<IFilterStation>>? map = null)
    {
        InitializeComponent();
        Use = use;
        _map = map;
        Heading.Text = Title;
        AutomationProperties.SetName(this, Title);
        Entries.Text = Filters.MatchText;
        _typed.Tick += (_, _) => ApplyEntries();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || CloseRequested == null) return;
            GoBack();
            e.Handled = true;
        };
        Reload();
        Loaded += (_, _) => Follow(true);
        Unloaded += (_, _) =>
        {
            Follow(false);
            ApplyEntries();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && _stale) Reload();
        };
        _ = LoadAsync();
    }

    /// <summary>Whose filters it shows.</summary>
    public FilterFor Use { get; private set; }

    private StationFilters Filters => _service.For(Use);

    private string Title => Use == FilterFor.Map ? "World map filters" : "Random button filters";

    /// <summary>Its × (or the arrow in its place), or Esc, with all the filters showing: what was typed has gone to work by then.</summary>
    public event EventHandler? CloseRequested;

    /// <summary>On the page: it shows the other's filters now.</summary>
    public event EventHandler? UseChanged;

    /// <summary>Opens the window by a map.</summary>
    /// <param name="stations">The map's stations, before the filters.</param>
    /// <param name="themed">In the app's theme rather than dark.</param>
    /// <param name="room">How high it can be.</param>
    /// <param name="place">Where it goes: given its size and its target's in screen pixels, and the shadow's in both.</param>
    public static (Popup Popup, FilterPicker Picker) Open(FrameworkElement target, Func<IReadOnlyList<IFilterStation>> stations, bool themed,
        double room, Func<Size, Size, double, Point[]> place)
    {
        var picker = new FilterPicker(FilterFor.Map, stations);
        if (themed) picker.FollowTheme();
        picker.Fit(room);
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
            // The sizes and the points are all in screen pixels, whatever the radio's size (the one it's given for the window isn't
            // always its own yet)
            CustomPopupPlacementCallback = (_, over, _) =>
            {
                double dpi = VisualTreeHelper.GetDpi(target).DpiScaleY;
                return place(new Size(card.DesiredSize.Width * dpi, card.DesiredSize.Height * dpi), over, Shadow * dpi)
                    .Select(p => new CustomPopupPlacement(p, PopupPrimaryAxis.Vertical)).ToArray();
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

    // ------------------------------------------------------------------ how it looks

    /// <summary>
    /// On the Filters page: no card and no title of its own, both lists in place of the buttons that open them, in the app's
    /// theme, and as wide and high as the page lets it.
    /// </summary>
    public void AsPage()
    {
        const double Gap = 36;
        _isPage = true;
        foreach (var element in new UIElement[] { Header, LanguageKey, LanguagePicks, LanguageCountRow, CountryKey, CountryPicks, CountryCountRow })
            element.Visibility = Visibility.Collapsed;
        foreach (var element in new UIElement[] { Tabs, Applies, LanguageHead, LanguageList, TitleHead, CountryHead, CountryList })
            element.Visibility = Visibility.Visible;
        PartsScroller.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled; // the lists scroll, in the height there is
        AutomationProperties.SetName(this, "Filters");
        Card.Background = null;
        Card.BorderThickness = new Thickness(0);
        Card.Padding = new Thickness(0);
        Width = double.NaN;
        Focusable = false;
        // (two columns as wide as each other whatever the numbers in them, and no wider than reads well)
        Parts.ColumnDefinitions[0].MaxWidth = 460;
        Parts.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
        Parts.ColumnDefinitions[1].MaxWidth = 460 + Gap;
        Parts.RowDefinitions[0].Height = new GridLength(1, GridUnitType.Star);
        Parts.RowDefinitions[1].Height = new GridLength(0);
        Grid.SetRow(Second, 0);
        Grid.SetColumn(Second, 1);
        Second.Margin = new Thickness(Gap, 0, 0, 0);
        TitleLine.Margin = LanguageHead.Margin;
        FollowTheme();
    }

    private void FollowTheme() => SetResourceReference(ThemeInkProperty, "TextFillColorPrimaryBrush");

    private void TakeTheme()
    {
        foreach (var (name, theme) in Themed)
            if (TryFindResource(theme) is Brush brush) Resources[name] = brush;
    }

    /// <summary>Makes the window fit in this height. With less than it needs, it scrolls.</summary>
    public void Fit(double room) => Height = HeightIn(room);

    /// <summary>How high a window is with this room. The random button's menu is as high, as the one takes the other's place.</summary>
    public static double HeightIn(double room) => Math.Clamp(room - 2 * Shadow, 300, WindowHeight);

    /// <summary>It's opened from another window: closing it goes back there, so there's an arrow in place of the ×.</summary>
    /// <param name="where">What the arrow says it goes back to.</param>
    public void GoesBack(string where)
    {
        _goesBack = true;
        CloseKey.Visibility = Visibility.Collapsed;
        BackKey.Visibility = Visibility.Visible;
        BackKey.ToolTip = _backTo = where;
    }

    /// <summary>Turns the window into one of the lists, or back into all the filters.</summary>
    private void Show(Showing what)
    {
        if (_isPage || _showing == what) return;
        ApplyEntries();
        Focus(); // the box that has the keyboard may be going
        _showing = what;
        bool all = what == Showing.Filters, languages = what == Showing.Languages, countries = what == Showing.Countries;
        static Visibility If(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
        Heading.Text = all ? Title : languages ? "Language filter" : "Country filter";
        BackKey.Visibility = If(!all || _goesBack);
        BackKey.ToolTip = all ? _backTo : "Back to all the filters";
        First.Visibility = If(!countries);
        Second.Visibility = If(!languages);
        Second.Margin = new Thickness(0, all ? 10 : 0, 0, 0);
        LanguageKey.Visibility = LanguagePicks.Visibility = LanguageOptions.Visibility = If(all);
        CountryKey.Visibility = CountryPicks.Visibility = TitlePart.Visibility = If(all);
        LanguageList.Visibility = If(languages);
        CountryList.Visibility = If(countries);
        // A list has all the height there is, and scrolls by itself
        Parts.RowDefinitions[0].Height = languages ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        Parts.RowDefinitions[1].Height = countries ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        PartsScroller.VerticalScrollBarVisibility = all ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        PartsScroller.ScrollToTop();
        if (all)
        {
            ShowPicks();
            return;
        }
        var (find, list) = languages ? (Find, Languages) : (FindCountry, Countries);
        find.Clear();
        if (languages) ShowLanguages();
        else ShowCountries();
        ToTop(list);
        find.Focus();
    }

    // ------------------------------------------------------------------ the stations

    // Changes made elsewhere while it's open: another window with the filters, or the stations themselves
    private void Follow(bool on)
    {
        _service.Map.Changed -= OnFiltersChanged;
        _service.Random.Changed -= OnFiltersChanged;
        App.Instance.StationMap.Changed -= OnStationsChanged;
        _radio.PropertyChanged -= OnRadioChanged;
        if (!on) return;
        _service.Map.Changed += OnFiltersChanged;
        _service.Random.Changed += OnFiltersChanged;
        App.Instance.StationMap.Changed += OnStationsChanged;
        _radio.PropertyChanged += OnRadioChanged;
    }

    private void OnStationsChanged(object? sender, EventArgs e) => ReloadSoon();

    private void OnFiltersChanged(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, Filters)) ReloadSoon();
    }

    // The random button picks from other stations: its tooltip says so
    private void OnRadioChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WidgetViewModel.RandomToolTip)) ReloadSoon();
    }

    private void ReloadSoon()
    {
        if (_own || _stale) return;
        _stale = true;
        if (!IsVisible) return; // once it's seen again
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (!_stale || !IsVisible) return;
            Reload();
            _ = LoadAsync();
        });
    }

    /// <summary>The world's stations, if they aren't here yet, and for the random button the ones without an exact location if it picks from them.</summary>
    private async Task LoadAsync()
    {
        if (_loading) return;
        bool world = !_radio.WorldLoaded && (_map == null || Use == FilterFor.Random);
        bool undisclosed = _radio.RandomUndisclosed && !_radio.UndisclosedLoaded && Use == FilterFor.Random;
        if (!world && !undisclosed) return;
        _loading = true;
        ShowReach(null);
        try
        {
            if (world) await _radio.LoadWorldAsync();
            if (undisclosed) await _radio.LoadUndisclosedAsync(wait: true);
        }
        finally { _loading = false; }
        Reload();
    }

    private IReadOnlyList<IFilterStation> Stations() => Use == FilterFor.Random ? _radio.RandomWorld()
        : _map?.Invoke() ?? App.Instance.StationMap.Build(everyStation: true);

    /// <summary>The stations or the filters changed elsewhere (the stations arrived, say, or a map shows others), or it shows the other's.</summary>
    public void Reload()
    {
        _stale = false;
        _stations = Stations();
        if (!_typed.IsEnabled && Entries.Text != Filters.MatchText)
        {
            Entries.Text = Filters.MatchText;
            _typed.Stop(); // these are at work already
        }
        var counts = Filters.Count(_stations);
        (_languages, _countries) = (counts.Languages, counts.Countries);
        ShowLanguages();
        ShowCountries();
        Refresh(counts);
        // Read now, so that ticking the strict filter doesn't have to wait for it
        var stations = _stations;
        _ = Task.Run(() =>
        {
            foreach (var s in stations) NameLanguages.Of(s.Name);
        });
    }

    /// <summary>
    /// The languages whose name has what's typed in the find box (all of them, with nothing typed). The ones ticked are on top,
    /// to see them and untick them without looking for them; one ticked in the list stays where it is until the list is shown anew.
    /// </summary>
    private void ShowLanguages()
    {
        string find = Find.Text.Trim();
        // What's typed can be another name for it, too: "español"
        var named = StationLanguages.Of(find);
        Show(_languages, l => named.Contains(l.Name), find, Find, FindHint, Languages, NoLanguages,
            "None of these stations name their language.", "language");
    }

    /// <summary>The countries, in the same way.</summary>
    private void ShowCountries()
    {
        string find = FindCountry.Text.Trim();
        Show(_countries, c => c.Id.Equals(find, StringComparison.OrdinalIgnoreCase), find, FindCountry, FindCountryHint, Countries, NoCountries,
            "None of these stations say what country they're from.", "country");
    }

    private void Show(List<FilterChoice> choices, Func<FilterChoice, bool> isNamed, string find, TextBox box, UIElement hint, ItemsControl list,
        TextBlock note, string without, string what)
    {
        hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var shown = choices.Where(c => find.Length == 0 || c.Name.Contains(find, StringComparison.CurrentCultureIgnoreCase) || isNamed(c))
            .OrderByDescending(c => c.IsChosen).ToList();
        list.ItemsSource = shown;
        string? none = _stations.Count == 0 ? "" : choices.Count == 0 ? without
            : shown.Count == 0 ? $"No {what} here has “{find}” in its name."
            : null;
        note.Text = none ?? "";
        note.Visibility = none is { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        list.Visibility = shown.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static void ToTop(ItemsControl list) => (list.Template?.FindName("Scroller", list) as ScrollViewer)?.ScrollToTop();

    // ------------------------------------------------------------------ what it shows

    /// <summary>A choice made here: it goes to work, and everything here follows.</summary>
    private void Change(Action change)
    {
        _own = true;
        try { change(); }
        finally { _own = false; }
        var counts = Filters.Count(_stations);
        // The rows stay where they are, with their new numbers
        Take(_languages, counts.Languages);
        Take(_countries, counts.Countries);
        Refresh(counts);
    }

    private static void Take(List<FilterChoice> choices, List<FilterChoice> counted)
    {
        var now = counted.ToDictionary(c => c.Id);
        foreach (var choice in choices)
        {
            var found = now.GetValueOrDefault(choice.Id);
            choice.Count = found?.Count ?? 0;
            choice.IsChosen = found?.IsChosen ?? false;
        }
    }

    private static void Mark(bool on, UIElement check, TextBlock name)
    {
        check.Visibility = on ? Visibility.Visible : Visibility.Hidden;
        name.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void Refresh(FilterCounts counts)
    {
        var filters = Filters;
        foreach (var (tab, use) in new[] { (MapTab, FilterFor.Map), (RandomTab, FilterFor.Random) })
        {
            tab.Tag = Use == use ? "On" : null;
            AutomationProperties.SetItemStatus(tab, Use == use ? "Selected" : "");
        }
        Applies.Text = Use == FilterFor.Map ? "These apply to the radio's map and the World map page."
            : _radio.RandomFrom == RandomSource.Saved ? "The random button picks from your saved stations now. These apply when it's set to every station in the world."
            : "These apply when the random button picks from every station in the world.";

        bool some = filters.HasLanguages;
        ClearLink.Visibility = some ? Visibility.Visible : Visibility.Collapsed;
        NotListedRow.Visibility = Use == FilterFor.Random ? Visibility.Visible : Visibility.Collapsed;
        Mark(filters.HasUnlisted, NotListedCheck, NotListedName);
        NotListedDetail.Text = FilterChoice.Stations(counts.Unlisted);
        StrictRow.Opacity = some ? 1 : 0.5;
        Mark(filters.IsStrict, StrictCheck, StrictName);
        StrictDetail.Text = counts.ByStrict > 0 ? $"{counts.ByStrict:N0} left out" : "";

        bool matching = filters.IsMatching, reversed = filters.IsReversed;
        Mark(matching, MatchCheck, MatchName);
        MatchDetail.Text = !matching ? "" : reversed ? FilterChoice.Stations(counts.Shown) : counts.ByTitle == 0 ? "none left out" : $"{counts.ByTitle:N0} left out";
        MatchName.Text = reversed ? "Station title include filter" : "Station title exclude filter";
        AutomationProperties.SetName(MatchRow, MatchName.Text);
        ((TextBlock)((ToolTip)Resources["MatchTip"]).Content).Text = (reversed ? "Show only certain stations" : "Exclude stations") +
            " by entering keywords known to be in their station title. Separate the keywords with commas, for example: " +
            "power,hitz,news,102,95.6. Put quotes around a keyword to match only the whole keyword.";
        Mark(reversed, ReverseCheck, ReverseName);
        OpenReverse();

        ClearCountries.Visibility = filters.HasCountries ? Visibility.Visible : Visibility.Collapsed;
        ShowPicks();
        ShowReach(counts);
    }

    private void ShowPicks()
    {
        if (_isPage) return;
        ShowPicks(_languages, "No languages selected", LanguageKey, LanguagePicks, LanguageCount, ClearLanguagesKey);
        ShowPicks(_countries, "No countries selected", CountryKey, CountryPicks, CountryCount, ClearCountriesKey);
    }

    /// <summary>
    /// What's ticked in a list, under the button that opens it in a window: their names, on up to four lines ("and 12 more"). And
    /// how many, over the list.
    /// </summary>
    private void ShowPicks(List<FilterChoice> choices, string none, Button key, TextBlock picks, TextBlock count, Button clear)
    {
        var names = choices.Where(c => c.IsChosen).Select(c => c.Name).ToList();
        count.Text = names.Count == 0 ? none : $"{names.Count} selected";
        clear.Visibility = names.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (_showing != Showing.Filters) return; // once it's back to them: it takes no room until then
        double Height(string text)
        {
            picks.Text = text;
            picks.Measure(new Size(Width - Card.Padding.Left - Card.Padding.Right - 2, double.PositiveInfinity));
            return picks.DesiredSize.Height - picks.Margin.Top - picks.Margin.Bottom;
        }
        string all = names.Count == 0 ? none : string.Join(", ", names);
        double four = 4 * Height("A") + 1;
        bool cut = Height(all) > four;
        for (int n = Math.Min(names.Count - 1, 60); cut && n > 0; n--)
            if (Height($"{string.Join(", ", names.Take(n))} and {names.Count - n} more") <= four) break;
        picks.ToolTip = cut ? new ToolTip { Content = new TextBlock { Text = all, MaxWidth = 320, TextWrapping = TextWrapping.Wrap } } : null;
        AutomationProperties.SetHelpText(key, all);
    }

    /// <summary>How many stations the filters leave: of the map's, or of those the random button picks from. None while they're on their way.</summary>
    private void ShowReach(FilterCounts? counts)
    {
        if (_loading || counts == null)
        {
            Reach.Text = "Getting the world's stations…";
            return;
        }
        Reach.Text = (Use == FilterFor.Map ? "World map: " : "Random button: ") +
            (!_radio.WorldLoaded && (Use == FilterFor.Random || _map == null) ? "couldn't get the stations. Check the internet connection."
                : counts.All == 0 ? "no stations"
                : Filters.IsOn ? $"{counts.Shown:N0} of {counts.All:N0} stations" : $"all {counts.All:N0} stations");
    }

    // ------------------------------------------------------------------ the choices

    private void MapTab_Click(object sender, RoutedEventArgs e) => ShowFor(FilterFor.Map);
    private void RandomTab_Click(object sender, RoutedEventArgs e) => ShowFor(FilterFor.Random);

    private void ShowFor(FilterFor use)
    {
        if (Use == use) return;
        ApplyEntries(); // typed for the one it showed
        Use = use;
        Reload();
        ToTop(Languages);
        ToTop(Countries);
        UseChanged?.Invoke(this, EventArgs.Empty);
        _ = LoadAsync();
    }

    private void LanguageKey_Click(object sender, RoutedEventArgs e) => Show(Showing.Languages);
    private void CountryKey_Click(object sender, RoutedEventArgs e) => Show(Showing.Countries);
    private void Back_Click(object sender, RoutedEventArgs e) => GoBack();

    private void Find_TextChanged(object sender, TextChangedEventArgs e)
    {
        ShowLanguages();
        ToTop(Languages);
    }

    private void FindCountry_TextChanged(object sender, TextChangedEventArgs e)
    {
        ShowCountries();
        ToTop(Countries);
    }

    private void Choice_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FilterChoice choice) return;
        bool on = !choice.IsChosen;
        if (_countries.Contains(choice)) Change(() => Filters.SetCountry(choice.Id, on));
        else Change(() => Filters.Set(choice.Id, on));
    }

    private void ClearLanguages_Click(object sender, RoutedEventArgs e)
    {
        Change(Filters.ClearLanguages);
        ShowLanguages();
    }

    private void EveryCountry_Click(object sender, RoutedEventArgs e)
    {
        Change(Filters.ClearCountries);
        ShowCountries();
    }

    private void NotListed_Click(object sender, RoutedEventArgs e) => Change(() => Filters.HasUnlisted = !Filters.HasUnlisted);

    private void Strict_Click(object sender, RoutedEventArgs e) => Change(() => Filters.IsStrict = !Filters.IsStrict);

    private void Match_Click(object sender, RoutedEventArgs e)
    {
        // A click turns over what the box shows, also when keywords were typed just before it
        bool matching = !Filters.IsMatching;
        ApplyEntries();
        if (!Filters.HasEntries)
        {
            Entries.Focus();
            return;
        }
        Change(() => Filters.IsMatching = matching);
    }

    private void Reverse_Click(object sender, RoutedEventArgs e)
    {
        ApplyEntries(); // typed just before it
        if (Filters.HasEntries) Change(() => Filters.IsReversed = !Filters.IsReversed);
    }

    // As soon as something is typed, before it goes to work
    private void OpenReverse()
    {
        ReverseRow.IsEnabled = new MatchEntries(Entries.Text).Count > 0;
        ReverseRow.Opacity = ReverseRow.IsEnabled ? 1 : 0.5;
    }

    private void Entries_TextChanged(object sender, TextChangedEventArgs e)
    {
        OpenReverse();
        EntriesHint.Visibility = Entries.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _typed.Stop();
        if (Entries.Text != Filters.MatchText) _typed.Start();
    }

    private void Entries_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ApplyEntries();
        e.Handled = true;
    }

    /// <summary>
    /// The keywords go to work now, however little ago they were typed. Only what was typed here since the last time: they may
    /// have been changed elsewhere, and the box still has the old ones as the window closes.
    /// </summary>
    public void ApplyEntries()
    {
        if (!_typed.IsEnabled) return;
        _typed.Stop();
        Change(() => Filters.Match(Entries.Text));
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>From a list to all the filters, and from those out.</summary>
    private void GoBack()
    {
        if (_showing == Showing.Filters) Close();
        else Show(Showing.Filters);
    }

    private void Close()
    {
        ApplyEntries();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }
}
