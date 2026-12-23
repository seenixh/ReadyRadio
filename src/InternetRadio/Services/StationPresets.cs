using InternetRadio.Models;

namespace InternetRadio.Services;

/// <summary>
/// The radio's presets, like a car radio's: each holds a station (put there by holding the preset while it plays, from
/// the preset's own list of saved stations, or from the Saved stations page) and plays it when pressed. A station on a
/// preset is a saved one, and it's on one preset at a time: on the radio, it has to come off the one it's on before it goes
/// on another; the Saved stations page moves it (<see cref="Move"/>). Settings keep them as station ids, in order.
/// The first 6 or 12 are the vintage radio's preset buttons; the modern radio's LCD shows from 10 to 50.
/// </summary>
public sealed class StationPresetsService
{
    /// <summary>All the presets there can be, on the LCD.</summary>
    public const int Count = PresetRules.Most;
    /// <summary>All the preset buttons there can be: two rows of six.</summary>
    public const int ButtonCount = 12;
    /// <summary>The buttons in a row.</summary>
    public const int RowSize = 6;

    private readonly SettingsService _settings;
    private readonly LibraryService _library;
    // The stations marked with their preset (Station.Preset), to unmark as they come off
    private readonly HashSet<Station> _marked = new();

    public StationPresetsService(SettingsService settings, LibraryService library)
    {
        _settings = settings;
        _library = library;
        MarkStations();
        // A station removed from the library leaves its button empty; one renamed shows its new name
        library.StationsChanged += (_, _) => RaiseChanged();
    }

    /// <summary>A preset's station changed, or how many the radio shows.</summary>
    public event EventHandler? Changed;

    private void RaiseChanged()
    {
        MarkStations();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The radio shows its presets on the modern radio's LCD, not on the vintage radio's buttons.</summary>
    public bool OnLcd => _settings.Current.WidgetStyle != "Vintage";

    /// <summary>The radio's style or the LCD's color changed, and with them perhaps the presets it shows.</summary>
    public void LookChanged() => RaiseChanged();

    /// <summary>The second row of buttons (7 to 12) is shown. Hidden, its buttons keep their stations.</summary>
    public bool SecondRow
    {
        get => _settings.Current.SecondPresetRow;
        set
        {
            if (_settings.Current.SecondPresetRow == value) return;
            _settings.Current.SecondPresetRow = value;
            _settings.Save();
            RaiseChanged();
        }
    }

    /// <summary>How many presets the LCD shows: 10, 20, 30, 40 or 50. With fewer, the ones past them keep their stations.</summary>
    public int LcdCount
    {
        get => PresetRules.FitLcd(_settings.Current.LcdPresets);
        set
        {
            int count = PresetRules.FitLcd(value);
            if (count == LcdCount) return;
            _settings.Current.LcdPresets = count;
            _settings.Save();
            RaiseChanged();
        }
    }

    /// <summary>How many presets the radio shows: on the LCD, as many as chosen; on buttons, 6, or 12 with the second row.</summary>
    public int ShownCount => OnLcd ? LcdCount : SecondRow ? ButtonCount : RowSize;

    /// <summary>The station on a preset (1 to 50): null when it has none, or its station is no longer in the library.</summary>
    public Station? StationAt(int number)
    {
        var ids = _settings.Current.StationPresets;
        return number >= 1 && number <= Math.Min(Count, ids.Count) ? _library.Get(ids[number - 1]) : null;
    }

    /// <summary>The preset (1 to 50) a station is on, leaving out one; 0 when it's on none.</summary>
    public int ButtonOf(string? stationId, int except = 0)
    {
        if (stationId == null) return 0;
        for (int n = 1; n <= Count; n++)
            if (n != except && StationAt(n)?.Id == stationId) return n;
        return 0;
    }

    /// <summary>"preset 3", or for one the radio isn't showing, where it is: "preset 9 (in the hidden second row)".</summary>
    public string Describe(int number) => number <= ShownCount ? $"preset {number}"
        : OnLcd ? $"preset {number} (hidden while the radio shows {ShownCount})"
        : number <= ButtonCount ? $"preset {number} (in the hidden second row)"
        : $"preset {number} (only the Modern LCD radio shows it)";

    /// <summary>How to take a station off the preset it's on: there, or for one that's hidden, on the Saved stations page.</summary>
    public string HowToFree(int number) => number <= ShownCount
        ? "take it off that one first: right-click it and choose Empty it."
        : "click its number on the library's Saved stations page.";

    /// <summary>
    /// Puts a saved station on a preset, in place of the one there before; or empties the preset (null). False when the
    /// station is on another preset: it has to come off that one first.
    /// </summary>
    public bool Set(int number, Station? station)
    {
        if (number < 1 || number > Count) return false;
        if (station != null && ButtonOf(station.Id, number) > 0) return false;
        var ids = _settings.Current.StationPresets;
        while (ids.Count < Count) ids.Add(null);
        if (ids[number - 1] == station?.Id) return true;
        ids[number - 1] = station?.Id;
        _settings.Save();
        RaiseChanged();
        return true;
    }

    /// <summary>
    /// Gives a saved station a preset from the Saved stations page. Coming from another preset, it trades places with the
    /// station it finds there; a station on none takes the other's place.
    /// </summary>
    public void Move(Station station, int number)
    {
        if (number < 1 || number > Count) return;
        var ids = _settings.Current.StationPresets;
        // A station that's no longer in the library doesn't trade places: its preset shows as empty
        if (number <= ids.Count && StationAt(number) == null) ids[number - 1] = null;
        PresetRules.Move(ids, station.Id, number);
        _settings.Save();
        RaiseChanged();
    }

    /// <summary>Each station knows the preset it's on, for the Saved stations page's Preset column.</summary>
    private void MarkStations()
    {
        var on = new Dictionary<Station, int>();
        for (int n = Count; n >= 1; n--)
            if (StationAt(n) is { } station) on[station] = n;
        foreach (var station in _marked.Where(s => !on.ContainsKey(s))) station.Preset = 0;
        _marked.Clear();
        int shown = ShownCount;
        foreach (var (station, number) in on)
        {
            station.Preset = number;
            station.PresetShown = number <= shown;
            _marked.Add(station);
        }
    }
}
