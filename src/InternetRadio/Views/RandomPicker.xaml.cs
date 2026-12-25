using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using InternetRadio.Services;
using InternetRadio.ViewModels;

namespace InternetRadio.Views;

/// <summary>
/// The random key's right-click window: whether it picks from your saved stations, and how many stars they need for it,
/// or from every station in the world, with the ones that give no exact location or without them, and only those its filters
/// leave, with a button to those. Each choice takes effect at once, and the window stays open for more.
/// </summary>
public partial class RandomPicker : UserControl
{
    private readonly WidgetViewModel _vm;
    private bool _loadingWorld, _loadingUndisclosed;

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
        Refresh();
        _ = LoadStationsAsync();
    }

    /// <summary>About how many stations give no exact location, to say so before the list of them has been here.</summary>
    private const int UsualUndisclosed = 45_000;

    public event EventHandler? CloseRequested;
    public event EventHandler? PlayRequested;
    public event EventHandler? FiltersRequested;

    /// <summary>As high as its filters' window with this room, which comes in its place. With less than it needs, it scrolls.</summary>
    public void Fit(double room) => Height = FilterPicker.HeightIn(room);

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
        bool undisclosed = _vm.RandomUndisclosed;
        UndisclosedRow.Visibility = from == RandomSource.World ? Visibility.Visible : Visibility.Collapsed;
        UndisclosedCheck.Visibility = undisclosed ? Visibility.Visible : Visibility.Hidden;
        UndisclosedName.FontWeight = undisclosed ? FontWeights.SemiBold : FontWeights.Normal;
        bool filtered = _vm.RandomIsFiltered;
        FiltersPart.Visibility = from == RandomSource.World ? Visibility.Visible : Visibility.Collapsed;
        FiltersButton.Tag = filtered ? "On" : null;
        string words = App.Instance.Filters.Random.Words;
        FiltersWords.Text = char.ToUpper(words[0]) + words[1..];
        var (some, all, without) = _loadingWorld ? (0, 0, 0) : _vm.RandomReach;
        WorldDetail.Text = _loadingWorld ? "Getting them…"
            : filtered && everywhere > 0 ? $"{some - without:N0} of {everywhere:N0} stations"
            : everywhere > 0 ? $"{everywhere:N0} stations, the world map's and yours"
            : "The world map's stations and yours";
        int extra = _vm.UndisclosedCount; // 0 until they've been here once
        UndisclosedDetail.Text = undisclosed && _loadingUndisclosed ? "Getting them…"
            : undisclosed && !_loadingWorld && !_vm.UndisclosedLoaded ? "Couldn't get them. Check the internet connection."
            : extra == 0 && !_vm.UndisclosedLoaded ? $"About {UsualUndisclosed:N0} stations"
            : filtered && undisclosed ? $"{without:N0} of {extra:N0} stations"
            : $"{extra:N0} stations";
        UndisclosedTip.Text = $"Enabling this option adds an additional {(extra == 0 && !_vm.UndisclosedLoaded ? $"{UsualUndisclosed:N0} or so" : $"{extra:N0}")} radio stations to search. " +
                              "These radio stations do not disclose an exact location other than their corresponding country, which is why they're not added to the world map.";

        Hint.Text = "Click the key (or press R) to play a station picked at random, or hold it for one of your 3\u2011star stations.";

        PlayLink.IsEnabled = !_loadingWorld;
        if (_loadingWorld)
        {
            Reach.Text = "";
            return;
        }
        Reach.Text = filtered ? $"Picks from {some:N0} of {all:N0}" : all == 0 ? "" : $"Picks from all {all:N0}";
    }

    /// <summary>
    /// The world's stations, the first time they're asked for, and the ones without an exact location if it picks from them:
    /// the window says so while they come. (While those do, the rest of it is there to use.)
    /// </summary>
    private async Task LoadStationsAsync()
    {
        if (_vm.RandomFrom == RandomSource.World && !_vm.WorldLoaded)
        {
            _loadingWorld = true;
            Refresh();
            await _vm.LoadWorldAsync();
            _loadingWorld = false;
            Refresh();
        }
        if (_vm.RandomFrom == RandomSource.World && _vm.RandomUndisclosed && !_vm.UndisclosedLoaded)
        {
            _loadingUndisclosed = true;
            Refresh();
            await _vm.LoadUndisclosedAsync(wait: true);
            _loadingUndisclosed = false;
            Refresh();
        }
    }

    private void Saved_Click(object sender, RoutedEventArgs e) => PickFrom(RandomSource.Saved);
    private void World_Click(object sender, RoutedEventArgs e) => PickFrom(RandomSource.World);

    private void PickFrom(RandomSource source)
    {
        if (_vm.RandomFrom == source) return;
        _vm.RandomFrom = source;
        Refresh();
        _ = LoadStationsAsync();
    }

    private void PickStars(int stars)
    {
        _vm.RandomStars = stars;
        Refresh();
    }

    private void Undisclosed_Click(object sender, RoutedEventArgs e)
    {
        _vm.RandomUndisclosed = !_vm.RandomUndisclosed;
        Refresh();
        _ = LoadStationsAsync();
    }

    private void Filters_Click(object sender, RoutedEventArgs e) => FiltersRequested?.Invoke(this, EventArgs.Empty);

    private void Play_Click(object sender, RoutedEventArgs e) => PlayRequested?.Invoke(this, EventArgs.Empty);
    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
