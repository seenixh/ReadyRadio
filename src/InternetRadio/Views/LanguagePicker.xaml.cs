using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;
using InternetRadio.Services;

namespace InternetRadio.Views;

/// <summary>
/// The window with the languages of a world map's stations, to tick the ones it shows, with "Every language" ticked while
/// none is, "Language not listed" for the stations that don't say, and "Strict filter" to leave out the stations with a
/// name in another language. A box finds a language among many. Each choice takes effect at once, on both maps, and the
/// window stays open for more.
/// </summary>
public partial class LanguagePicker : UserControl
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

    private readonly MapLanguagesService _service = App.Instance.MapLanguages;
    private readonly Func<IReadOnlyList<MapStation>> _stations;
    private List<MapLanguage> _languages = new();
    private MapLanguage _notListed = new(MapLanguagesService.NotListed, 0, false);

    private LanguagePicker(Func<IReadOnlyList<MapStation>> stations)
    {
        InitializeComponent();
        _stations = stations;
        AutomationProperties.SetName(this, "Languages on the map");
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Escape) return;
            CloseRequested?.Invoke(this, EventArgs.Empty);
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

    private event EventHandler? CloseRequested;

    /// <summary>Opens the window by a map.</summary>
    /// <param name="stations">The map's stations, before the languages.</param>
    /// <param name="themed">In the app's theme rather than dark.</param>
    /// <param name="place">Where it goes: given its size and its target's in screen pixels, and the shadow's in both.</param>
    public static (Popup Popup, LanguagePicker Picker) Open(FrameworkElement target, Func<IReadOnlyList<MapStation>> stations, bool themed,
        Func<Size, Size, double, Point[]> place)
    {
        var picker = new LanguagePicker(stations);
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
        bool every = !_service.IsOn;
        EveryCheck.Visibility = every ? Visibility.Visible : Visibility.Hidden;
        EveryName.FontWeight = every ? FontWeights.SemiBold : FontWeights.Normal;
        NotListedCheck.Visibility = _notListed.IsChosen ? Visibility.Visible : Visibility.Hidden;
        NotListedName.FontWeight = _notListed.IsChosen ? FontWeights.SemiBold : FontWeights.Normal;
        NotListedDetail.Text = _notListed.Detail;
        var all = _stations();
        bool strict = _service.IsStrict;
        int left = _service.LeftOut(all);
        StrictCheck.Visibility = strict ? Visibility.Visible : Visibility.Hidden;
        StrictName.FontWeight = strict ? FontWeights.SemiBold : FontWeights.Normal;
        StrictDetail.Text = left > 0 ? $"{left:N0} left out" : "";
        Reach.Text = every ? $"The map shows all {all.Count:N0} stations" : $"The map shows {_service.Filter(all.ToList()).Count:N0} of {all.Count:N0} stations";
    }

    private void Find_TextChanged(object sender, TextChangedEventArgs e) => ShowLanguages();

    private void Language_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is MapLanguage language) Toggle(language);
    }

    private void NotListed_Click(object sender, RoutedEventArgs e) => Toggle(_notListed);

    private void Strict_Click(object sender, RoutedEventArgs e)
    {
        _service.IsStrict = !_service.IsStrict;
        // The languages' counts follow it, and the list stays where it was
        double at = Scroller.VerticalOffset;
        Reload();
        Scroller.ScrollToVerticalOffset(at);
    }

    private void Toggle(MapLanguage language)
    {
        language.IsChosen = !language.IsChosen;
        _service.Set(language.Name, language.IsChosen);
        Refresh();
    }

    private void Every_Click(object sender, RoutedEventArgs e)
    {
        foreach (var l in _languages) l.IsChosen = false;
        _notListed.IsChosen = false;
        _service.Clear();
        Refresh();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
