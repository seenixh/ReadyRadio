using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using InternetRadio.Models;
using InternetRadio.Services;

namespace InternetRadio.Views;

/// <summary>A preset to choose for a station: its number, the station on it now, and whether that's the one choosing.</summary>
public sealed record PresetNumber(int Number, Station? On, bool IsHere)
{
    public bool HasStation => On != null;
    public string Name => On != null ? $"Preset {Number}, {On.Name}" : $"Preset {Number}, empty";
}

/// <summary>
/// The window that gives a station its preset, from the Saved stations page's Preset column or a station's menu: the radio's
/// presets, to pick one. An empty one takes the station; one with a station trades places with it, or gives way to a
/// station that's on none. It can take the station off its preset, and show ten more presets on the radio's LCD.
/// </summary>
public partial class PresetNumbers : UserControl
{
    private const double Shadow = 14; // the see-through margin the card's shadow is drawn in

    private readonly Station _station;
    private readonly StationPresetsService _presets;

    private PresetNumbers(Station station)
    {
        InitializeComponent();
        _station = station;
        _presets = App.Instance.Presets;
        AutomationProperties.SetName(this, $"Preset for {station.Name}");
        Refresh();
    }

    private event EventHandler? CloseRequested;

    /// <summary>
    /// Opens it under what was clicked (or over it, when there's no room), or at the pointer with nothing given. A
    /// station that isn't in the library joins it when it gets a preset.
    /// </summary>
    public static void Open(Station station, UIElement? under)
    {
        var numbers = new PresetNumbers(station);
        var card = new Border
        {
            Child = numbers,
            Padding = new Thickness(14, 12, 14, 12),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(Shadow),
            Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Direction = 270, Opacity = 0.35, Color = Colors.Black },
        };
        card.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorQuarternaryBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        var popup = new Popup
        {
            Child = card,
            PlacementTarget = under,
            Placement = under != null ? PlacementMode.Bottom : PlacementMode.MousePoint,
            VerticalOffset = 4, // from the card: the margin for its shadow doesn't count
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
            StaysOpen = false,
        };
        numbers.CloseRequested += (_, _) => popup.IsOpen = false;
        popup.Opened += (_, _) => numbers.Focus();
        popup.IsOpen = true;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key != Key.Escape) return;
        CloseRequested?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }

    private void Refresh()
    {
        int on = _presets.ButtonOf(_station.Id), shown = _presets.ShownCount;
        Heading.Text = $"Preset for {_station.Name}";
        Hint.Text = on == 0 ? "Pick a number. The station on it now, if any, comes off it."
            : on > shown ? $"It's on {_presets.Describe(on)}. Pick a number to move it."
            : "Pick a number to move it. A station that's on it already trades places with it.";
        Numbers.ItemsSource = Enumerable.Range(1, shown).Select(n => new PresetNumber(n, _presets.StationAt(n), n == on)).ToList();
        Pointed.Text = "";
        OffLink.Content = $"Take off preset {on}";
        OffLink.Visibility = on > 0 ? Visibility.Visible : Visibility.Collapsed;
        bool more = _presets.OnLcd && _presets.LcdCount < PresetRules.Most;
        MoreLink.Content = $"Show {PresetRules.LcdRow} more presets on the radio";
        MoreLink.Visibility = more ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Point(PresetNumber? number)
    {
        int on = _presets.ButtonOf(_station.Id);
        Pointed.Text = number switch
        {
            null => "",
            { IsHere: true } => $"{number.Number}: it's here now",
            { On: null } => $"{number.Number}: empty",
            _ => on > 0 ? $"{number.Number}: {number.On!.Name}, which would move to {on}" : $"{number.Number}: {number.On!.Name}, which would come off it",
        };
    }

    private void Number_Enter(object sender, MouseEventArgs e) => Point((sender as FrameworkElement)?.DataContext as PresetNumber);
    private void Number_Leave(object sender, MouseEventArgs e) => Point(null);
    private void Number_Focus(object sender, KeyboardFocusChangedEventArgs e) => Point((sender as FrameworkElement)?.DataContext as PresetNumber);

    private void Number_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PresetNumber number) return;
        CloseRequested?.Invoke(this, EventArgs.Empty);
        if (number.IsHere) return;
        if (App.Instance.Library.Adopt([_station]).FirstOrDefault() is { } saved) _presets.Move(saved, number.Number);
    }

    private void Off_Click(object sender, RoutedEventArgs e)
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
        if (_presets.ButtonOf(_station.Id) is var on and > 0) _presets.Set(on, null);
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        _presets.LcdCount += PresetRules.LcdRow;
        Refresh();
    }
}
