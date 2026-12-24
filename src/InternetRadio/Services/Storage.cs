using System.IO;
using System.Windows.Threading;
using InternetRadio.Models;

namespace InternetRadio.Services;

public static class AppPaths
{
    /// <summary>
    /// A copy for testing (the READYRADIO_DATA environment variable names a folder): everything it keeps goes in that
    /// folder, and it leaves the rest of the PC alone (no Start with Windows, media keys or Windows notifications, and
    /// it runs next to a real copy). Its updates can be pointed at a test server (see <see cref="UpdateService"/>).
    /// </summary>
    public static string? TestRoot { get; } =
        Environment.GetEnvironmentVariable("READYRADIO_DATA") is { Length: > 0 } root ? Path.GetFullPath(root) : null;

    public static bool IsTestCopy => TestRoot != null;

    public static string DataDir { get; } = TestRoot ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "InternetRadio");

    public static string CacheDir { get; } = TestRoot != null ? Path.Combine(TestRoot, "Cache") : Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InternetRadio", "Cache");

    public static string LibraryFile => Path.Combine(DataDir, "library.json");
    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string WeatherFile => Path.Combine(DataDir, "weather.json");
    public static string LikedFile => Path.Combine(DataDir, "liked.json");
    public static string LocalStationsFile => Path.Combine(DataDir, "local.json");
    public static string StationRatingsFile => Path.Combine(DataDir, "station-ratings.json");
    /// <summary>The covers of liked songs, kept so they stay when the album art cache is cleared out.</summary>
    public static string LikedCoversDir => Path.Combine(DataDir, "Liked covers");
    public static string LogFile => Path.Combine(DataDir, "app.log");
    public static string FaviconDir => Path.Combine(CacheDir, "logos");
    public static string ArtDir => Path.Combine(CacheDir, "art");

    /// <summary>Where people can drop their own Milkdrop presets (.milk files) for the visualizer.</summary>
    public static string PresetsDir => Path.Combine(DataDir, "Presets");

    public static string DefaultRecordingsDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Internet Radio Recordings");

    static AppPaths()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            Directory.CreateDirectory(FaviconDir);
            Directory.CreateDirectory(ArtDir);
        }
        catch { /* surfaced later when saving */ }
    }
}

public static class Log
{
    private static readonly object Gate = new();

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex == null ? message : $"{message}: {Describe(ex)}");

    private static string Describe(Exception ex)
    {
        var text = $"{ex.GetType().Name}: {ex.Message}";
        for (var inner = ex.InnerException; inner != null; inner = inner.InnerException)
            text += $" ---> {inner.GetType().Name}: {inner.Message}";
        return text + Environment.NewLine + ex.StackTrace;
    }

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                var file = AppPaths.LogFile;
                var info = new FileInfo(file);
                if (info.Exists && info.Length > 1_000_000)
                    File.Move(file, file + ".old", true);
                // Personal details are masked before anything is written (see LogPrivacy)
                File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {LogPrivacy.Scrub(message)}{Environment.NewLine}");
            }
        }
        catch { /* logging must never throw */ }
    }
}

public sealed class SettingsService
{
    private readonly DispatcherTimer _timer;
    private readonly object _ioLock = new();
    private int _saves, _written;

    public SettingsService()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _timer.Tick += (_, _) => SaveInBackground();
    }

    public AppSettings Current { get; private set; } = new();

    /// <summary>There were no settings to load: the app is running for the first time on this PC (for this user).</summary>
    public bool IsFirstRun { get; private set; }

    public void Load()
    {
        var loaded = JsonStore.Load<AppSettings>(AppPaths.SettingsFile);
        IsFirstRun = loaded == null && !File.Exists(AppPaths.SettingsFile) && JsonStore.Problems.Count == 0;
        Current = loaded ?? new AppSettings();
        Current.Alarm ??= new AlarmSettings();
        Current.Alarm.Days ??= new List<DayOfWeek>();
        Current.StationEqualizers ??= new();
        Current.StationLoudness ??= new();
        Current.SpectrumColors ??= new();
        Current.SpectrumBackgrounds ??= new();
        Current.VuMeterLamps ??= new();
        Current.VuMeterFaces ??= new();
        Current.VuMeterDomes ??= new();
        Current.StationPresets ??= new();
        Current.ColumnSorts ??= new();
        Current.ColumnOrders ??= new();
        Current.HiddenColumns ??= new();
        Current.ScheduledRecordings ??= new();
        foreach (var r in Current.ScheduledRecordings) r.Days ??= new List<DayOfWeek>();
        // The random key's "Your favorites", from before they were saved stations with three stars
        if (Current.RandomFromFavorites)
        {
            Current.RandomFromFavorites = false;
            Current.RandomFromWorld = false;
            Current.RandomStars = StarScale.Most;
        }
        Current.SettleFilters();
    }

    /// <summary>Debounced save.</summary>
    public void Save()
    {
        _timer.Stop();
        _timer.Start();
    }

    // Settings change while the radio plays (its volume, for one), so waiting for the disk is left to another thread
    private void SaveInBackground()
    {
        _timer.Stop();
        byte[] data;
        try { data = JsonStore.ToBytes(Current, indented: true); }
        catch (Exception ex)
        {
            Log.Error("Saving settings failed", ex);
            return;
        }
        int number = ++_saves;
        Task.Run(() => Write(data, number));
    }

    /// <summary>Synchronous save, used on exit.</summary>
    public void SaveNow()
    {
        _timer.Stop();
        try { Write(JsonStore.ToBytes(Current, indented: true), ++_saves); }
        catch (Exception ex) { Log.Error("Saving settings failed", ex); }
    }

    private void Write(byte[] data, int number)
    {
        lock (_ioLock)
        {
            // A later save got here first
            if (number < _written) return;
            try
            {
                JsonStore.SaveBytes(AppPaths.SettingsFile, data);
                _written = number;
            }
            catch (Exception ex) { Log.Error("Saving settings failed", ex); }
        }
    }
}
