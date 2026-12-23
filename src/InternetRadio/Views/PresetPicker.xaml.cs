using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using InternetRadio.Models;

namespace InternetRadio.Views;

/// <summary>
/// A saved station in a preset's list: its name, its stars, the preset it's on, where it's from and what it plays. One on
/// another preset can't be picked: a station goes on one at a time.
/// </summary>
public sealed record PresetPickerRow(Station Station, string Name, string Detail, double Stars, bool IsOnThisButton, string? OnOtherButton = null)
{
    public bool CanPick => OnOtherButton == null;
}

/// <summary>
/// A preset button's right-click window: the saved stations to choose from (the one on the button ticked), a box to find
/// one, a link to the Saved stations page, and one to empty the button. <see cref="RadioPresets"/> opens it and acts on
/// what's chosen.
/// </summary>
public partial class PresetPicker : UserControl
{
    // With no more than these, they're all in view: no box to find one
    private const int FindFrom = 9;

    private readonly IReadOnlyList<PresetPickerRow> _stations;

    /// <param name="lcdCount">How many presets the LCD shows; 0 for a preset button.</param>
    public PresetPicker(int number, Station? onIt, IReadOnlyList<PresetPickerRow> stations, bool secondRow, int lcdCount)
    {
        InitializeComponent();
        _stations = stations;
        Heading.Text = $"Preset {number}";
        OnIt.Text = onIt != null ? $"On it now: {onIt.Name}" : "It's empty.";
        bool lcd = lcdCount > 0;
        string name = lcd ? "number" : "button";
        string key = lcd ? number < 10 ? $"press {number}" : $"type {number}"
            : number <= Services.StationPresetsService.RowSize ? $"press {number}" : $"press Shift+{number - Services.StationPresetsService.RowSize}";
        Hint.Text = onIt != null
            ? $"Click the {name} (or {key}) to play it. Hold the {name} to put the station playing on it instead."
            : $"Hold the {name} to put the station playing on it.";
        FindRow.Visibility = stations.Count >= FindFrom ? Visibility.Visible : Visibility.Collapsed;
        ShowStations();
        EmptyLink.Visibility = onIt != null ? Visibility.Visible : Visibility.Collapsed;
        SecondRowToggle.Visibility = lcd ? Visibility.Collapsed : Visibility.Visible;
        SecondRowCheck.Visibility = secondRow ? Visibility.Visible : Visibility.Hidden;
        CountRow.Visibility = lcd ? Visibility.Visible : Visibility.Collapsed;
        foreach (int count in Services.PresetRules.LcdCounts)
        {
            var choice = new Button { Style = (Style)Resources["CountKey"], Content = $"{count}", Tag = count == lcdCount ? "On" : null };
            AutomationProperties.SetName(choice, $"Show {count} presets");
            choice.Click += (_, _) => LcdCountPicked?.Invoke(this, count);
            Counts.Children.Add(choice);
        }
        AutomationProperties.SetName(this, $"Preset {number}: choose one of your saved stations");
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Escape) return;
            CloseRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        };
    }

    public event EventHandler<Station>? Picked;
    public event EventHandler? EmptyRequested;
    public event EventHandler? SavedStationsRequested;
    public event EventHandler? CloseRequested;
    public event EventHandler? SecondRowToggled;
    public event EventHandler<int>? LcdCountPicked;

    /// <summary>The stations that have every word typed in the find box, in their name, country or genres (all, with nothing typed).</summary>
    private void ShowStations()
    {
        var words = Find.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        FindHint.Visibility = Find.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        bool Has(string? text, string word) => text?.Contains(word, StringComparison.CurrentCultureIgnoreCase) == true;
        var shown = words.Length == 0 ? _stations
            : _stations.Where(r => words.All(w => Has(r.Name, w) || Has(r.Station.Country, w) || Has(r.Station.Tags, w))).ToList();
        Stations.ItemsSource = shown;
        Stations.Visibility = shown.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        NoStations.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoStations.Text = _stations.Count > 0 ? $"None of your saved stations have “{Find.Text.Trim()}”."
            : "You haven't saved any stations yet. Play one and press the radio symbol to save it, or hold this preset to save it and put it here.";
    }

    private void Find_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_stations != null) ShowStations();
    }

    private void Station_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is PresetPickerRow row) Picked?.Invoke(this, row.Station);
    }

    private void Empty_Click(object sender, RoutedEventArgs e) => EmptyRequested?.Invoke(this, EventArgs.Empty);
    private void OpenSaved_Click(object sender, RoutedEventArgs e) => SavedStationsRequested?.Invoke(this, EventArgs.Empty);
    private void SecondRow_Click(object sender, RoutedEventArgs e) => SecondRowToggled?.Invoke(this, EventArgs.Empty);
    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
