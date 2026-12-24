using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Threading;
using InternetRadio.Infrastructure;
using InternetRadio.Models;
using InternetRadio.Services;

namespace InternetRadio.ViewModels;

/// <summary>One of the radio's presets, a button or a number on the LCD: the station on it, if any, and whether it's the one playing.</summary>
public sealed class PresetKey : ObservableObject
{
    private Station? _station;
    private string? _name;
    private bool _isPlaying;

    public PresetKey(int number) => Number = number;

    public int Number { get; }

    public Station? Station => _station;

    public bool HasStation => _station != null;

    /// <summary>Its station is the one playing: its number lights.</summary>
    public bool IsPlaying => _isPlaying;

    /// <summary>"1. Classic Vinyl HD", and that right-clicking it shows more; for an empty one, how to fill it.</summary>
    public string ToolTip => _station is { } s
        ? $"{Number}. {s.Name}\nRight click for more..."
        : $"Preset {Number} is empty\nHold it to put the station playing on it.\nRight-click it to choose one of your saved stations for it.";

    /// <summary>What the LCD says while the pointer is on its number: "7 · Talk 880", or how to fill an empty one.</summary>
    public string LcdText => _station is { } s ? $"{Number} · {s.Name}" : $"{Number} · Empty: hold to store";

    internal void Update(Station? station, bool playing)
    {
        if (ReferenceEquals(station, _station) && station?.Name == _name && playing == _isPlaying) return;
        _station = station;
        _name = station?.Name;
        _isPlaying = playing;
        OnPropertyChanged(string.Empty);
    }
}

/// <summary>
/// A brief note over a preset button: what just went on it, or how to put a station on it. With one stored, its number
/// on the LCD blinks too.
/// </summary>
public sealed record PresetNote(int Number, string Title, string Text, bool Stored = false);

/// <summary>A station was saved or removed, or a song went on the favorite songs or came off them, with its button on the radio.</summary>
public sealed record FavoriteNote(bool IsStation, bool Added, string Name);

/// <summary>What the random key picks from: your saved stations (all, or the ones with enough stars), or every station in the world.</summary>
public enum RandomSource { Saved, World }

/// <summary>A country in the random key's window: how many of the stations it picks from are from it, and whether it's ticked.</summary>
public sealed class RandomCountry : ObservableObject
{
    private bool _isChosen;

    public RandomCountry(string code, string name, int count, bool isChosen)
    {
        Code = code;
        Name = name;
        Count = count;
        _isChosen = isChosen;
    }

    public string Code { get; }
    public string Name { get; }
    public int Count { get; }
    public string Detail => Count == 1 ? "1 station" : $"{Count:N0} stations";

    public bool IsChosen
    {
        get => _isChosen;
        set => Set(ref _isChosen, value);
    }
}

public sealed class BandOption
{
    public BandOption(string id, string name, string shortName)
    {
        Id = id;
        Name = name;
        ShortName = shortName;
    }

    public string Id { get; }
    public string Name { get; }
    public string ShortName { get; }
    public override string ToString() => Name;
}

/// <summary>
/// State for the radio. "Bands" are station sets: saved stations, the top rated ones, or one of the user's lists.
/// Turning the tuning knob moves the needle immediately; the station starts once the knob rests.
/// </summary>
public sealed class WidgetViewModel : ObservableObject
{
    private readonly App _app;
    private readonly DispatcherTimer _tuneDelay;
    private readonly DispatcherTimer _rebuildDelay;
    private IReadOnlyList<Station> _stations = Array.Empty<Station>();
    private BandOption _band;
    private int _tunedIndex = -1;
    private bool _isTuning;
    private double _tuningAngle;

    // The station being tuned to, and the list it's in: the band, or what the station playing was picked from
    private Station? _tuningTo;
    private IReadOnlyList<Station>? _tuningIn;

    // What was being stepped through when the band changed (or an older copy of the band): next and previous go through
    // the band instead
    private IReadOnlyList<Station>? _leftQueue;

    // WX plays the local weather on top of the band, which stays as it was: the dial keeps its stations, and its needle
    // stays on the station from before. What WX (or BAND) goes back to: the station that was playing (null when the
    // radio was off), the one the radio showed, and what next and previous stepped through.
    private bool _weather;
    private Station? _returnStation, _returnShown;
    private IReadOnlyList<Station>? _returnQueue;

    // Tuned to the weather band itself, with BAND: the band and station WX goes back to
    private string? _returnBand;
    private Station? _bandReturnStation;

    // A severe weather alert put the weather on by itself: the WX key goes back at once, even while the alert is new
    private bool _interrupted;

    public WidgetViewModel(App app)
    {
        _app = app;
        Player = app.Player;
        Recorder = app.Recorder;
        SleepTimer = app.SleepTimer;

        _tuneDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
        _tuneDelay.Tick += (_, _) =>
        {
            _tuneDelay.Stop();
            CommitTuning();
        };
        _rebuildDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _rebuildDelay.Tick += (_, _) =>
        {
            _rebuildDelay.Stop();
            RebuildBands();
            RebuildStations();
        };

        RebuildBands();
        _band = Bands.FirstOrDefault(b => b.Id == app.Settings.Current.WidgetBand) ?? Bands[0];
        RebuildStations();

        Player.PropertyChanged += OnPlayerChanged;
        app.Library.StationsChanged += (_, _) =>
        {
            RaiseStation();
            ScheduleRebuild();
        };
        app.Library.ListsChanged += (_, _) => ScheduleRebuild();
        app.StationRatings.Changed += (_, _) =>
        {
            RaiseStation();
            if (_band.Id == TopBand) ScheduleRebuild();
        };
        app.Music.Changed += (_, _) => ScheduleRebuild();
        app.MapFilters.Changed += (_, _) =>
        {
            if (!RandomInMapFilters) return;
            _randomPlayed.Clear();
            OnPropertyChanged(nameof(RandomToolTip));
        };
        app.Weather.Changed += (_, _) =>
        {
            if (_band.Id != "wx") return;
            RebuildStations();
        };
        app.Weather.PropertyChanged += (_, e) =>
        {
            if ((_band.Id == "wx" || _weather) && e.PropertyName == nameof(WeatherService.IsSearching)) RaiseAll();
        };
        if (_band.Id == "wx") _ = app.Weather.EnsureFreshAsync();
        app.Local.Changed += (_, _) =>
        {
            if (_band.Id == LocalBand) RebuildStations();
        };
        app.Local.PropertyChanged += (_, e) =>
        {
            if (_band.Id == LocalBand && e.PropertyName == nameof(LocalStationsService.IsSearching)) RaiseAll();
        };
        app.AlbumArt.PropertyChanged += (_, _) => RaiseModern();
        app.Presets.Changed += (_, _) =>
        {
            UpdatePresets();
            OnPropertyChanged(nameof(SecondPresetRow));
            SyncLcd();
        };
        _typingDone = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        _typingDone.Tick += (_, _) => FinishTyping();
        SyncLcd();
    }

    public PlayerService Player { get; }

    /// <summary>The radio's presets: the first 6 or 12 are the vintage radio's buttons, and the LCD shows <see cref="LcdKeys"/>.</summary>
    public IReadOnlyList<PresetKey> Presets { get; } =
        Enumerable.Range(1, StationPresetsService.Count).Select(n => new PresetKey(n)).ToArray();

    /// <summary>The presets on the modern radio's LCD, 10 to 50 of them; none on the vintage radio.</summary>
    public IReadOnlyList<PresetKey> LcdKeys { get; private set; } = Array.Empty<PresetKey>();

    public StreamRecorder Recorder { get; }
    public SleepTimerService SleepTimer { get; }
    public ObservableCollection<BandOption> Bands { get; } = new();

    public BandOption Band
    {
        get => _band;
        set
        {
            if (value == null || value == _band) return;
            // Picking a band while the weather plays goes back to what was playing first
            ReturnFromWeather();
            // Tuning to the weather band remembers what to come back to; any other change forgets it
            _returnBand = value.Id == "wx" ? _band.Id : null;
            _bandReturnStation = value.Id == "wx" && Player.IsActive ? Player.CurrentStation : null;
            _interrupted = false;
            CancelTuning();
            _leftQueue = Player.Queue;
            Set(ref _band, value);
            _app.Settings.Current.WidgetBand = value.Id;
            KeepWeather();
            RebuildStations();
            if (value.Id == "wx") _ = _app.Weather.EnsureFreshAsync();
            if (value.Id == LocalBand) _ = _app.Local.EnsureFreshAsync();
        }
    }

    public IReadOnlyList<Station> Stations => _stations;
    public int StationCount => _stations.Count;

    /// <summary>Index of the station under the needle (the playing one, or the one being tuned to).</summary>
    public int TunedIndex => _tunedIndex;

    public double NeedlePosition => _tunedIndex < 0
        ? (_stations.Count == 0 ? 0.5 : 0.04)
        : Controls.TuningDial.PositionFor(_tunedIndex, _stations.Count);

    public bool IsTuning => _isTuning;
    public bool IsOn => Player.IsActive || _isTuning;
    public double VolumeAngle => -135 + 2.7 * Player.Volume;
    public double TuningAngle => _tuningAngle;

    public Station? DisplayStation => _isTuning && _tuningTo != null ? _tuningTo : Player.CurrentStation;

    public string DisplayName
    {
        get
        {
            if (DisplayStation is { } s) return s.Name;
            if (_band.Id == "wx") return "WEATHER BAND";
            if (_band.Id == LocalBand) return "LOCAL STATIONS";
            return _stations.Count == 0 ? "NO STATIONS" : "INTERNET RADIO";
        }
    }

    public string DisplayLine
    {
        get
        {
            if (_isTuning) return "Tuning…";
            // WX pressed, and the weather stations are still being looked for
            if (_weather && !IsWeatherStation(Player.CurrentStation))
                return _app.Weather.IsSearching ? "Searching for local weather stations…" : "Tuning to the weather…";
            if (_band.Id == "wx" && Player.CurrentStation == null)
            {
                var wx = _app.Weather;
                if (wx.IsSearching) return "Searching for local weather stations…";
                if (_stations.Count == 0) return wx.HasSearched ? "No weather stations found for your area" : "Press ⏻ to find local weather stations";
                if (wx.IsFallback) return $"Nothing local found · showing all of {wx.CountryName}";
                string count = $"{_stations.Count:N0} weather station{(_stations.Count == 1 ? "" : "s")}";
                return wx.EffectiveScope switch
                {
                    "all" => count + " worldwide",
                    "country" => $"{count} in {wx.CountryName}",
                    _ => $"{count} near {(string.IsNullOrWhiteSpace(wx.Area.Town) ? wx.Area.State ?? wx.CountryName : wx.Area.Town)}",
                };
            }
            if (_band.Id == LocalBand && Player.CurrentStation == null)
            {
                var local = _app.Local;
                if (local.IsSearching) return "Looking for stations near you…";
                if (_stations.Count == 0)
                    return !local.HasArea ? "Press ⏻ to set your area" : local.HasSearched ? "No stations found near you" : "Press ⏻ to find the stations near you";
                return $"{_stations.Count:N0} station{(_stations.Count == 1 ? "" : "s")} {local.PlaceText}";
            }
            if (_stations.Count == 0 && Player.CurrentStation == null)
                return _band.Id == MusicBand ? "Add your music in the library"
                    : _band.Id == TopBand ? "Give stations 3 stars to have them here"
                    : "Open the library to add stations";
            if (Player.CurrentStation == null) return "Press ⏻ or turn the tuning knob";
            if (Player.State == PlaybackState.Playing && Art.SongText is { } song) return song;
            return Player.StatusText;
        }
    }

    public string BandLabel => $"{_band.ShortName} · {_stations.Count:N0}";

    public string PositionText => _tunedIndex >= 0 ? $"{_tunedIndex + 1:N0} / {_stations.Count:N0}" : $"— / {_stations.Count:N0}";

    /// <summary>The station that's playing is one of the saved stations.</summary>
    public bool IsSaved => Player.CurrentStation is { IsLocal: false } s && _app.Library.FindExisting(s.RadioBrowserId, s.StreamUrl) != null;

    /// <summary>A station is playing (or was last), not a song from My music: it can be saved and rated.</summary>
    public bool CanRateStation => Player.CurrentStation is { IsLocal: false };

    /// <summary>The stars of the station that's playing. Giving some to one that isn't saved saves it.</summary>
    public double StationStars
    {
        get => CanRateStation ? Player.CurrentStation!.Rating : 0;
        set
        {
            SettleTuning();
            if (Player.CurrentStation is not { IsLocal: false } s) return;
            bool saved = IsSaved;
            s.Rating = value;
            if (!saved && IsSaved) FavoriteNoted?.Invoke(this, new FavoriteNote(true, true, s.Name));
            RaiseStation();
        }
    }

    /// <summary>The station playing, whether it's saved or its stars changed.</summary>
    private void RaiseStation()
    {
        OnPropertyChanged(nameof(IsSaved));
        OnPropertyChanged(nameof(CanRateStation));
        OnPropertyChanged(nameof(StationStars));
    }

    /// <summary>The weather is on, with WX or on the weather band: the WX key is down and lit.</summary>
    public bool IsWeatherOn => _weather || _band.Id == "wx";

    /// <summary>The band itself is the weather band (picked with BAND), rather than WX playing the weather over a band.</summary>
    public bool IsWeatherBand => _band.Id == "wx";

    private bool IsWeatherStation(Station? station) => station != null && _app.Weather.Find(station.Id) != null;

    /// <summary>The band is the user's own music rather than stations.</summary>
    public bool IsMusicBand => _band.Id == MusicBand;

    private const string MusicBand = "music";
    /// <summary>The stations with three stars. It was the favorites' band, and keeps its name in the settings.</summary>
    private const string TopBand = "fav";
    private const string LocalBand = "local";

    // ------------------------------------------------------------------ modern radio

    public AlbumArtService Art => _app.AlbumArt;

    /// <summary>The liked songs, for the heart on the radio.</summary>
    public LikedSongsService Liked => _app.Liked;

    /// <summary>A card to show over the radio: its station or song button was pressed.</summary>
    public event EventHandler<FavoriteNote>? FavoriteNoted;

    /// <summary>Likes the song that's playing, or unlikes it.</summary>
    public void ToggleLike()
    {
        if (!_app.Liked.CanLikeCurrent) return;
        string line = Player.NowPlaying!;
        var before = _app.Liked.Find(line);
        bool added = _app.Liked.ToggleCurrent();
        var song = before ?? _app.Liked.Find(line);
        FavoriteNoted?.Invoke(this, new FavoriteNote(false, added, string.IsNullOrWhiteSpace(song?.Title) ? line.Trim() : song.Title));
    }

    /// <summary>Puts the song that's playing on the liked songs, if it isn't one of them.</summary>
    public void AddLike()
    {
        if (_app.Liked.CurrentOnList == false) ToggleLike();
    }

    /// <summary>Takes the song that's playing off the liked songs, if it's one of them.</summary>
    public void RemoveLike()
    {
        if (_app.Liked.CurrentOnList == true) ToggleLike();
    }

    public Services.Visualizer.VisualizerService Visualizer => _app.Visualizer;

    /// <summary>A song is playing and we know its title.</summary>
    public bool ShowSong => !_isTuning && Player.CurrentStation != null && Player.State == PlaybackState.Playing && Art.HasSong;

    /// <summary>Big line: the song, or the station when there's no song information.</summary>
    public string ModernTitle => ShowSong
        ? Art.Title!
        : DisplayStation?.Track is { } song ? song.Title
        : DisplayStation?.Name ?? (_band.Id == "wx" ? "Weather band" : _band.Id == LocalBand ? "Local stations" : _band.Id == MusicBand ? "My music"
            : _stations.Count == 0 ? "No stations yet" : App.AppName);

    /// <summary>Second line: the artist, or what the radio is doing.</summary>
    public string ModernSubtitle => ShowSong ? Art.Artist ?? Player.StatusText
        : DisplayLine.Replace("Press ⏻ or turn the tuning knob", "Press play, or pick a spot on the dial")
                     .Replace("Press ⏻", "Press play");

    /// <summary>Third line: album and year, when known.</summary>
    public string? ModernDetail => ShowSong ? Art.AlbumLine : null;

    /// <summary>The album and year after the artist, on the modern radio's line for both: "  ·  album · year", or nothing.</summary>
    public string ModernDetailSuffix => ModernDetail is { Length: > 0 } detail ? "  ·  " + detail : "";

    /// <summary>The artist's line in full, album and year included: its tooltip.</summary>
    public string ModernSubtitleLine => ModernSubtitle + ModernDetailSuffix;

    /// <summary>Small line above the title: the station while a song shows, otherwise where the station is from.</summary>
    public string ModernContext
    {
        get
        {
            if (ShowSong) return Player.CurrentStation!.IsLocal ? "My music" : Player.CurrentStation!.Name;
            if (DisplayStation is { } s)
            {
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(s.Country)) parts.Add(s.Country!);
                var tags = Station.SplitTags(s.Tags).Take(2).ToList();
                if (tags.Count > 0) parts.Add(string.Join(", ", tags));
                return parts.Count > 0 ? string.Join(" · ", parts) : _band.Name;
            }
            return _band.Name;
        }
    }

    public string BandName => _band.Id == "all" ? "Saved" : _band.Name; // with 50 presets there's no room for "Saved stations"

    private void RaiseModern()
    {
        OnPropertyChanged(nameof(DisplayLine));
        OnPropertyChanged(nameof(ShowSong));
        OnPropertyChanged(nameof(ModernTitle));
        OnPropertyChanged(nameof(ModernSubtitle));
        OnPropertyChanged(nameof(ModernDetail));
        OnPropertyChanged(nameof(ModernDetailSuffix));
        OnPropertyChanged(nameof(ModernSubtitleLine));
        OnPropertyChanged(nameof(ModernContext));
        OnPropertyChanged(nameof(BandName));
    }

    public string StationTooltip(double fraction)
    {
        if (_stations.Count == 0) return _band.Id == MusicBand ? "No songs yet" : "No stations in this band";
        int i = IndexAt(fraction);
        if (_stations[i].Track is { } t) return $"{t.Title}\n{t.Artist}".Trim();
        return $"{_stations[i].Name}\n{_stations[i].TagsDisplay}".Trim();
    }

    // ------------------------------------------------------------------ actions

    public void Power()
    {
        // Pressed while it tunes, the radio is on: it turns off, and the station it was tuning to doesn't come on
        bool tuning = CancelTuning();
        if (Player.IsActive || tuning)
        {
            if (Player.IsActive) Player.Stop();
            if (tuning)
            {
                SyncIndex();
                RaiseAll();
            }
            return;
        }
        if (Player.CurrentStation != null)
        {
            if (_weather) Player.Play(Player.CurrentStation, _app.Weather.BandStations);
            else Player.Play(Player.CurrentStation, _stations.Count > 0 ? _stations : null);
            return;
        }
        if (_stations.Count == 0)
        {
            if (_band.Id == "wx") _ = FindWeatherThenPlayAsync();
            else if (_band.Id == LocalBand) _ = FindLocalThenPlayAsync();
            else if (_app.Library.Stations.Count == 0) _ = PlayFirstStationAsync();
            else _app.ShowMainWindow();
            return;
        }
        var lastId = _app.Settings.Current.LastStationId;
        var station = _stations.FirstOrDefault(s => s.Id == lastId) ?? _stations[0];
        Player.Play(station, _stations);
    }

    /// <summary>
    /// Move the needle by a number of stations; playback follows when the knob stops. A station that was picked from
    /// somewhere else than the band (a dot on the map, a search) goes on through the stations it was picked from.
    /// </summary>
    public void Step(int delta, bool spinKnob = true)
    {
        var (list, at) = StepsThrough();
        if (list.Count == 0) return;
        int start = at < 0 ? (delta > 0 ? -1 : list.Count) : at;
        int next = ((start + delta) % list.Count + list.Count) % list.Count;
        if (spinKnob) _tuningAngle += 24 * Math.Sign(delta);
        BeginTuning(list[next], list);
    }

    /// <summary>The stations next and previous go through, and where in them the radio is now (-1: nowhere).</summary>
    private (IReadOnlyList<Station> List, int At) StepsThrough()
    {
        if (_isTuning && _tuningTo != null && _tuningIn != null) return (_tuningIn, IndexOf(_tuningIn, _tuningTo));
        // (while the weather plays over the band: the station from before it)
        var now = _weather ? _returnShown : Player.CurrentStation;
        var queue = _weather ? _returnQueue : Player.Queue;
        if (now != null && queue is { Count: > 1 } && !ReferenceEquals(queue, _stations) && !ReferenceEquals(queue, _leftQueue)
            && IndexOf(queue, now) is >= 0 and var at
            && (_tunedIndex < 0 || queue.Any(s => !_app.Library.IsInLibrary(s) && IndexOf(_stations, s) < 0)))
            return (queue, at);
        return (_stations, _tunedIndex);
    }

    private static int IndexOf(IReadOnlyList<Station> list, Station station)
    {
        for (int i = 0; i < list.Count; i++)
            if (ReferenceEquals(list[i], station) || list[i].Id == station.Id) return i;
        return -1;
    }

    public void TuneTo(double fraction)
    {
        if (_stations.Count == 0) return;
        int target = IndexAt(fraction);
        _tuningAngle += (target - Math.Max(0, _tunedIndex)) * 8;
        BeginTuning(_stations[target], _stations);
    }

    public void TurnTuningKnob(double degrees)
    {
        _tuningAngle += degrees;
        OnPropertyChanged(nameof(TuningAngle));
    }

    /// <summary>
    /// The WX key: plays the local weather (the first weather station) without changing the band, so the dial keeps its
    /// stations and its needle on the station from before. Pressed again, or BAND pressed, it goes back to what was
    /// playing; if the radio was off, it turns off again. On the weather band itself (picked with BAND), it goes back to
    /// the band before. While a new weather alert blinks, it keeps the weather on (starting it if it was stopped) and
    /// stops the blinking; after a severe alert put the weather on by itself, it goes straight back.
    /// </summary>
    public void ToggleWeather()
    {
        bool newAlert = _app.Alerts.HasUnseen;
        _app.Alerts.MarkSeen();
        if (IsWeatherOn && newAlert && !_interrupted)
        {
            // Another station was being tuned to: it doesn't take the weather's place
            if (CancelTuning())
            {
                SyncIndex();
                RaiseAll();
            }
            if (Player.IsActive) return;
            if (_weather) PlayWeatherStation();
            else if (_stations.Count > 0) Player.Play(_stations[0], _stations);
            return;
        }
        if (_weather) ReturnFromWeather();
        else if (IsWeatherBand) LeaveWeatherBand();
        else StartWeather();
    }

    /// <summary>
    /// A severe weather alert interrupts the broadcast: puts the weather on as WX does, so WX or BAND goes back to what
    /// was playing. With the weather already on, it makes sure a weather station is the one playing.
    /// </summary>
    public void InterruptForWeather()
    {
        if (IsWeatherOn)
        {
            if (CancelTuning())
            {
                SyncIndex();
                RaiseAll();
            }
            if (Player.IsActive && IsWeatherStation(Player.CurrentStation)) return;
            if (_weather) PlayWeatherStation();
            else if (_stations.Count > 0) Player.Play(_stations[0], _stations);
            return;
        }
        StartWeather();
        _interrupted = _weather;
        KeepWeather();
    }

    /// <summary>
    /// Ends the weather WX put on and goes back to what was playing before: that station again, or, if the radio was
    /// off, the radio off and showing the station it showed then. False when the weather wasn't on.
    /// </summary>
    public bool ReturnFromWeather()
    {
        if (!_weather) return false;
        CancelTuning();
        var station = _returnStation;
        var shown = _returnShown;
        var queue = _returnQueue;
        ForgetWeather();
        if (station != null) Player.Play(station, queue);
        else
        {
            if (Player.IsActive) Player.Stop();
            Player.Restore(shown, queue);
        }
        SyncIndex();
        RaiseAll();
        return true;
    }

    /// <summary>Puts the weather on over the band, remembering what to go back to.</summary>
    private void StartWeather()
    {
        // Pressed while it tunes, the station being tuned to is the one to go back to
        var (tuned, among) = _isTuning ? (_tuningTo, _tuningIn) : (null, null);
        CancelTuning();
        _returnStation = tuned ?? (Player.IsActive ? Player.CurrentStation : null);
        _returnShown = tuned ?? Player.CurrentStation;
        _returnQueue = tuned != null ? among : Player.Queue;
        _weather = true;
        _interrupted = false;
        KeepWeather();
        // None known yet: search for them, then play
        if (PlayWeatherStation()) _ = _app.Weather.EnsureFreshAsync();
        else _ = FindWeatherThenPlayAsync();
        SyncIndex();
        RaiseAll();
    }

    /// <summary>Plays the first local weather station, with the others to step through; false when none are known.</summary>
    private bool PlayWeatherStation()
    {
        var stations = _app.Weather.BandStations;
        if (stations.Count == 0) return false;
        Player.Play(stations[0], stations);
        return true;
    }

    /// <summary>The weather is over without going back (something else was played): forgets what to go back to.</summary>
    private void ForgetWeather()
    {
        _weather = false;
        _interrupted = false;
        _returnStation = _returnShown = null;
        _returnQueue = null;
        KeepWeather();
    }

    /// <summary>Keeps in the settings whether the weather is on and what WX goes back to, for after a restart.</summary>
    private void KeepWeather()
    {
        _app.Settings.Current.WeatherReturn =
            _weather ? new WeatherReturn { StationId = _returnStation?.Id, ShownId = _returnShown?.Id, Interrupted = _interrupted }
            : IsWeatherBand ? new WeatherReturn { Band = _returnBand, StationId = _bandReturnStation?.Id }
            : null;
        _app.Settings.Save();
    }

    /// <summary>
    /// The app started again after closing with the weather on: puts it back on, so WX is lit and goes back to what was
    /// playing before it. With <paramref name="play"/> the weather plays; otherwise the radio stays off, showing its
    /// weather station. False when there's no weather to put back on.
    /// </summary>
    public bool ComeBackToWeather(bool play)
    {
        var last = _app.Weather.Find(_app.Settings.Current.LastStationId ?? "");
        var kept = _app.Settings.Current.WeatherReturn;
        // A weather station about to play with no word of WX (1.8.0 and earlier didn't keep it, or it was played from
        // Local weather): WX is lit all the same, and goes back to the band's first station. One in the library is on
        // the dial like any other.
        if (kept == null && play && !IsWeatherBand && last != null && !_app.Library.IsInLibrary(last))
            kept = new WeatherReturn { StationId = "" };
        if (_weather || kept == null) return false;
        // The station from before; if it's gone since, the band's first one
        var before = kept.StationId == null ? null : Player.Lookup(kept.StationId) ?? _stations.FirstOrDefault();
        if (IsWeatherBand)
        {
            _returnBand = kept.Band;
            _bandReturnStation = before;
            if (!play || last == null) return false;
            Player.Play(last, _stations);
            return true;
        }

        var stations = _app.Weather.BandStations;
        var station = last ?? stations.FirstOrDefault();
        if (station == null && !play)
        {
            ForgetWeather();
            return false;
        }
        _returnStation = before;
        _returnShown = before ?? Player.Lookup(kept.ShownId);
        _returnQueue = _returnShown?.Track != null ? _app.Music.Tracks.Select(t => t.Station).ToList() : _stations;
        _weather = true;
        _interrupted = kept.Interrupted;
        KeepWeather();
        if (station == null) _ = FindWeatherThenPlayAsync();
        else if (play) Player.Play(station, stations);
        else Player.Restore(station, stations);
        SyncIndex();
        RaiseAll();
        return true;
    }

    /// <summary>WX on the weather band itself: back to the band before it, and the station that was playing then.</summary>
    private void LeaveWeatherBand()
    {
        string? back = _returnBand;
        var station = _bandReturnStation;
        bool playing = Player.IsActive;
        Band = Bands.FirstOrDefault(b => b.Id == back) ?? Bands[0];
        if (!playing) return;
        if (station != null) Player.Play(station, _stations.Count > 0 ? _stations : null);
        else if (back != null) Player.Stop();
        else if (_stations.Count > 0) Player.Play(_stations[0], _stations);
        else Player.Stop();
    }

    /// <summary>BAND: the next band. Right after WX, it goes back to what was playing instead, on the band it was on.</summary>
    public void NextBand()
    {
        if (ReturnFromWeather()) return;
        int i = Bands.IndexOf(_band);
        Band = Bands[(i + 1) % Bands.Count];
    }

    /// <summary>F, and the radio's menu: saves the station that's playing, or removes it from the saved ones.</summary>
    public void ToggleSaved()
    {
        SettleTuning();
        if (IsSaved) RemoveSaved();
        else SaveStation();
    }

    /// <summary>Saves the station that's playing, if it isn't saved yet.</summary>
    public void SaveStation()
    {
        SettleTuning();
        if (Player.CurrentStation is not { IsLocal: false } s || IsSaved) return;
        _app.SaveStation(s);
        RaiseStation();
        FavoriteNoted?.Invoke(this, new FavoriteNote(true, true, s.Name));
    }

    /// <summary>Removes the station that's playing from the saved ones (it plays on), asking first when something uses it.</summary>
    public void RemoveSaved()
    {
        SettleTuning();
        if (Player.CurrentStation is not { IsLocal: false } s || !_app.RemoveSavedStation(s)) return;
        RaiseStation();
        FavoriteNoted?.Invoke(this, new FavoriteNote(true, false, s.Name));
    }

    public void ChangeVolume(int delta)
    {
        Player.Volume += delta;
        // Turning it up unmutes, also when it's all the way up already
        if (delta > 0) Player.IsMuted = false;
    }

    /// <summary>A note to show briefly over a preset button.</summary>
    public event EventHandler<PresetNote>? PresetNoted;

    private void Note(int number, string title, string text, bool stored = false) =>
        PresetNoted?.Invoke(this, new PresetNote(number, title, text, stored));

    /// <summary>
    /// A preset button: plays the station on it, straight away, even mid-tuning. Next and previous then carry on
    /// through the band if the station is in it, or through the saved stations. An empty one says how to put a station on it.
    /// </summary>
    public void PressPreset(int number)
    {
        if (number > _app.Presets.ShownCount) return; // hidden
        if (_app.Presets.StationAt(number) is not { } station)
        {
            Note(number, $"Preset {number} is empty",
                "Hold it to put the station playing on it, or right-click it to choose one of your saved stations for it.");
            return;
        }
        bool wasTuning = CancelTuning();
        if (!ReferenceEquals(station, Player.CurrentStation) || !Player.IsActive)
        {
            var queue = _stations.Contains(station)
                ? _stations
                : _app.Library.Stations.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            Player.Play(station, queue);
        }
        if (wasTuning)
        {
            // The needle goes back to the station playing
            SyncIndex();
            RaiseAll();
        }
    }

    /// <summary>The 1 to 6 keys press the preset buttons; with Shift, the second row's (7 to 12).</summary>
    public void PressPresetKey(int digit, bool shift) => PressPreset(shift ? digit + StationPresetsService.RowSize : digit);

    // ------------------------------------------------------------------ the LCD

    private readonly PresetTyping _typing = new();
    private readonly DispatcherTimer _typingDone;
    private PresetKey? _pointed;

    private void SyncLcd()
    {
        int count = _app.Presets.OnLcd ? _app.Presets.LcdCount : 0;
        if (LcdKeys.Count == count) return;
        LcdKeys = Presets.Take(count).ToArray();
        _pointed = null;
        _typing.Cancel();
        _typingDone.Stop();
        OnPropertyChanged(nameof(LcdKeys));
        OnPropertyChanged(nameof(LcdLine));
    }

    /// <summary>The preset on the LCD the pointer is on, whose station it names; null for none.</summary>
    public PresetKey? PointedPreset
    {
        get => _pointed;
        set
        {
            if (Set(ref _pointed, value)) OnPropertyChanged(nameof(LcdLine));
        }
    }

    /// <summary>What the LCD says over its numbers: the preset being typed, or the station on the one pointed at; else nothing.</summary>
    public string LcdLine => _typing.Typed > 0 ? $"Preset {_typing.Typed}…" : _pointed?.LcdText ?? "";

    /// <summary>
    /// The number keys with the LCD: 7 plays preset 7, and 2 then 3 preset 23. A digit that more could follow waits a
    /// moment for the next.
    /// </summary>
    public void TypePreset(int digit)
    {
        _typingDone.Stop();
        int number = _typing.Type(digit, LcdKeys.Count);
        if (_typing.Typed > 0) _typingDone.Start();
        OnPropertyChanged(nameof(LcdLine));
        if (number > 0) PressPreset(number);
    }

    /// <summary>Enter, or a moment without another digit: plays the preset typed so far. False when none was being typed.</summary>
    public bool FinishTyping()
    {
        _typingDone.Stop();
        int number = _typing.Finish();
        if (number == 0) return false;
        OnPropertyChanged(nameof(LcdLine));
        PressPreset(number);
        return true;
    }

    /// <summary>The vintage radio's second row of preset buttons, 7 to 12, shows under the first.</summary>
    public bool SecondPresetRow
    {
        get => _app.Presets.SecondRow;
        set => _app.Presets.SecondRow = value;
    }

    /// <summary>A preset button held down: the station playing (or the last one played) goes on it.</summary>
    public void HoldPreset(int number)
    {
        if (Player.CurrentStation is not { } station)
        {
            Note(number, $"Preset {number}", "Nothing's playing to put on it. Play a station, then hold it again.");
            return;
        }
        if (station.IsLocal)
        {
            Note(number, $"Preset {number}", "A song from My music can't go on a preset, only a station.");
            return;
        }
        PutOnPreset(number, station);
    }

    /// <summary>Puts a station on a preset (saving it first, if it isn't saved yet), with a note.</summary>
    public void PutOnPreset(int number, Station station)
    {
        if (station.IsLocal) return;
        int before = _app.Library.Stations.Count;
        var saved = _app.SaveStation(station);
        bool isNew = _app.Library.Stations.Count > before;
        if (_app.Presets.StationAt(number)?.Id == saved.Id)
        {
            Note(number, $"Preset {number}", $"{saved.Name} is on it already.");
            return;
        }
        // A station goes on one button at a time
        if (_app.Presets.ButtonOf(saved.Id, number) is var other and > 0)
        {
            Note(number, $"Preset {number}", $"{saved.Name} is on {_app.Presets.Describe(other)} already. To put it here, " +
                                            _app.Presets.HowToFree(other));
            return;
        }
        if (!_app.Presets.Set(number, saved)) return;
        RaiseStation();
        Note(number, $"Preset {number}", isNew
            ? $"{saved.Name} is on it now, and in your saved stations."
            : $"{saved.Name} is on it now.", stored: true);
    }

    /// <summary>Takes the station off a preset (it stays saved).</summary>
    public void EmptyPreset(int number)
    {
        if (_app.Presets.StationAt(number) is not { } station) return;
        _app.Presets.Set(number, null);
        Note(number, $"Preset {number}", $"{station.Name} is off it now. It's still in your saved stations.");
    }

    // ------------------------------------------------------------------ the random key

    /// <summary>The stations the random key has played since it last went round them all, so it doesn't repeat sooner.</summary>
    private readonly HashSet<string> _randomPlayed = new();
    /// <summary>The same for the three-star stations it has played, which holding the key picks from whatever a click does.</summary>
    private readonly HashSet<string> _randomTopPlayed = new();
    private bool _randomBusy;

    private List<string> RandomCountries => _app.Settings.Current.RandomCountries;

    /// <summary>A station the random key can pick: what it's known by, its country, and how to get it to play.</summary>
    private sealed record RandomCandidate(string Key, string? CountryCode, string? Country, Func<Station> Make);

    /// <summary>What the random key picks from.</summary>
    public RandomSource RandomFrom
    {
        get => _app.Settings.Current.RandomFromWorld ? RandomSource.World : RandomSource.Saved;
        set
        {
            if (RandomFrom == value) return;
            _app.Settings.Current.RandomFromWorld = value == RandomSource.World;
            RandomChoicesChanged();
        }
    }

    /// <summary>Picking from your saved stations, the fewest stars it picks: 1, 2 or 3; 0 for any station.</summary>
    public int RandomStars
    {
        get => Math.Clamp(_app.Settings.Current.RandomStars, 0, StarScale.Most);
        set
        {
            if (RandomStars == value) return;
            _app.Settings.Current.RandomStars = value;
            RandomChoicesChanged();
        }
    }

    /// <summary>Picking from every station in the world, it goes by the world map's filters, while there are any.</summary>
    public bool RandomInMapFilters
    {
        get => _app.Settings.Current.RandomMapLanguages;
        set
        {
            if (RandomInMapFilters == value) return;
            _app.Settings.Current.RandomMapLanguages = value;
            RandomChoicesChanged();
        }
    }

    /// <summary>The world map leaves out some stations, which the random key can leave out too.</summary>
    public bool MapIsFiltered => _app.MapFilters.IsOn;

    /// <summary>The random key goes by the world map's filters now, picking from the world's stations.</summary>
    private bool RandomIsFiltered => RandomInMapFilters && MapIsFiltered;

    /// <summary>The languages the random key keeps to, picking from the world's stations; none for any language.</summary>
    private IReadOnlyCollection<string> RandomLanguages => RandomIsFiltered ? _app.MapFilters.Names : [];

    /// <summary>The world's stations are here to pick from (the world map's list is on this PC).</summary>
    public bool WorldLoaded => _app.StationMap.Directory.Count > 0;

    /// <summary>
    /// Gets the world map's list of stations, from this PC (or, the first time or after a week, from the directory).
    /// Returns whether there are stations to pick from.
    /// </summary>
    public async Task<bool> LoadWorldAsync()
    {
        if (WorldLoaded) return true;
        try { await _app.StationMap.LoadAsync(everyStation: true, refresh: false); }
        catch (Exception ex) { Log.Error("Getting the world's stations for the random key failed", ex); }
        OnPropertyChanged(nameof(RandomToolTip));
        return WorldLoaded;
    }

    /// <summary>
    /// What the random key picks from: your saved stations with this many stars or more, or every station in the world
    /// (the world map's, with yours as you saved them, and yours the map has no place for; only those the map's filters
    /// leave, if it goes by them), before the countries are applied.
    /// </summary>
    private List<RandomCandidate> RandomCandidates(RandomSource from, int stars)
    {
        var mine = _app.Library.Stations.Where(s => !s.IsLocal && (from == RandomSource.World || stars == 0 || s.Rating >= stars)).ToList();
        if (from != RandomSource.World)
            return mine.Select(s => new RandomCandidate("lib:" + s.Id, s.CountryCode, s.Country, () => s)).ToList();
        var world = _app.StationMap.Directory;
        var shows = RandomIsFiltered ? _app.MapFilters.Shows() : null;
        // The map goes by the language the directory gives, and by the saved station's own if that gives none
        bool Fits(string? listed, Station? saved, string? name) => shows == null ||
            shows(StationLanguages.Of(string.IsNullOrWhiteSpace(listed) ? saved?.Language : listed), name);
        var byDirectoryId = new Dictionary<string, Station>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in mine)
            if (!string.IsNullOrWhiteSpace(s.RadioBrowserId)) byDirectoryId.TryAdd(s.RadioBrowserId!.Trim(), s);
        var list = new List<RandomCandidate>(world.Count + mine.Count);
        var used = new HashSet<string>();
        foreach (var m in world)
        {
            if (m.DirectoryId is { } id && byDirectoryId.TryGetValue(id.Trim(), out var saved))
            {
                bool placed = !string.IsNullOrWhiteSpace(saved.CountryCode);
                if (used.Add(saved.Id) && Fits(m.Language, saved, m.Name))
                    list.Add(new RandomCandidate("lib:" + saved.Id, placed ? saved.CountryCode : m.CountryCode, placed ? saved.Country : m.Country, () => saved));
                continue;
            }
            if (Fits(m.Language, null, m.Name)) list.Add(new RandomCandidate("dir:" + (m.DirectoryId?.Trim() ?? m.StreamUrl), m.CountryCode, m.Country, m.ToStation));
        }
        foreach (var s in mine)
            if (!used.Contains(s.Id) && Fits(null, s, s.Name)) list.Add(new RandomCandidate("lib:" + s.Id, s.CountryCode, s.Country, () => s));
        return list;
    }

    /// <summary>The candidates from the countries ticked (all of them, with none ticked).</summary>
    private List<RandomCandidate> RandomPool(RandomSource from, int stars)
    {
        var all = RandomCandidates(from, stars);
        if (RandomCountries.Count == 0) return all;
        var chosen = new HashSet<string>(RandomCountries, StringComparer.OrdinalIgnoreCase);
        return all.Where(c => c.CountryCode is { Length: > 0 } code && chosen.Contains(code.Trim())).ToList();
    }

    /// <summary>
    /// The random key: plays a station picked at random from your saved stations (with enough stars) or from every
    /// station in the world (those the map's filters leave, if it goes by them), from the countries ticked for it (or from all of
    /// them), and not one it played already until
    /// it has been round them all. Next and previous then carry on through the band if the station is in it, or through
    /// your saved stations (the ones with enough stars). The first time it picks from the world, it gets the world map's
    /// stations first, saying so with <paramref name="note"/>. Returns why nothing played, or null.
    /// </summary>
    /// <param name="top">Picks one of your three-star stations this time, whatever the key picks from (the key was held).</param>
    public async Task<string?> PlayRandomAsync(Action<string>? note = null, bool top = false)
    {
        if (_randomBusy) return null;
        _randomBusy = true;
        try
        {
            var from = top ? RandomSource.Saved : RandomFrom;
            int stars = top ? StarScale.Most : from == RandomSource.Saved ? RandomStars : 0;
            if (from == RandomSource.World && !WorldLoaded)
            {
                note?.Invoke("Getting the world's stations first. The first time, that takes a moment.");
                if (!await LoadWorldAsync())
                    return "Couldn't get the world's stations. Check the internet connection, or right-click the key to pick from your saved stations.";
            }
            // Held, it picks from all of them, whatever the countries
            var pool = top ? RandomCandidates(from, stars) : RandomPool(from, stars);
            if (pool.Count == 0)
                return _app.Library.Stations.Count == 0 && from == RandomSource.Saved
                    ? "You haven't saved any stations yet to pick from. Press the radio symbol to save the one that's playing, or right-click this key to pick from every station in the world."
                    : stars > 0 && RandomCandidates(from, stars).Count == 0
                    ? $"None of your saved stations have {(stars == StarScale.Most ? "3 stars" : stars == 1 ? "a star" : $"{stars} stars or more")} yet. Click the stars on the radio to rate the one that's playing."
                    : from == RandomSource.World && RandomIsFiltered
                    ? RandomCandidates(from, stars).Count == 0
                        ? "The world map's filters leave no stations to pick from. Right-click the key to stop applying them."
                        : "None of the stations the world map's filters leave are from the countries ticked for it. Right-click the key to choose others."
                    : from == RandomSource.World
                    ? "None of the world's stations are from the countries ticked for it. Right-click the key to choose others."
                    : stars > 0
                    ? "None of your saved stations with those stars are from the countries ticked for it. Right-click the key to choose others."
                    : "None of your saved stations are from the countries ticked for it. Right-click the key to choose others, or to pick from every station in the world.";
            // The one playing isn't picked again, if there's another
            string? playing = Player.CurrentStation is not { } now ? null
                : _app.Library.IsInLibrary(now) ? "lib:" + now.Id
                : !string.IsNullOrWhiteSpace(now.RadioBrowserId) ? "dir:" + now.RadioBrowserId!.Trim()
                : null;
            bool IsPlaying(RandomCandidate c) => c.Key == playing;
            if (stars > 0 && pool.Count == 1 && Player.IsActive && IsPlaying(pool[0]))
                return $"{Player.CurrentStation!.Name} is the only station it can pick, and it's playing now.";
            var played = top ? _randomTopPlayed : _randomPlayed;
            var fresh = pool.Where(c => !IsPlaying(c) && !played.Contains(c.Key)).ToList();
            if (fresh.Count == 0)
            {
                // Round them all: start again (but not with the one playing, if there's another)
                played.Clear();
                fresh = pool.Where(c => !IsPlaying(c)).ToList();
                if (fresh.Count == 0) fresh = pool;
            }
            var pick = fresh[Random.Shared.Next(fresh.Count)];
            played.Add(pick.Key);
            var station = pick.Make();

            bool wasTuning = CancelTuning();
            var queue = _stations.Contains(station)
                ? _stations
                : _app.Library.Stations.Where(s => stars == 0 || s.Rating >= stars).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            Player.Play(station, queue);
            if (wasTuning)
            {
                SyncIndex();
                RaiseAll();
            }
            return null;
        }
        finally { _randomBusy = false; }
    }

    /// <summary>
    /// The countries of the stations it picks from (saved ones, or the world's), for the random key's window, with how many
    /// stations each has, ticked if it picks from them. One ticked that has no stations any more is there too, so it
    /// can be unticked.
    /// </summary>
    public List<RandomCountry> RandomCountryChoices()
    {
        var chosen = new HashSet<string>(RandomCountries, StringComparer.OrdinalIgnoreCase);
        var counts = RandomCandidates(RandomFrom, RandomStars)
            .Where(c => !string.IsNullOrWhiteSpace(c.CountryCode))
            .GroupBy(c => c.CountryCode!.Trim().ToUpperInvariant())
            .ToDictionary(g => g.Key, g => (Count: g.Count(), Name: g.First().Country));
        foreach (var code in chosen)
            counts.TryAdd(code.ToUpperInvariant(), (0, null));
        return counts
            .Select(c => new RandomCountry(c.Key, CountryName(c.Key, c.Value.Name), c.Value.Count, chosen.Contains(c.Key)))
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>"United Kingdom" for GB, rather than the directory's long names; the station's own name for a code Windows doesn't know.</summary>
    private static string CountryName(string code, string? fallback)
    {
        string name = Regions.CountryName(code);
        return name != code || string.IsNullOrWhiteSpace(fallback) ? name : fallback!.Trim();
    }

    /// <summary>The random key picks from every country again.</summary>
    public void RandomFromEveryCountry()
    {
        if (RandomCountries.Count == 0) return;
        RandomCountries.Clear();
        RandomChoicesChanged();
    }

    /// <summary>Ticks or unticks a country for the random key (with none ticked, it picks from every country).</summary>
    public void SetRandomCountry(string code, bool chosen)
    {
        RandomCountries.RemoveAll(c => c.Equals(code, StringComparison.OrdinalIgnoreCase));
        if (chosen) RandomCountries.Add(code.ToUpperInvariant());
        RandomChoicesChanged();
    }

    /// <summary>How many stations the random key picks from now, and how many there are before the countries.</summary>
    public (int From, int All) RandomReach
    {
        get
        {
            var all = RandomCandidates(RandomFrom, RandomStars);
            if (RandomCountries.Count == 0) return (all.Count, all.Count);
            var chosen = new HashSet<string>(RandomCountries, StringComparer.OrdinalIgnoreCase);
            return (all.Count(c => c.CountryCode is { Length: > 0 } code && chosen.Contains(code.Trim())), all.Count);
        }
    }

    /// <summary>How many saved stations have at least so many stars (0: any).</summary>
    public int SavedWithStars(int stars) => _app.Library.Stations.Count(s => !s.IsLocal && (stars == 0 || s.Rating >= stars));

    /// <summary>How many saved stations there are, and how many stations the world has (0 until its list is here).</summary>
    public (int Saved, int World) RandomSourceSizes
    {
        get
        {
            int mine = SavedWithStars(0);
            if (!WorldLoaded) return (mine, 0);
            var ids = new HashSet<string>(_app.StationMap.Directory.Where(m => m.DirectoryId != null).Select(m => m.DirectoryId!.Trim()), StringComparer.OrdinalIgnoreCase);
            int notOnMap = _app.Library.Stations.Count(s => !s.IsLocal && (string.IsNullOrWhiteSpace(s.RadioBrowserId) || !ids.Contains(s.RadioBrowserId!.Trim())));
            return (mine, _app.StationMap.Directory.Count + notOnMap);
        }
    }

    private void RandomChoicesChanged()
    {
        _randomPlayed.Clear();
        _app.Settings.Save();
        OnPropertyChanged(nameof(RandomToolTip));
    }

    /// <summary>
    /// The random key's tooltip: what a click picks from, such as "Random: Worldwide stations in Spanish", "Random: Canada
    /// and France" or "Random: Saved stations (2 stars and up)". (Its window tells of holding the key, and of R.)
    /// </summary>
    public string RandomToolTip =>
        $"Random: {RandomWords.From(RandomFrom == RandomSource.World, RandomStars, RandomCountries.Select(c => CountryName(c.ToUpperInvariant(), null)), RandomLanguages, RandomIsFiltered && _app.MapFilters.IsMatching, RandomIsFiltered && _app.MapFilters.IsListedOnly)}\nRight click for menu.";

    /// <summary>The volume bars' tooltip: a double-click mutes the radio, and while it's muted, a click unmutes it.</summary>
    public string VolumeToolTip => Player.IsMuted ? "Click to unmute" : "Volume\nDouble click to mute";

    private void UpdatePresets()
    {
        foreach (var key in Presets)
        {
            var station = _app.Presets.StationAt(key.Number);
            key.Update(station, station != null && Player.IsActive && Player.CurrentStation?.Id == station.Id);
        }
        if (_pointed != null) OnPropertyChanged(nameof(LcdLine));
    }

    private bool _findingFirst;

    /// <summary>
    /// The power key on a new install, with nothing in the library yet: the radio just comes on. It plays the most
    /// popular station from this PC's country (as set in Windows) among the world map's stations, or the world's most
    /// popular when there's none from it; Next and Back step through the next most popular. Only if the directory can't
    /// be reached does the library open instead, to find stations there.
    /// </summary>
    private async Task PlayFirstStationAsync()
    {
        if (_findingFirst) return;
        _findingFirst = true;
        try
        {
            var map = _app.StationMap;
            if (map.Directory.Count == 0) await map.LoadAsync(everyStation: true, refresh: false);
            // Something else started while the stations came
            if (Player.IsActive || Player.CurrentStation != null) return;
            var all = map.Directory;
            if (all.Count == 0)
            {
                _app.ShowMainWindow();
                return;
            }
            string country = System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName;
            var near = all.Where(s => string.Equals(s.CountryCode, country, StringComparison.OrdinalIgnoreCase)).ToList();
            var popular = (near.Count > 0 ? near : all).OrderByDescending(s => s.Votes).Take(25).Select(s => s.ToStation()).ToList();
            Player.Play(popular[0], popular);
        }
        catch (Exception ex)
        {
            Log.Error("Finding a first station to play failed", ex);
            if (!Player.IsActive) _app.ShowMainWindow();
        }
        finally
        {
            _findingFirst = false;
        }
    }

    private async Task FindLocalThenPlayAsync()
    {
        if (_app.Local.HasArea) await _app.Local.RefreshAsync();
        if (_band.Id == LocalBand && _stations.Count > 0 && !Player.IsActive) Player.Play(_stations[0], _stations);
        else if (_stations.Count == 0) _app.ShowLocalStationsPage();
    }

    private async Task FindWeatherThenPlayAsync(bool evenIfPlaying = false)
    {
        await _app.Weather.RefreshAsync();
        if (_weather)
        {
            if (IsWeatherStation(Player.CurrentStation) || PlayWeatherStation()) return;
            // None for this area: the radio stays as it was, and Local weather opens to set the area
            ForgetWeather();
            SyncIndex();
            RaiseAll();
            _app.ShowWeatherPage();
            return;
        }
        if (_band.Id != "wx") return;
        if (_stations.Count > 0 && (evenIfPlaying || !Player.IsActive)) Player.Play(_stations[0], _stations);
        else if (_stations.Count == 0) _app.ShowWeatherPage();
    }

    // ------------------------------------------------------------------ internals

    private int IndexAt(double fraction) =>
        _stations.Count <= 1 ? 0 : (int)Math.Round(Math.Clamp(fraction, 0, 1) * (_stations.Count - 1));

    private void BeginTuning(Station station, IReadOnlyList<Station> list)
    {
        _tuningTo = station;
        _tuningIn = list;
        _tunedIndex = IndexOf(_stations, station);
        _isTuning = true;
        if (_app.Settings.Current.TuningStatic) TuningNoise.Play(Player.IsMuted ? 0 : Player.Volume);
        _tuneDelay.Stop();
        _tuneDelay.Start();
        RaiseAll();
    }

    private void CommitTuning()
    {
        var (station, list) = (_tuningTo, _tuningIn);
        CancelTuning();
        if (station != null && (!ReferenceEquals(station, Player.CurrentStation) || !Player.IsActive))
            Player.Play(station, list);
        RaiseAll();
    }

    /// <summary>
    /// The station being tuned to won't come on after all: another control was pressed first. False when the radio
    /// wasn't tuning. The needle and the screen are the caller's to put right.
    /// </summary>
    private bool CancelTuning()
    {
        if (!_isTuning) return false;
        _tuneDelay.Stop();
        _isTuning = false;
        _tuningTo = null;
        _tuningIn = null;
        return true;
    }

    /// <summary>The station being tuned to comes on now: what was pressed is meant for it, as it's the one on the screen.</summary>
    private void SettleTuning()
    {
        if (!_isTuning) return;
        _tuneDelay.Stop();
        CommitTuning();
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerService.CurrentStation):
                // Something else was played while the weather was on (tuned, or picked in the library): it's over
                if (_weather && Player.CurrentStation is { } now && !IsWeatherStation(now)) ForgetWeather();
                if (!_isTuning) SyncIndex();
                if (Player.CurrentStation != null)
                {
                    Player.CurrentStation.PropertyChanged -= OnStationChanged;
                    Player.CurrentStation.PropertyChanged += OnStationChanged;
                }
                RaiseAll();
                break;
            case nameof(PlayerService.State):
            case nameof(PlayerService.NowPlaying):
            case nameof(PlayerService.StatusText):
                RaiseAll();
                break;
            case nameof(PlayerService.Volume):
            case nameof(PlayerService.IsMuted):
                OnPropertyChanged(nameof(VolumeAngle));
                OnPropertyChanged(nameof(VolumeToolTip));
                break;
        }
    }

    private void OnStationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, Player.CurrentStation))
        {
            if (sender is Station old) old.PropertyChanged -= OnStationChanged;
            return;
        }
        if (e.PropertyName is nameof(Station.Rating) or nameof(Station.InLibrary)) RaiseStation();
    }

    private void SyncIndex()
    {
        // While the weather plays over the band, the needle stays on the station from before
        var current = _weather ? _returnShown : Player.CurrentStation;
        _tunedIndex = -1;
        if (current == null) return;
        for (int i = 0; i < _stations.Count; i++)
        {
            if (ReferenceEquals(_stations[i], current) || _stations[i].Id == current.Id)
            {
                _tunedIndex = i;
                return;
            }
        }
    }

    private void ScheduleRebuild()
    {
        _rebuildDelay.Stop();
        _rebuildDelay.Start();
    }

    private void RebuildBands()
    {
        var keep = _band?.Id;
        Bands.Clear();
        Bands.Add(new BandOption("all", "Saved stations", "SAVED"));
        Bands.Add(new BandOption(TopBand, "Top rated", "TOP"));
        Bands.Add(new BandOption(LocalBand, "Local stations", "LOCAL"));
        Bands.Add(new BandOption("wx", "Local weather", "WX"));
        if (_app.Music.Tracks.Count > 0) Bands.Add(new BandOption(MusicBand, "My music", "MUSIC"));
        foreach (var list in _app.Library.Lists)
            Bands.Add(new BandOption(list.Id, list.Name, list.Name.ToUpperInvariant()));
        if (keep != null)
        {
            _band = Bands.FirstOrDefault(b => b.Id == keep) ?? Bands[0];
            OnPropertyChanged(nameof(Band));
        }
    }

    private void RebuildStations()
    {
        var lib = _app.Library;
        IEnumerable<Station> source = _band.Id switch
        {
            "all" => lib.Stations.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase),
            TopBand => lib.Stations.Where(s => s.Rating >= StarScale.Most).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase),
            "wx" => _app.Weather.BandStations,
            LocalBand => _app.Local.BandStations,
            MusicBand => _app.Music.Tracks.Select(t => t.Station),
            _ => lib.Lists.FirstOrDefault(l => l.Id == _band.Id) is { } list ? lib.GetListStations(list) : Enumerable.Empty<Station>(),
        };
        var before = _stations;
        _stations = source.ToList();
        if (ReferenceEquals(Player.Queue, before)) _leftQueue = before;
        if (ReferenceEquals(_tuningIn, before)) _tuningIn = _stations;
        if (!_isTuning) SyncIndex();
        else if (_tuningTo != null) _tunedIndex = IndexOf(_stations, _tuningTo);
        OnPropertyChanged(nameof(Stations));
        OnPropertyChanged(nameof(StationCount));
        RaiseAll();
    }

    private void RaiseAll()
    {
        OnPropertyChanged(nameof(TunedIndex));
        OnPropertyChanged(nameof(NeedlePosition));
        OnPropertyChanged(nameof(IsTuning));
        OnPropertyChanged(nameof(IsOn));
        OnPropertyChanged(nameof(TuningAngle));
        OnPropertyChanged(nameof(DisplayStation));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(DisplayLine));
        OnPropertyChanged(nameof(BandLabel));
        OnPropertyChanged(nameof(PositionText));
        RaiseStation();
        OnPropertyChanged(nameof(IsWeatherOn));
        OnPropertyChanged(nameof(IsWeatherBand));
        RaiseModern();
        UpdatePresets();
    }
}
