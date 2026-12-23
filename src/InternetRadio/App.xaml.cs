using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using InternetRadio.Models;
using InternetRadio.Services;
using InternetRadio.Services.Visualizer;
using InternetRadio.ViewModels;
using InternetRadio.Views;
using LibVLCSharp.Shared;

namespace InternetRadio;

public partial class App : Application
{
    /// <summary>The app's name, as shown in titles, messages and the notification area.</summary>
    public const string AppName = "Ready Radio";

    private Mutex? _singleInstance;
    private EventWaitHandle? _activateSignal;
    private MainWindow? _mainWindow;
    private Window? _widget;
    private WidgetViewModel? _radio;
    private VisualizerWindow? _visualizerWindow;
    private bool _exiting;
    private bool _started;
    private string? _lastNotifiedTrack;
    /// <summary>Windows is signing out or shutting down: an update waits (it would be cut off).</summary>
    private bool _sessionEnding;
    /// <summary>The app is closing to start again (after an import): an update waits.</summary>
    private bool _restarting;
    /// <summary>The app closed to install an update as it started: its installer is already running.</summary>
    private bool _updating;

    public static App Instance => (App)Current;
    public static HttpClient Http { get; } = CreateHttpClient();

    public SettingsService Settings { get; private set; } = null!;
    public LibraryService Library { get; private set; } = null!;
    public StationPresetsService Presets { get; private set; } = null!;
    public MusicLibraryService Music { get; private set; } = null!;
    public RadioBrowserClient Directory { get; private set; } = null!;
    public PlayerService Player { get; private set; } = null!;
    public StreamRecorder Recorder { get; private set; } = null!;
    public SleepTimerService SleepTimer { get; private set; } = null!;
    public AlarmService Alarm { get; private set; } = null!;
    public HealthCheckService Health { get; private set; } = null!;
    public WeatherService Weather { get; private set; } = null!;
    /// <summary>The local forecast, for the modern radio's screen while the weather plays.</summary>
    public WeatherReportService WeatherReport { get; private set; } = null!;
    public WeatherAlertService Alerts { get; private set; } = null!;
    public LocalStationsService Local { get; private set; } = null!;
    public StationRatingsService StationRatings { get; private set; } = null!;
    public AlbumArtService AlbumArt { get; private set; } = null!;
    public LyricsService Lyrics { get; private set; } = null!;
    public VolumeLeveler Leveler { get; private set; } = null!;
    public LikedSongsService Liked { get; private set; } = null!;
    public RecordingScheduler Scheduler { get; private set; } = null!;
    public StationMapService StationMap { get; private set; } = null!;
    public MapMarksService MapMarks { get; private set; } = null!;
    public MapLanguagesService MapLanguages { get; private set; } = null!;
    public StationSongProbe SongProbe { get; private set; } = null!;
    public VisualizerService Visualizer { get; private set; } = null!;
    public TrayService? Tray { get; private set; }
    public ExportService Exports { get; private set; } = null!;
    public UpdateService Updates { get; private set; } = null!;
    public MediaControlsService? MediaControls { get; private set; }
    public MainViewModel? MainViewModel { get; private set; }

    public bool IsWidgetVisible => _widget is { IsVisible: true };
    public bool IsMainWindowVisible => _mainWindow is { IsVisible: true };

    protected override void OnStartup(StartupEventArgs e)
    {
        // Checks of the update logic (nothing else is started): --update-selftest result.txt
        if (e.Args.Length == 2 && e.Args[0] == "--update-selftest")
        {
            Shutdown(UpdateSelfTest.Run(e.Args[1]));
            return;
        }

        // Opened while an update installs: wait for it, so the app doesn't run from files being replaced
        UpdateService.WaitForInstaller();

        // ---- single instance: a second launch just brings the first one forward (a test copy has its own)
        string user = Environment.UserName + (AppPaths.IsTestCopy ? ".Test" : "");
        _singleInstance = new Mutex(true, $"InternetRadio.SingleInstance.{user}", out bool isFirst);
        if (!isFirst && e.Args.Contains("--restart", StringComparer.OrdinalIgnoreCase))
        {
            // Started by the app itself to restart (after an import): wait for the one closing to finish
            try { isFirst = _singleInstance.WaitOne(TimeSpan.FromSeconds(20)); }
            catch (AbandonedMutexException) { isFirst = true; }
        }
        _activateSignal = new EventWaitHandle(false, EventResetMode.AutoReset, $"InternetRadio.Activate.{user}");
        if (!isFirst)
        {
            _activateSignal.Set();
            Shutdown();
            return;
        }
        var listener = new Thread(() =>
        {
            while (_activateSignal.WaitOne())
            {
                if (_exiting) break;
                Dispatcher.InvokeAsync(ShowHome);
            }
        }) { IsBackground = true, Name = "ActivationListener" };
        listener.Start();

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Log.Error("Unhandled exception", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Unobserved task exception", args.Exception);
            args.SetObserved();
        };

        base.OnStartup(e);
        SessionEnding += (_, _) => _sessionEnding = true;

        // An export imported last time takes the place of the data before any of it loads
        bool imported = ExportService.ApplyPendingImport();
        Settings = new SettingsService();
        Settings.Load();
        // The log masks the area set for the weather and local stations, as it is at the moment
        LogPrivacy.AreaWords = () => new[] { Settings.Current.Weather?.Town, Settings.Current.Weather?.PostalCode, Settings.Current.Weather?.State };

        // What became of an update started last time (the installer starts the app again either way: --updated)
        bool restartedByUpdate = e.Args.Contains("--updated", StringComparer.OrdinalIgnoreCase);
        CheckLastUpdate(restartedByUpdate);
        // An update that went in by itself: the windows come back without taking the focus
        bool silentUpdate = restartedByUpdate && e.Args.Contains("--silent", StringComparer.OrdinalIgnoreCase);
        _comeBackQuietly = silentUpdate;
        _comeBackMinimized = silentUpdate && e.Args.Contains("--minimized", StringComparer.OrdinalIgnoreCase);

        // Windows starting the app, with an update downloaded: it installs first, and the app starts again once it's
        // in. One that didn't go in isn't tried again for a day, so it can't keep the app from starting.
        bool autostart = e.Args.Contains("--autostart", StringComparer.OrdinalIgnoreCase);
        if (autostart && !restartedByUpdate && InstallAsWindowsStarts())
        {
            _updating = true;
            Shutdown();
            return;
        }
        // Windows draws the app on the graphics card unless the user chose the processor: decided for the whole app,
        // before any of its windows opens, so a change waits for a restart
        DrawsOnProcessor = Settings.Current.DrawOnProcessor;
        if (DrawsOnProcessor) System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        Infrastructure.Clock.Use24Hour = Settings.Current.Use24HourClock;
        // "Start with Windows" is kept by Windows, not in the app's files: an import sets it the way the export had it
        if (imported) StartupRegistration.Set(Settings.Current.StartWithWindows);
        bool updatedToModes = SettleWidgetMode();
        ApplyTheme(Settings.Current.Theme);
        Controls.PanelFinish.Use(Settings.Current.PanelFinish);

        Library = new LibraryService();
        Library.Load();
        // A deleted list's column sort goes with it
        foreach (string key in Settings.Current.ColumnSorts.Keys.Where(k => k.StartsWith(ViewModels.LibraryPageViewModel.ListSortKey(""), StringComparison.Ordinal)).ToList())
            if (!Library.Lists.Any(l => ViewModels.LibraryPageViewModel.ListSortKey(l.Id) == key)) Settings.Current.ColumnSorts.Remove(key);
        Presets = new StationPresetsService(Settings, Library);
        Music = new MusicLibraryService();
        Music.Load();

        try
        {
            Core.Initialize();
        }
        catch (Exception ex)
        {
            Log.Error("LibVLC failed to load", ex);
            MessageBox.Show($"The audio engine (LibVLC) could not be loaded, so {AppName} can't start.\n\n" + ex.Message,
                AppName, MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        FaviconCache.Http = Http;
        Directory = new RadioBrowserClient(Http);
        Player = new PlayerService(Settings, Library, Directory, Http);
        Recorder = new StreamRecorder(Http, Settings);
        SleepTimer = new SleepTimerService(Player, Settings);
        Alarm = new AlarmService(Player, Library, Settings);
        Health = new HealthCheckService(Http);
        Weather = new WeatherService(Directory, Library, Settings, Http);
        Weather.Load();
        Alerts = new WeatherAlertService(Weather, Settings, Http);
        WeatherReport = new WeatherReportService(Weather, Http);
        Local = new LocalStationsService(Directory, Library, Weather, Settings);
        Local.Load();
        Player.FindStation = id => Weather.Find(id) ?? Local.Find(id) ?? Music.FindStation(id);
        // Recently played keeps stations that aren't in the library, but not the weather band's
        Library.KeepsPlayOf = s => Weather.Find(s.Id) == null;
        AlbumArt = new AlbumArtService(Player, Settings, Http) { LocalArt = Music.GetCoverAsync };
        Lyrics = new LyricsService(Player, AlbumArt, Settings, Http);
        Leveler = new VolumeLeveler(Player, Settings);
        Liked = new LikedSongsService(Player, AlbumArt);
        Liked.Load();
        StationRatings = new StationRatingsService();
        StationRatings.Load();
        Library.StarFavorites(StationRatings);
        StationRatings.SaveStation = SaveStation;
        StationRatings.Changed += (_, _) => ShowStationRatings();
        Scheduler = new RecordingScheduler(Http, Settings, Player);
        StationMap = new StationMapService(Library, Directory);
        if (_fillMapOnFirstRun) _ = FillMapAsync();
        MapMarks = new MapMarksService(Settings);
        MapMarks.Load();
        MapLanguages = new MapLanguagesService(Settings);
        StationMap.Prepare = MapLanguages.Prepare;
        SongProbe = new StationSongProbe(Http, Player);
        Visualizer = new VisualizerService(Settings);
        Visualizer.OutputGain = () => Player.OutputGain;
        Updates = new UpdateService(Http, Settings);
        Controls.DrawClock.Rate = Controls.DrawClock.Valid(Settings.Current.WidgetFps);
        Controls.StarRating.AllowPartial = Settings.Current.PartialStars;

        Tray = new TrayService(this);
        Exports = new ExportService(this);
        // (A test copy leaves the media keys to the real one)
        MediaControls = AppPaths.IsTestCopy ? null : MediaControlsService.TryCreate(Player);

        Player.TrackChanged += OnTrackChanged;
        Player.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(PlayerService.State) or nameof(PlayerService.CurrentStation) or nameof(PlayerService.NowPlaying))
                Tray?.UpdateTooltip(Player.CurrentStation?.Name, Player.NowPlaying, Player.IsActive);
            if (args.PropertyName == nameof(PlayerService.CurrentStation) && Recorder.IsRecording &&
                !ReferenceEquals(Recorder.Station, Player.CurrentStation))
                FollowRecording();
            // The radio switched off: the recording ends with it
            if (args.PropertyName == nameof(PlayerService.State) && Player.State == PlaybackState.Stopped && Recorder.IsRecording)
                Recorder.Stop();
        };
        SleepTimer.Elapsed += (_, _) => Tray?.Notify("Sleep timer", "Good night — the radio has been switched off.");
        Alarm.Fired += (_, station) => Tray?.Notify("Good morning!", $"Your alarm is playing {station.Name}.");
        Recorder.Finished += (_, result) =>
        {
            if (result.Error != null) Tray?.Notify("Recording stopped", result.Error);
            else if (result.File != null) Tray?.Notify("Recording saved", Path.GetFileName(result.File) + (Recorder.Gaps switch
            {
                0 => "",
                1 => "\nThe station dropped once, so a little is missing.",
                var times => $"\nThe station dropped {times} times, so a little is missing.",
            }));
        };
        Alerts.Arrived += (_, arrived) =>
        {
            // A severe warning interrupts the broadcast, when that's on: the radio plays the local weather
            bool interrupted = Player.IsActive && arrived.Any(Alerts.Interrupting) && InterruptForWeather();
            if (interrupted) Log.Info("A severe weather alert switched the radio to the local weather");
            if (!Alerts.Notifies) return;
            var first = arrived[0];
            string title = arrived.Count == 1 ? first.Event : $"{arrived.Count} weather alerts";
            string text = arrived.Count == 1
                ? first.Headline ?? first.Summary
                : string.Join(Environment.NewLine, arrived.Take(3).Select(a => a.Summary));
            if (interrupted)
                text += Environment.NewLine + (_widget != null ? "Switched to the local weather: press WX to go back." : "Switched to the local weather.");
            Tray?.NotifyAlert(title, text, ShowWeatherPage);
        };
        Scheduler.Started += (_, r) => Tray?.Notify("Recording started", $"{r.StationName}, as scheduled.");
        Scheduler.Finished += (_, result) =>
        {
            if (result.Error != null) Tray?.Notify($"Couldn't record {result.Schedule.StationName}", result.Error);
            else Tray?.Notify("Scheduled recording saved", result.Files.Count == 1
                ? Path.GetFileName(result.Files[0])
                : $"{result.Schedule.StationName}, in {result.Files.Count} parts (the stream dropped in between).");
        };

        MainViewModel = new MainViewModel(this);
        StartupRegistration.Repair();

        bool startHidden = (autostart && Settings.Current.StartMinimized) || e.Args.Contains("--tray", StringComparer.OrdinalIgnoreCase);
        bool widgetArg = e.Args.Contains("--widget", StringComparer.OrdinalIgnoreCase);
        if (IsWidgetMode)
        {
            // Widget mode: the library opens, with the radio on the desktop if it was showing
            if (!startHidden) ShowMainWindow();
            if (Settings.Current.WidgetVisible || widgetArg) ShowWidget();
        }
        else if (!startHidden || widgetArg)
        {
            // App mode: the radio is the app
            ShowWidget();
        }
        // The version that ran last, so an update can say it's in
        string version = UpdateService.Current.ToString(3);
        bool updated = Version.TryParse(Settings.Current.LastVersion, out var last) && last < UpdateService.Current;
        if (Settings.Current.LastVersion != version)
        {
            Settings.Current.LastVersion = version;
            Settings.Save();
        }
        if (silentUpdate)
        {
            if (_lastUpdate == Services.UpdateRecord.Outcome.Installed) Log.Info($"Updated to version {version} by itself");
        }
        else if (startHidden && !IsWidgetVisible)
            Tray.Notify(AppName, $"Running in the notification area. Click the {AppName} icon to open it.");
        else if (updatedToModes)
            Tray.Notify($"New in {AppName}", "The radio can now be the app's main window, with a title bar. "
                + "Turn off Widget mode at the bottom of the library, or in Settings.");
        else if (updated)
            Tray.Notify($"{AppName} was updated", $"It's now version {version}.");

        // A restart for a change in Settings comes back to Settings, still playing what was playing (after Download and
        // install, on the Updates card)
        if (e.Args.Contains("--settings", StringComparer.OrdinalIgnoreCase)) ShowSettingsPage(restartedByUpdate ? "UpdatesCard" : null);
        bool resume = Settings.Current.ResumeOnStartup || e.Args.Contains("--resume", StringComparer.OrdinalIgnoreCase);
        if (Settings.IsFirstRun && !AppPaths.IsTestCopy) // (a test copy stays quiet)
            PlayWelcomeStation();
        else if ((resume || Settings.Current.WeatherReturn != null) && Radio.ComeBackToWeather(resume))
            Log.Info($"The local weather was on when the app closed: it's back on, {(resume ? "playing" : "with the radio off")}");
        else if (resume && Music.FindStation(Settings.Current.LastStationId ?? "") is { } song)
            Player.Play(song, Music.Tracks.Select(t => t.Station).ToList());
        else if (resume && Player.Lookup(Settings.Current.LastStationId) is { } lastStation)
            Player.Play(lastStation, patient: true);

        // Look for songs added to (or changed in) the music folders since last time, once the app has settled
        if (Music.Folders.Count > 0 || Music.Files.Count > 0)
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => _ = Music.ScanAsync());

        // Weather alerts, when they're turned on
        Alerts.Start();

        // The local stations fill themselves in: look again when the list is a few days old
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => _ = Local.EnsureFreshAsync());

        TellOfUnreadFiles();

        _started = true;
        Log.Info($"Started: Ready Radio {UpdateService.CurrentText} on {LogReport.WindowsText}");

        // Updates: checked about once a day; one that may go in by itself goes in at a quiet moment or on Exit
        StartUpdates();
        _comeBackQuietly = _comeBackMinimized = false;
    }

    /// <summary>
    /// Says which of the app's files couldn't be read as it started, and that they were kept. Those it only fills in by
    /// itself (the weather and local stations it found) aren't worth a word.
    /// </summary>
    private void TellOfUnreadFiles()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [AppPaths.LibraryFile] = "your stations", [AppPaths.SettingsFile] = "your settings", [AppPaths.LikedFile] = "your liked songs",
            [AppPaths.StationRatingsFile] = "your station ratings",
            [MusicLibraryService.DataFile] = "your My music list",
        };
        var lost = JsonStore.Problems.Where(p => names.ContainsKey(p.Path)).ToList();
        if (lost.Count == 0) return;
        string List(IEnumerable<string> what) => string.Join(", ", what);
        var restored = lost.Where(p => p.FromBackup).Select(p => names[p.Path]).ToList();
        var gone = lost.Where(p => !p.FromBackup).Select(p => names[p.Path]).ToList();
        var text = new List<string>();
        if (restored.Count > 0) text.Add($"The file with {List(restored)} was damaged, so the backup from the last time it was fine is in use. Changes made since then may be missing.");
        if (gone.Count > 0) text.Add($"The file with {List(gone)} couldn't be read and there was no backup, so that starts out empty.");
        text.Add("The files that couldn't be read were kept, next to the app's other files, with \"unreadable\" in their names.");
        string message = "Some of your files couldn't be read\n\n" + string.Join("\n\n", text);
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            if (!_exiting) Dialogs.Message(Dialogs.Owner, AppName, message, Dialogs.WarningIcon, ["OK"]);
        });
    }

    /// <summary>
    /// What a new install plays as it starts: WFDU 89.1, Fairleigh Dickinson University's station in Teaneck, New
    /// Jersey. It goes in the library, so it's on the dial.
    /// </summary>
    private void PlayWelcomeStation()
    {
        try
        {
            var wfdu = Library.AddOrGet(new Models.Station
            {
                RadioBrowserId = "962d485a-0601-11e8-ae97-52543be04c81",
                Name = "WFDU 89.1 Fairleigh Dickinson University - Teaneck, NJ",
                StreamUrl = "http://peridot.streamguys.com:5350/iheart",
                Homepage = "http://www.wfdu.fm/",
                Country = "The United States Of America",
                CountryCode = "US",
                State = "New Jersey",
                // Teaneck, for the world map (the directory has no location for it)
                Latitude = 40.8932,
                Longitude = -74.0117,
                Language = "english",
                Tags = "americana,eclectic,public radio,teaneck,university radio",
                Codec = "AAC+",
                Bitrate = 36,
            });
            Player.Play(wfdu);
            Log.Info("A new install: playing WFDU");
        }
        catch (Exception ex)
        {
            Log.Error("Playing the first station on a new install failed", ex);
        }
    }

    // ------------------------------------------------------------------ windows

    /// <summary>
    /// Widget mode: the radio sits on the desktop with no title bar, off the taskbar, and the app's shortcut opens the
    /// library. Off (app mode), the radio is the app's main window, with a title bar.
    /// </summary>
    public bool IsWidgetMode => Settings.Current.WidgetMode == true;

    /// <summary>Widget mode was turned on or off.</summary>
    public event EventHandler? WidgetModeChanged;

    /// <summary>Set on a new install: the radio is sized to the screen and opens in the middle of it.</summary>
    private bool _fitRadioOnFirstShow;

    /// <summary>Set on a new install: every station in the directory goes on the world maps right away.</summary>
    private bool _fillMapOnFirstRun;

    /// <summary>
    /// A new install fetches every station with a location from the directory as it starts, for the world maps (the
    /// radio's and the library's) and for the power key's first station, so they're there without waiting.
    /// </summary>
    private async Task FillMapAsync()
    {
        try
        {
            await StationMap.LoadAsync(everyStation: true, refresh: false);
        }
        catch (Exception ex)
        {
            Log.Error("Filling the world map on a new install failed", ex);
        }
    }

    /// <summary>The radio asks this once it's on screen; true only the first time on a new install.</summary>
    public bool TakeFirstShowFit()
    {
        bool fit = _fitRadioOnFirstShow;
        _fitRadioOnFirstShow = false;
        return fit;
    }

    /// <summary>
    /// Settles widget mode the first time this version runs. A new install starts in app mode, with the modern radio
    /// and all its units showing (world map, VU meters, spectrum analyzer and equalizer), sized to the screen once it's
    /// on it, and both world maps showing every station in the directory, fetched as the app starts; clicked dots
    /// aren't marked, and the radio's screen shows the album art (not the visualizer). An update keeps the widget it
    /// had. True when it's an update, so the app can say what's new.
    /// </summary>
    private bool SettleWidgetMode()
    {
        var s = Settings.Current;
        if (s.WidgetMode != null) return false;
        bool update = !Settings.IsFirstRun;
        s.WidgetMode = update;
        if (!update)
        {
            s.WidgetStyle = "Modern";
            // Medium to start with: once the radio is on screen, it's sized to the screen
            s.WidgetScale = 0.9;
            s.WidgetMap = s.VuMeters = s.SpectrumAnalyzer = s.EqualizerUnit = true;
            s.WidgetVisible = true;
            // A main window isn't kept over every other window
            s.WidgetTopmost = false;
            s.MapSource = s.WidgetMapSource = ViewModels.MapPageViewModel.DirectorySource;
            // Clicked dots aren't marked until that's turned on (the World map submenu, or the World map page)
            s.MapMarkClicked = false;
            // The radio's screen shows the album art, looked up online, not the visualizer
            s.WidgetScreen = "Art";
            s.AlbumArtLookup = true;
            _fitRadioOnFirstShow = true;
            _fillMapOnFirstRun = true;
        }
        Settings.Save();
        return update;
    }

    /// <summary>What the app's shortcut, the notification-area icon and a second launch open: the radio in app mode, the library in widget mode.</summary>
    public void ShowHome()
    {
        if (IsWidgetMode) ShowMainWindow();
        else ShowWidget();
    }

    /// <summary>
    /// Turns widget mode on or off. The radio comes back in its new form with the radio itself where it was on screen:
    /// the title bar goes on above it (or comes off).
    /// </summary>
    public void SetWidgetMode(bool on)
    {
        if (_exiting) return;
        if (IsWidgetMode != on)
        {
            Settings.Current.WidgetMode = on;
            Settings.Save();
            if (_widget is IRadioWidget old)
            {
                WidgetPlacement.RememberRadioSpot((Window)old);
                _widget = null;
                old.CloseFromApp();
            }
            MainViewModel?.RaiseWidgetVisibility();
            WidgetModeChanged?.Invoke(this, EventArgs.Empty);
        }
        ShowWidget();
    }

    /// <summary>Minimizes the radio to the taskbar (app mode).</summary>
    public void MinimizeRadio()
    {
        if (_widget != null) _widget.WindowState = WindowState.Minimized;
    }

    public void ShowMainWindow()
    {
        if (_exiting || MainViewModel == null) return;
        if (_mainWindow == null)
        {
            _mainWindow = new MainWindow(MainViewModel);
            _mainWindow.Closed += (_, _) => _mainWindow = null;
        }
        if (_comeBackQuietly && !_mainWindow.IsVisible)
        {
            ShowQuietly(_mainWindow);
            return;
        }
        _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized) _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
    }

    public void ShowSettingsPage() => ShowSettingsPage(null);

    /// <summary>Opens Settings scrolled to one of its cards (such as "LyricsCard"), or at the top.</summary>
    public void ShowSettingsPage(string? card)
    {
        ShowMainWindow();
        MainViewModel?.Navigate(ViewModels.SectionKind.Settings);
        if (card != null) Views.SettingsView.ShowCard(card);
    }

    public void ShowWeatherPage()
    {
        ShowMainWindow();
        MainViewModel?.Navigate(ViewModels.SectionKind.Weather);
    }

    /// <summary>
    /// Saves a station, if it isn't saved yet, and returns its saved copy. When it's the one playing, its saved copy plays
    /// on, so its plays and stars are kept with it.
    /// </summary>
    public Station SaveStation(Station station)
    {
        var saved = Library.AddOrGet(station);
        if (Player.CurrentStation is { IsLocal: false } current && !ReferenceEquals(current, saved)
            && ReferenceEquals(Library.FindExisting(current.RadioBrowserId, current.StreamUrl), saved))
            Player.ReplaceCurrentStation(saved);
        return saved;
    }

    /// <summary>
    /// Removes a station from the saved ones. When something uses it (a preset, a list, the alarm or a recording), it says
    /// so and asks first. False when it's still saved.
    /// </summary>
    public bool RemoveSavedStation(Station station)
    {
        if (Library.FindExisting(station.RadioBrowserId, station.StreamUrl) is not { } saved) return false;
        var uses = new List<string>();
        if (Presets.ButtonOf(saved.Id) is var preset and > 0) uses.Add($"It's on {Presets.Describe(preset)}, which will be empty.");
        var lists = Library.Lists.Where(l => l.StationIds.Contains(saved.Id)).Select(l => $"\"{l.Name}\"").ToList();
        if (lists.Count > 0)
            uses.Add(lists.Count == 1 ? $"It's in the list {lists[0]}, and comes off it."
                : $"It's in {lists.Count} lists ({string.Join(", ", lists)}), and comes off them.");
        if (Settings.Current.Alarm is { Enabled: true } alarm && alarm.StationId == saved.Id)
            uses.Add("Your alarm plays it, and will play another station.");
        if (Settings.Current.ScheduledRecordings.Any(r => r.Enabled && r.StationId == saved.Id))
            uses.Add("A scheduled recording is set for it, and won't record.");
        if (uses.Count > 0 && Views.Dialogs.Message(Views.Dialogs.Owner, "Remove station",
                $"Remove \"{saved.Name}\" from your saved stations?\n\n" + string.Join("\n", uses),
                Views.Dialogs.QuestionIcon, ["Remove", "Cancel"], defaultButton: 1) != 0) return false;
        Library.RemoveStations(new[] { saved });
        return true;
    }

    /// <summary>A station's rating changed: every copy of it (saved, played or in Local stations) redraws its stars.</summary>
    private void ShowStationRatings()
    {
        foreach (var s in Library.Stations) s.RaiseRating();
        foreach (var s in Library.Played) s.RaiseRating();
        foreach (var i in Local.Items)
        {
            i.Station.RaiseRating();
            if (!ReferenceEquals(i.Source, i.Station)) i.Source.RaiseRating();
        }
    }

    public void ShowLocalStationsPage()
    {
        ShowMainWindow();
        MainViewModel?.Navigate(ViewModels.SectionKind.Local);
    }

    /// <summary>Opens the library on the Recordings page (from the radio's record key).</summary>
    public void ShowRecordingsPage()
    {
        ShowMainWindow();
        MainViewModel?.Navigate(ViewModels.SectionKind.Recordings);
    }

    /// <summary>
    /// The radio tuned to another station while recording: the recording carries on with it, in a new file, in the same
    /// loop if it was in one. A song from My music can't be recorded, so the recording stops there.
    /// </summary>
    private async void FollowRecording()
    {
        if (!Player.IsActive || Player.CurrentStation is not { IsLocal: false } next)
        {
            Recorder.Stop();
            return;
        }
        try
        {
            await Recorder.StartAsync(next, Recorder.Loop);
        }
        catch (Exception ex)
        {
            Log.Error("Couldn't carry the recording on to the next station", ex);
            Tray?.Notify("Recording stopped", $"Couldn't record {next.Name}: {ex.Message}");
        }
    }

    /// <summary>Opens the library on the Saved stations page (from a preset's list of stations).</summary>
    public void ShowSavedStationsPage()
    {
        ShowMainWindow();
        MainViewModel?.Navigate(ViewModels.SectionKind.Saved);
    }

    /// <summary>Main window was closed by the user.</summary>
    public void OnMainWindowClosed()
    {
        // With the radio still on screen, closing the library just closes the library
        if (_exiting || IsWidgetVisible) return;
        if (Settings.Current.CloseToTray) ShowTrayHint();
        else ExitApp();
    }

    /// <summary>The first time every window is closed and the app keeps running, it says where it went.</summary>
    private void ShowTrayHint()
    {
        if (Settings.Current.TrayHintShown) return;
        Settings.Current.TrayHintShown = true;
        Settings.Save();
        Tray?.Notify("Still playing", $"{AppName} keeps running in the notification area. Right-click its icon there to exit.");
    }

    public void ShowWidget()
    {
        if (_exiting || MainViewModel == null) return;
        if (_widget == null)
        {
            var vm = Radio;
            Window widget = Settings.Current.WidgetStyle == "Vintage" ? new RadioWidget(vm) : new ModernRadio(vm);
            widget.Closed += (_, _) =>
            {
                if (ReferenceEquals(_widget, widget)) _widget = null;
            };
            _widget = widget;
        }
        if (_comeBackQuietly && !_widget.IsVisible) ShowQuietly(_widget);
        else
        {
            _widget.Show();
            if (_widget.WindowState == WindowState.Minimized) _widget.WindowState = WindowState.Normal;
            _widget.Activate();
        }
        Settings.Current.WidgetVisible = true;
        Settings.Save();
        MainViewModel.RaiseWidgetVisibility();
    }

    /// <summary>
    /// What the radio is doing (its band and dial, and whether WX put the weather on and what it goes back to). One for
    /// as long as the app runs: closing the radio's window (it keeps playing in the notification area), or switching
    /// between the modern and vintage radio or in and out of widget mode, opens a window on the same radio, so the WX
    /// key is still lit and still goes back to what was playing.
    /// </summary>
    public WidgetViewModel Radio => _radio ??= new WidgetViewModel(this);

    public void HideWidget()
    {
        if (_exiting) return;
        (_widget as IRadioWidget)?.CloseFromApp();
        _widget = null;
        Settings.Current.WidgetVisible = false;
        Settings.Save();
        MainViewModel?.RaiseWidgetVisibility();
        // In app mode this is closing the app's window: it keeps playing in the notification area, or exits
        if (IsMainWindowVisible) return;
        if (Settings.Current.CloseToTray) ShowTrayHint();
        else ExitApp();
    }

    public void ToggleWidget()
    {
        if (IsWidgetVisible) HideWidget();
        else ShowWidget();
    }

    /// <summary>The time format changed in Settings: everything showing a time of day shows it the new way.</summary>
    public void RefreshTimes()
    {
        foreach (var entry in Library.History) entry.RefreshTime();
        foreach (var song in Liked.Songs) song.RefreshTime();
        Alerts.RefreshTimes();
        Alarm.Refresh();
    }

    public void RefreshWidgetLayout() => (_widget as IRadioWidget)?.ApplyLayoutSettings();

    /// <summary>
    /// A severe weather alert interrupts the broadcast: the radio plays the local weather as its WX key does, open or
    /// not, so WX goes back to what was playing. False when there's no weather station to switch to.
    /// </summary>
    private bool InterruptForWeather()
    {
        // Through the radio even while its window is closed, so its WX key is lit when it opens and goes back
        Radio.InterruptForWeather();
        return Radio.IsWeatherOn;
    }

    /// <summary>Switches between the modern and the vintage radio, keeping it where it was.</summary>
    public void SetWidgetStyle(string style)
    {
        if (Settings.Current.WidgetStyle == style && _widget != null) return;
        Settings.Current.WidgetStyle = style;
        Settings.Save();
        var old = _widget;
        _widget = null;
        (old as IRadioWidget)?.CloseFromApp();
        Presets.LookChanged();
        if (old != null) ShowWidget();
    }

    /// <summary>The color of the modern radio's LCD: "Blue", "Text" (the radio's text color) or "Album" (the album art's).</summary>
    public void SetLcdColor(string color)
    {
        if (Settings.Current.LcdColor == color) return;
        Settings.Current.LcdColor = color;
        Settings.Save();
        RefreshWidgetLayout();
        Presets.LookChanged();
    }

    /// <summary>Opens the full-screen visualizer on the screen of whichever window asked for it.</summary>
    public void ShowVisualizer()
    {
        if (_exiting) return;
        if (_visualizerWindow != null)
        {
            _visualizerWindow.Activate();
            return;
        }
        var near = Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? _widget ?? (Window?)_mainWindow;
        _visualizerWindow = new VisualizerWindow(near);
        _visualizerWindow.Closed += (_, _) => _visualizerWindow = null;
        _visualizerWindow.Show();
    }

    public void ApplyTheme(string theme)
    {
        ThemeMode = theme switch
        {
            "Light" => ThemeMode.Light,
            "Dark" => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
    }

    /// <summary>Saves everything that's waiting to be saved (on exit, and before an export).</summary>
    public void SaveAllNow()
    {
        Settings?.SaveNow();
        Library?.SaveNow();
        Music?.SaveNow();
        Liked?.SaveNow();
        StationRatings?.SaveNow();
        MapMarks?.SaveNow();
    }

    /// <summary>Whether this run of the app draws its windows on the processor (see <see cref="AppSettings.DrawOnProcessor"/>).</summary>
    public bool DrawsOnProcessor { get; private set; }

    /// <summary>Closes the app and starts it again (after an import, so the imported data loads). With
    /// <paramref name="keepPlace"/>, it comes back on the Settings page if the library was open, and plays what was playing.</summary>
    public void RestartApp(bool keepPlace = false)
    {
        string args = "--restart";
        if (keepPlace && IsMainWindowVisible) args += " --settings";
        if (keepPlace && Player?.IsActive == true) args += " --resume";
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, args) { UseShellExecute = false });
        }
        catch (Exception ex)
        {
            ReportError($"Couldn't restart {AppName}: close it and open it again to finish", ex);
            return;
        }
        _restarting = true;
        ExitApp();
    }

    public void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        try
        {
            Recorder?.Stop();
            Scheduler?.Dispose();
            Leveler?.Dispose();
            SaveAllNow();
            (_widget as IRadioWidget)?.CloseFromApp();
            _visualizerWindow?.Close();
            _mainWindow?.Close();
            MediaControls?.Dispose();
            Tray?.Dispose();
            Visualizer?.Dispose();
            Player?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("Error during exit", ex);
        }
        _activateSignal?.Set();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (!_exiting && Settings != null)
        {
            try
            {
                Settings.SaveNow();
                Library?.SaveNow();
                Music?.SaveNow();
                Liked?.SaveNow();
                StationRatings?.SaveNow();
                MapMarks?.SaveNow();
                Tray?.Dispose();
            }
            catch { }
        }
        // A downloaded update installs now, with no windows: not when Windows is signing out or shutting down (it would
        // be cut off), nor when the app is only restarting
        if (!_sessionEnding && !_restarting && !_updating) InstallAtExit();
        // A start with no "Closed" before it: the app was cut off, by a crash or by Windows
        if (Settings != null) Log.Info("Closed");
        _singleInstance?.Dispose();
        base.OnExit(e);
    }

    // ------------------------------------------------------------------ notifications & errors

    private void OnTrackChanged(object? sender, TrackChangedEventArgs e)
    {
        if (!Settings.Current.ShowNotifications) return;
        if (_mainWindow is { IsActive: true }) return;
        var key = e.Station.Id + "|" + e.Title;
        if (key == _lastNotifiedTrack) return;
        _lastNotifiedTrack = key;
        Tray?.Notify(e.Station.Name, e.Title);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled UI exception", e.Exception);
        e.Handled = true;
        if (!_started && !_exiting)
        {
            // Failing during startup would otherwise leave an invisible process behind.
            _exiting = true;
            MessageBox.Show($"{AppName} couldn't start.\n\n" + (e.Exception.InnerException ?? e.Exception).Message +
                            "\n\nDetails were written to " + AppPaths.LogFile, AppName, MessageBoxButton.OK, MessageBoxImage.Error);
            try { Tray?.Dispose(); Player?.Dispose(); } catch { }
            Shutdown(1);
        }
    }

    public static void ReportError(string message, Exception ex)
    {
        Log.Error(message, ex);
        var text = ex is HttpRequestException or TaskCanceledException or NotSupportedException or InvalidOperationException
            ? ex.Message
            : $"{message}.\n\n{ex.Message}";
        if (Current?.Dispatcher is not { } ui) return;
        ui.Invoke(() => Dialogs.Message(Dialogs.Owner, AppName, text, Dialogs.WarningIcon, ["OK"]));
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(15),
            MaxConnectionsPerServer = 16,
        };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("InternetRadioDesktop/1.0");
        return client;
    }
}
