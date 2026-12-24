using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using InternetRadio.Services;
using InternetRadio.ViewModels;

namespace InternetRadio.Views;

/// <summary>
/// The random key's right-click window: whether it picks from your saved stations, and how many stars they need for it,
/// or from every station in the world, or only those the world map's filters leave while any is on, with a link to those
/// filters; and the countries of the stations, to tick the ones it picks from, with "Every country" ticked while none is. A
/// box finds a country among many. Each choice takes effect at once, and the window stays open for more.
/// </summary>
public partial class RandomPicker : UserControl
{
    private readonly WidgetViewModel _vm;
    private List<RandomCountry> _countries = new();
    private bool _loadingWorld;

    public RandomPicker(WidgetViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        AutomationProperties.SetName(this, "Random station: choose what it picks from");
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Escape) return;
            CloseRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        };
        for (int stars = 0; stars <= StarScale.Most; stars++)
        {
            int least = stars;
            string marks = new('★', stars);
            var level = new Button
            {
                Style = (Style)Resources["LevelKey"],
                Content = stars == 0 ? "Any" : stars == StarScale.Most ? marks : marks + " & up",
            };
            AutomationProperties.SetName(level, stars == 0 ? "Any saved station" : StarScale.AtLeast(stars));
            level.Click += (_, _) => PickStars(least);
            StarLevels.Children.Add(level);
        }
        LoadCountries();
        if (_vm.RandomFrom == RandomSource.World && !_vm.WorldLoaded) _ = LoadWorldAsync();
    }

    public event EventHandler? CloseRequested;
    public event EventHandler? PlayRequested;
    public event EventHandler? FiltersRequested;

    /// <summary>The countries of the stations it picks from now (saved ones, or the world's).</summary>
    private void LoadCountries()
    {
        _countries = _loadingWorld ? new List<RandomCountry>() : _vm.RandomCountryChoices();
        ShowCountries();
        Refresh();
    }

    /// <summary>
    /// The countries whose name has what's typed in the find box (all of them, with nothing typed). The ones ticked are on top;
    /// one ticked in the list stays where it is until the list is shown anew, so the rows don't move under the mouse.
    /// </summary>
    private void ShowCountries()
    {
        string find = Find.Text.Trim();
        FindHint.Visibility = find.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var shown = _countries
            .Where(c => find.Length == 0 || c.Name.Contains(find, StringComparison.CurrentCultureIgnoreCase) || c.Code.Equals(find, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(c => c.IsChosen).ToList();
        Countries.ItemsSource = shown;
        string? none = _loadingWorld ? "Getting the world's stations…"
            : _countries.Count == 0 ? (_vm.RandomFrom == RandomSource.World
                ? !_vm.WorldLoaded ? "The world's stations aren't here yet."
                    : "The world map's filters leave no stations to pick from."
                : _vm.SavedWithStars(_vm.RandomStars) == 0 ? "It has no stations to pick from yet."
                : "None of these stations say what country they're from, so it picks from all of them.")
            : shown.Count == 0 ? $"No country has “{find}” in its name."
            : null;
        NoCountries.Text = none ?? "";
        NoCountries.Visibility = none != null ? Visibility.Visible : Visibility.Collapsed;
        Scroller.Visibility = shown.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Refresh()
    {
        var from = _vm.RandomFrom;
        void Show(RandomSource source, UIElement dot, TextBlock name)
        {
            dot.Visibility = from == source ? Visibility.Visible : Visibility.Hidden;
            name.FontWeight = from == source ? FontWeights.SemiBold : FontWeights.Normal;
        }
        Show(RandomSource.Saved, SavedDot, SavedName);
        Show(RandomSource.World, WorldDot, WorldName);
        var (saved, everywhere) = _vm.RandomSourceSizes;
        int stars = _vm.RandomStars, rated = _vm.SavedWithStars(stars);
        SavedDetail.Text = saved == 0 ? "You haven't saved any yet"
            : from == RandomSource.World || stars == 0 ? saved == 1 ? "1 station" : $"{saved:N0} stations"
            : $"{(rated == 0 ? "None" : $"{rated:N0}")} of {saved:N0} {(rated == 1 ? "has" : "have")} {(stars == StarScale.Most ? "3 stars" : stars == 1 ? "1 star or more" : $"{stars} stars or more")}";
        StarLevels.Visibility = from == RandomSource.Saved ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < StarLevels.Children.Count; i++)
        {
            int count = _vm.SavedWithStars(i);
            var level = (Button)StarLevels.Children[i];
            level.Tag = i == stars ? "On" : null;
            level.ToolTip = (i == 0 ? "Any saved station" : StarScale.AtLeast(i)) + (count == 1 ? ": 1 station" : $": {count:N0} stations");
        }
        bool filtered = from == RandomSource.World && _vm.MapIsFiltered, applied = filtered && _vm.RandomInMapFilters;
        FiltersRow.Visibility = filtered ? Visibility.Visible : Visibility.Collapsed;
        FiltersCheck.Visibility = applied ? Visibility.Visible : Visibility.Hidden;
        FiltersName.FontWeight = applied ? FontWeights.SemiBold : FontWeights.Normal;
        FiltersLink.Visibility = from == RandomSource.World ? Visibility.Visible : Visibility.Collapsed;
        FiltersLink.IsEnabled = !_loadingWorld && _vm.WorldLoaded; // they're chosen from the world's stations
        FiltersLink.Opacity = FiltersLink.IsEnabled ? 1 : 0.5;
        var (some, all) = _loadingWorld ? (0, 0) : _vm.RandomReach;
        WorldDetail.Text = _loadingWorld ? "Getting them…"
            : applied && everywhere > 0 ? $"{all:N0} of {everywhere:N0} stations"
            : everywhere > 0 ? $"{everywhere:N0} stations, the world map's and yours"
            : "The world map's stations and yours";

        Hint.Text = "Click the key (or press R) to play a station picked at random, or hold it for one of your 3\u2011star stations. Tick countries to pick only from their stations.";

        bool every = !_countries.Any(c => c.IsChosen) && !_loadingWorld;
        EveryCheck.Visibility = every ? Visibility.Visible : Visibility.Hidden;
        EveryName.FontWeight = every ? FontWeights.SemiBold : FontWeights.Normal;
        PlayLink.IsEnabled = !_loadingWorld;
        if (_loadingWorld)
        {
            Reach.Text = "";
            return;
        }
        Reach.Text = every ? all == 0 ? "" : $"Picks from all {all:N0}" : $"Picks from {some:N0} of {all:N0}";
    }

    /// <summary>The world's stations, the first time they're asked for: the window says so while they come.</summary>
    private async Task LoadWorldAsync()
    {
        _loadingWorld = true;
        LoadCountries();
        await _vm.LoadWorldAsync();
        _loadingWorld = false;
        LoadCountries();
    }

    private void Saved_Click(object sender, RoutedEventArgs e) => PickFrom(RandomSource.Saved);
    private void World_Click(object sender, RoutedEventArgs e) => PickFrom(RandomSource.World);

    private void PickFrom(RandomSource source)
    {
        if (_vm.RandomFrom == source) return;
        _vm.RandomFrom = source;
        if (source == RandomSource.World && !_vm.WorldLoaded) _ = LoadWorldAsync();
        else LoadCountries();
    }

    private void PickStars(int stars)
    {
        _vm.RandomStars = stars;
        LoadCountries();
    }

    private void Filters_Click(object sender, RoutedEventArgs e)
    {
        _vm.RandomInMapFilters = !_vm.RandomInMapFilters;
        LoadCountries();
    }

    private void FiltersLink_Click(object sender, RoutedEventArgs e) => FiltersRequested?.Invoke(this, EventArgs.Empty);

    private void Find_TextChanged(object sender, TextChangedEventArgs e)
    {
        ShowCountries();
        Scroller.ScrollToTop();
    }

    private void Country_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not RandomCountry country) return;
        country.IsChosen = !country.IsChosen;
        _vm.SetRandomCountry(country.Code, country.IsChosen);
        Refresh();
    }

    private void Every_Click(object sender, RoutedEventArgs e)
    {
        foreach (var c in _countries) c.IsChosen = false;
        _vm.RandomFromEveryCountry();
        ShowCountries();
        Refresh();
    }

    private void Play_Click(object sender, RoutedEventArgs e) => PlayRequested?.Invoke(this, EventArgs.Empty);
    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
