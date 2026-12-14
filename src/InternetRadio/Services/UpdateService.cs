using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using InternetRadio.Models;

namespace InternetRadio.Services;

/// <summary>
/// Updates. About once a day (a minute after the app starts, then every few hours once the last check is a day old)
/// the app asks GitHub for its newest release (seenixh/ReadyRadio). A newer version shows on the Updates card in
/// Settings, with what's new. With "Install updates by themselves" on, its installer is downloaded in the background and
/// checked (its size and SHA-256 must match what GitHub published, and it must be a newer Ready Radio), and it goes in
/// with nothing shown at a quiet moment (the radio is off and the PC has been left alone, see App.Updates), as Windows
/// starts the app, or when the app is exited. The installer starts the app again afterwards, whether or not the update
/// went in; the app tells by its version (see <see cref="UpdateRecord"/>). The log says what happened.
/// </summary>
public sealed class UpdateService
{
    private const string LatestRelease = "https://api.github.com/repos/seenixh/ReadyRadio/releases/latest";

    /// <summary>The app's repository on GitHub: its source code, releases and release notes.</summary>
    public const string RepositoryUrl = "https://github.com/seenixh/ReadyRadio";
    public const string ReleasesUrl = RepositoryUrl + "/releases";
    public const string IssuesUrl = RepositoryUrl + "/issues";

    /// <summary>What an installer has to say it is to be run.</summary>
    private const string ProductName = "Ready Radio";

    private readonly HttpClient _http;
    private readonly SettingsService _settings;
    private readonly DispatcherTimer _timer;
    private CancellationTokenSource? _download;

    public UpdateService(HttpClient http, SettingsService settings)
    {
        _http = http;
        _settings = settings;
        _timer = new DispatcherTimer { Interval = Quick ? TimeSpan.FromSeconds(3) : TimeSpan.FromMinutes(1) };
        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = Quick ? TimeSpan.FromSeconds(5) : TimeSpan.FromHours(3);
            if (S.CheckForUpdates && CheckIsDue) await CheckAsync(quiet: true);
        };
    }

    private AppSettings S => _settings.Current;

    // ------------------------------------------------------------------ test copies

    /// <summary>
    /// A test copy (<see cref="AppPaths.IsTestCopy"/>) also reads READYRADIO_TEST_API (a stand-in for GitHub's
    /// latest-release URL, such as a local server), READYRADIO_TEST_VERSION (the version it acts as),
    /// READYRADIO_TEST_QUICK=1 (checks and quiet moments in seconds instead of hours and minutes) and
    /// READYRADIO_TEST_ACTION: exit (exits once an update is downloaded), install (installs a new version as Download
    /// and install does) or render:&lt;file.png&gt; (draws Settings' Updates card to a picture after the first check).
    /// </summary>
    public static bool TestMode => AppPaths.IsTestCopy;

    private static string? TestEnv(string name) =>
        TestMode && Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;

    public static bool Quick => TestEnv("READYRADIO_TEST_QUICK") == "1";
    public static string? TestAction => TestEnv("READYRADIO_TEST_ACTION");
    private static string Api => TestEnv("READYRADIO_TEST_API") ?? LatestRelease;

    // ------------------------------------------------------------------ this copy

    /// <summary>This version of the app (or the one a test copy acts as).</summary>
    public static Version Current =>
        Releases.ParseVersion(TestEnv("READYRADIO_TEST_VERSION"))
        ?? Releases.Normalize(typeof(App).Assembly.GetName().Version ?? new Version(0, 0, 0));

    public static string CurrentText => Releases.Text(Current);

    /// <summary>
    /// Installed with the installer (its uninstaller is next to the app): only such a copy updates itself. One run from
    /// elsewhere (a build, or files copied by hand) only says there's a new version.
    /// </summary>
    public static bool Installed => File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    /// <summary>Where a downloaded installer waits: %LOCALAPPDATA%\InternetRadio\Updates (not part of an export).</summary>
    public static string Folder { get; } = TestMode
        ? Path.Combine(AppPaths.DataDir, "Updates")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InternetRadio", "Updates");

    /// <summary>Names the installer an update started, while it runs, so the app opened meanwhile waits for it.</summary>
    private static string InstallingFile => Path.Combine(Folder, "installing");

    // ------------------------------------------------------------------ what the Updates card shows

    public bool IsChecking { get; private set; }
    public bool IsDownloading { get; private set; }

    /// <summary>How far a download is, from 0 to 1.</summary>
    public double Progress { get; private set; }

    /// <summary>The newest release, when it's newer than this version.</summary>
    public ReleaseInfo? Available { get; private set; }

    /// <summary>What went wrong with the last download or install that was asked for, if anything.</summary>
    public string? Problem { get; private set; }

    /// <summary>When it last looked: "Last checked today at 3:04 PM."</summary>
    public string Status { get; private set; } = "";

    /// <summary>Something on the card changed.</summary>
    public event EventHandler? Changed;

    /// <summary>A check found a new version that doesn't go in by itself (for a notification).</summary>
    public event EventHandler<ReleaseInfo>? Found;

    /// <summary>A new version is downloaded and checked, and can go in by itself.</summary>
    public event EventHandler? Downloaded;

    private bool CheckIsDue =>
        Quick || S.LastUpdateCheck is not { } last || last > DateTime.Now || DateTime.Now - last >= UpdateRecord.RetryAfter;

    public bool IsSkipped => Available is { } u && UpdateRecord.Skipped(S, u.Version);

    /// <summary>Clears out what's done with, then checks on a timer.</summary>
    public void Start()
    {
        CleanUp();
        ShowLastChecked();
        _timer.Start();
    }

    /// <summary>Installers (and their logs) of versions that are in now or older, and downloads that were cut off.</summary>
    private static void CleanUp()
    {
        try
        {
            if (!Directory.Exists(Folder)) return;
            foreach (string file in Directory.GetFiles(Folder))
            {
                string name = Path.GetFileName(file);
                bool stale = name.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
                             || (VersionOf(name) is { } v && v <= Current)
                             // (what versions before 1.6.0 named their installers' logs)
                             || (name.StartsWith("install-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".log", StringComparison.OrdinalIgnoreCase));
                if (stale) File.Delete(file);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Clearing old updates failed", ex);
        }
    }

    private void ShowLastChecked()
    {
        Status = S.LastUpdateCheck is { } t
            ? $"Last checked {(t.Date == DateTime.Today ? "today" : t.Date == DateTime.Today.AddDays(-1) ? "yesterday" : t.ToString("MMMM d"))} at {Infrastructure.Clock.Time(t)}."
            : "Not checked yet.";
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);

    public void ShowProblem(string? problem)
    {
        Problem = problem;
        Raise();
    }

    // ------------------------------------------------------------------ checking

    /// <summary>
    /// Asks GitHub for the newest release. A newer one shows on the card; it's downloaded by itself when it can go in by
    /// itself, and otherwise <see cref="Found"/> says it's there. <paramref name="quiet"/>: a check of the app's own.
    /// </summary>
    public async Task CheckAsync(bool quiet = false)
    {
        if (IsChecking || IsDownloading) return;
        IsChecking = true;
        if (!quiet) Problem = null;
        Status = "Checking for updates…";
        Raise();
        ReleaseInfo? found = null;
        try
        {
            var latest = await LatestAsync();
            S.LastUpdateCheck = DateTime.Now;
            _settings.Save();
            found = latest.Version > Current ? latest : null;
            Available = found;
            if (found != null) Log.Info($"Update: version {found.VersionText} is out (this is {CurrentText})");
            ShowLastChecked();
        }
        catch (Exception ex) when (ex is UpdateException or HttpRequestException or TaskCanceledException or IOException or JsonException)
        {
            Log.Error("Checking for updates failed", ex);
            Status = "Couldn't check for updates just now. " + (ex is UpdateException ? ex.Message : "GitHub couldn't be reached.");
        }
        finally
        {
            IsChecking = false;
            Raise();
        }
        if (found == null) return;

        if (UpdateRecord.Skipped(S, found.Version)) return;
        if (S.InstallUpdatesAutomatically && Installed)
        {
            // (One that didn't go in waits a day; the app said so already.)
            if (!UpdateRecord.RecentlyFailed(S, found.Version, DateTime.Now) && await DownloadAsync(found, quiet: true) != null)
                Downloaded?.Invoke(this, EventArgs.Empty);
        }
        else if (S.UpdateAnnounced != found.VersionText)
        {
            S.UpdateAnnounced = found.VersionText;
            _settings.Save();
            Found?.Invoke(this, found);
        }
    }

    /// <summary>The newest release on GitHub. Throws with a readable message when there's none to be had.</summary>
    private async Task<ReleaseInfo> LatestAsync()
    {
        using var asking = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(HttpMethod.Get, Api);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await _http.SendAsync(request, asking.Token);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) throw new UpdateException("No releases have been published yet.");
        if ((int)response.StatusCode is 403 or 429) throw new UpdateException("GitHub asked to wait a while before checking again.");
        response.EnsureSuccessStatusCode();
        return Releases.Parse(await response.Content.ReadAsStringAsync(asking.Token))
               ?? throw new UpdateException("The newest release isn't one that can be installed.");
    }

    /// <summary>Skip this version (or stop skipping it).</summary>
    public void Skip(bool skip)
    {
        if (Available is not { } u) return;
        S.SkipVersion = skip ? u.VersionText : null;
        _settings.Save();
        Log.Info(skip ? $"Update: version {u.VersionText} is skipped" : $"Update: version {u.VersionText} isn't skipped any more");
        Raise();
    }

    // ------------------------------------------------------------------ downloading

    /// <summary>
    /// Downloads and checks the release's installer (a checked one that's here already is used as it is). Returns where
    /// it is, or null when it was canceled or didn't work out (then <see cref="Problem"/> says why, unless quiet).
    /// </summary>
    public async Task<string?> DownloadAsync(ReleaseInfo u, bool quiet = false)
    {
        if (IsDownloading) return null;
        if (FindReady() is { } ready && ready.Version == u.Version) return ready.File;
        if (u.Installer is not { } asset)
        {
            if (!quiet) ShowProblem("This release has no installer to update with. Use the release page.");
            Log.Info($"Update: version {u.VersionText} has no installer");
            return null;
        }
        string file = Path.Combine(Folder, Releases.InstallerPrefix + u.VersionText + ".exe");
        string part = file + ".part";
        IsDownloading = true;
        Progress = 0;
        if (!quiet) Problem = null;
        _download = new CancellationTokenSource(TimeSpan.FromMinutes(30));
        var ct = _download.Token;
        Raise();
        try
        {
            // GitHub's own checksum of the file, or else the .sha256 file published next to it
            string? expected = asset.Sha256;
            if (expected == null && u.Checksum != null)
                expected = Releases.ParseSha256(await _http.GetStringAsync(u.Checksum.DownloadUrl, ct));
            if (expected == null) throw new UpdateException("GitHub gave no checksum for this version, so it isn't installed from here. Use the release page.");

            Log.Info($"Update: downloading version {u.VersionText}");
            Directory.CreateDirectory(Folder);
            using (var response = await _http.GetAsync(asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                response.EnsureSuccessStatusCode();
                long total = response.Content.Headers.ContentLength ?? asset.Size;
                await using var source = await response.Content.ReadAsStreamAsync(ct);
                await using var target = File.Create(part);
                var buffer = new byte[128 * 1024];
                long done = 0;
                double shown = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, ct)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), ct);
                    done += read;
                    if (total > 0 && (double)done / total - shown >= 0.01)
                    {
                        shown = Progress = (double)done / total;
                        Raise();
                    }
                }
            }
            await Task.Run(() => Verify(part, asset.Size, expected), ct);
            File.Move(part, file, overwrite: true);
            File.WriteAllText(file + ".ok", expected);
            Progress = 1;
            Log.Info($"Update: version {u.VersionText} is downloaded and checked");
            return file;
        }
        catch (Exception ex)
        {
            bool canceled = ex is OperationCanceledException && _download?.IsCancellationRequested == true && !quiet;
            if (canceled) Log.Info("Update: the download was canceled");
            else Log.Error($"Downloading the update to version {u.VersionText} failed", ex);
            TryDelete(part);
            if (!quiet && !canceled)
                ShowProblem(ex is UpdateException ? ex.Message
                    : ex is OperationCanceledException ? "The download took too long. Try again."
                    : "The download didn't work. Check your internet connection and try again.");
            return null;
        }
        finally
        {
            IsDownloading = false;
            _download?.Dispose();
            _download = null;
            Raise();
        }
    }

    public void CancelDownload() => _download?.Cancel();

    /// <summary>Only a complete, untampered, newer Ready Radio installer gets run.</summary>
    public static void Verify(string file, long size, string sha256)
    {
        if (size > 0 && new FileInfo(file).Length != size) throw new UpdateException("The download is incomplete. Try again.");
        using (var stream = File.OpenRead(file))
        {
            if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(sha256, StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("The download doesn't match GitHub's checksum, so it wasn't used.");
        }
        var info = FileVersionInfo.GetVersionInfo(file);
        // (An installer's version strings are padded with spaces.)
        if (!string.Equals(info.ProductName?.Trim(), ProductName, StringComparison.Ordinal))
            throw new UpdateException($"The downloaded file isn't a {ProductName} installer.");
        var v = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
        if (v <= Current) throw new UpdateException($"The downloaded installer is version {Releases.Text(v)}, which isn't newer than this one ({CurrentText}).");
    }

    /// <summary>A downloaded, checked installer for a version newer than this one, if one is waiting.</summary>
    public static (Version Version, string File)? FindReady()
    {
        try
        {
            if (!Directory.Exists(Folder)) return null;
            return Directory.GetFiles(Folder, Releases.InstallerPrefix + "*.exe")
                .Where(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(f + ".ok"))
                .Select(f => (Version: VersionOf(Path.GetFileName(f)), File: f))
                .Where(u => u.Version != null && u.Version > Current)
                .OrderByDescending(u => u.Version)
                .Select(u => ((Version, string)?)(u.Version!, u.File))
                .FirstOrDefault();
        }
        catch (Exception ex)
        {
            Log.Error("Looking for a downloaded update failed", ex);
            return null;
        }
    }

    // ------------------------------------------------------------------ installing

    /// <summary>
    /// Starts a waiting update's installer: <paramref name="mode"/> "auto" (nothing shown; the app comes back without
    /// the focus), "click" (its progress shown; the app comes back) or "exit" (nothing shown, as the app exits; it isn't
    /// started again). <paramref name="more"/>: what the app comes back as, such as "/RELAUNCH=autostart /TRAY=1" (see
    /// installer\ReadyRadio.iss). The installer is checked again first. Returns what went wrong, or null.
    /// </summary>
    public static string? RunInstaller(SettingsService settings, (Version Version, string File) update, string mode, string more = "")
    {
        var s = settings.Current;
        try
        {
            Verify(update.File, 0, File.ReadAllText(update.File + ".ok").Trim());
            var args = new StringBuilder(mode == "click" ? "/SILENT" : "/VERYSILENT");
            args.Append(" /SUPPRESSMSGBOXES /NORESTART /NOCANCEL /SP-");
            args.Append($" /LOG=\"{Path.ChangeExtension(update.File, ".log")}\" /UPDATE={mode} /UPDATEPID={Environment.ProcessId}");
            if (more.Length > 0) args.Append(' ').Append(more);
            UpdateRecord.Starting(s, update.Version);
            settings.SaveNow();
            using var setup = Process.Start(new ProcessStartInfo(update.File, args.ToString()) { UseShellExecute = true, WorkingDirectory = Folder })
                              ?? throw new UpdateException("The installer didn't start.");
            s.UpdateInstallerPid = setup.Id;
            settings.SaveNow();
            File.WriteAllText(InstallingFile, setup.Id.ToString());
            Log.Info($"Update: the installer for version {Releases.Text(update.Version)} started ({mode})");
            return null;
        }
        catch (Exception ex)
        {
            Log.Error("Starting the update's installer failed", ex);
            s.UpdateInstalling = null;
            s.UpdateInstallerPid = 0;
            if (ex is UpdateException) TryDelete(update.File + ".ok"); // downloaded again next time
            settings.SaveNow();
            return ex is UpdateException ? ex.Message : "The installer couldn't be started.";
        }
    }

    /// <summary>True while the installer an update started (by its process ID) is still at work.</summary>
    public static bool InstallerRunning(int pid)
    {
        if (pid <= 0) return false;
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited && p.ProcessName.StartsWith(Releases.InstallerPrefix, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// The app was opened while an update it started is still installing: waits for that to finish (a few seconds,
    /// at most 3 minutes) before going on, so it doesn't run from files being replaced.
    /// </summary>
    public static void WaitForInstaller()
    {
        try
        {
            if (!File.Exists(InstallingFile)) return;
            if (int.TryParse(File.ReadAllText(InstallingFile).Trim(), out int id))
            {
                try
                {
                    using var setup = Process.GetProcessById(id);
                    if (setup.ProcessName.StartsWith(Releases.InstallerPrefix, StringComparison.OrdinalIgnoreCase))
                        setup.WaitForExit(TimeSpan.FromMinutes(3));
                }
                catch (ArgumentException)
                {
                    // It's finished
                }
            }
            File.Delete(InstallingFile);
        }
        catch (Exception ex)
        {
            Log.Error("Waiting for an update to finish installing failed", ex);
        }
    }

    /// <summary>"ReadyRadio-Setup-1.3.0.exe" (or its ".ok", ".part" or ".log" files) → 1.3.0.</summary>
    private static Version? VersionOf(string name)
    {
        if (!name.StartsWith(Releases.InstallerPrefix, StringComparison.OrdinalIgnoreCase)) return null;
        string rest = name[Releases.InstallerPrefix.Length..];
        int end = rest.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (end < 0) end = rest.IndexOf(".log", StringComparison.OrdinalIgnoreCase);
        if (end < 0) return null;
        return Releases.ParseVersion(rest[..end]);
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* left for the next clean-up */ }
    }
}

/// <summary>A problem with an update, said in words that can be shown as they are.</summary>
public sealed class UpdateException : Exception
{
    public UpdateException(string message) : base(message) { }
}
