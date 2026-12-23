using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using Microsoft.Win32;

namespace InternetRadio.Services;

/// <summary>
/// The logs saved to one text file, to send for a problem to be looked at: what this copy is (its version, Windows,
/// how the radio is set up), then the app's log and the logs of the updates it installed. Everything in it is masked
/// for personal details (see <see cref="LogPrivacy"/>), so it can be read before it's sent.
/// </summary>
public static class LogReport
{
    /// <summary>"ReadyRadio-logs-2026-12-17-1840.txt"</summary>
    public static string FileName => $"ReadyRadio-logs-{DateTime.Now:yyyy-MM-dd-HHmm}.txt";

    /// <summary>"Windows 11 25H2 (build 26300.1234), X64"</summary>
    public static string WindowsText
    {
        get
        {
            var v = Environment.OSVersion.Version;
            string name = v.Major == 10 && v.Build >= 22000 ? "Windows 11" : v.Major == 10 ? "Windows 10" : $"Windows {v.Major}.{v.Minor}";
            string? release = null;
            int? revision = null;
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
                release = key?.GetValue("DisplayVersion") as string;
                revision = key?.GetValue("UBR") as int?;
            }
            catch { /* the build alone will do */ }
            string build = revision is { } r ? $"{v.Build}.{r}" : $"{v.Build}";
            return $"{name}{(string.IsNullOrWhiteSpace(release) ? "" : " " + release)} (build {build}), {RuntimeInformation.OSArchitecture}";
        }
    }

    /// <summary>Writes the logs to a file. Everything is masked for personal details.</summary>
    public static void Save(string path, App app)
    {
        var text = new StringBuilder();
        text.AppendLine($"Ready Radio logs, saved {DateTime.Now:yyyy-MM-dd HH:mm}");
        text.AppendLine("Personal details are masked: " + string.Join(", ", LogPrivacy.UserMark, LogPrivacy.PcMark, LogPrivacy.EmailMark,
            LogPrivacy.IpMark, LogPrivacy.LocationMark, LogPrivacy.AreaMark, LogPrivacy.ProfileMark) + " stand in for them.");
        text.AppendLine();
        text.AppendLine("== This copy ==");
        foreach (var line in AboutLines(app)) text.AppendLine(line);

        text.AppendLine();
        text.AppendLine("== The app's log (oldest first) ==");
        bool any = false;
        foreach (var file in new[] { AppPaths.LogFile + ".old", AppPaths.LogFile })
        {
            if (Read(file) is not { } log) continue;
            text.Append(log);
            if (!log.EndsWith('\n')) text.AppendLine();
            any = true;
        }
        if (!any) text.AppendLine("(empty)");

        text.AppendLine();
        text.AppendLine("== The logs of updates the app installed ==");
        var updates = UpdateLogs();
        if (updates.Count == 0) text.AppendLine("(none)");
        foreach (var file in updates)
        {
            text.AppendLine($"--- {Path.GetFileName(file)} ---");
            text.AppendLine(Read(file) ?? "(couldn't be read)");
        }

        // Masked once more as a whole: lines written by versions from before the masking, and the installers' own logs
        File.WriteAllText(path, LogPrivacy.Scrub(text.ToString()), new UTF8Encoding(false));
    }

    /// <summary>The address of GitHub's form for a new issue, with the version and Windows filled in (nothing personal).</summary>
    public static string IssueUrl()
    {
        string body =
            "**What happened?**\n\n\n" +
            "**What did you expect to happen?**\n\n\n" +
            "**How to make it happen again** (if you know)\n\n\n" +
            "**Logs**\nIn Ready Radio: Settings › Problems and logs › Save logs…, then drag the file it saved into this box.\n\n" +
            $"---\nReady Radio {UpdateService.CurrentText} · {WindowsText}";
        return $"{UpdateService.IssuesUrl}/new?body={Uri.EscapeDataString(body)}";
    }

    // What this copy is, and how the radio is set up (nothing personal: no stations, area or folders)
    private static IEnumerable<string> AboutLines(App app)
    {
        var s = app.Settings.Current;
        string kind = AppPaths.IsTestCopy ? "a test copy" : UpdateService.Installed ? "installed" : "run from a build";
        yield return $"Ready Radio {UpdateService.CurrentText} ({kind}), {RuntimeInformation.FrameworkDescription}";
        yield return WindowsText;
        yield return $"Screen: {SystemParameters.PrimaryScreenWidth:0} x {SystemParameters.PrimaryScreenHeight:0} (at the display's scale)";
        yield return $"Radio: {s.WidgetStyle}{(app.Presets.OnLcd ? $" LCD with {app.Presets.LcdCount} presets, {s.LcdColor}" : "")}, {(app.IsWidgetMode ? "widget mode" : "app mode")}, screen {s.WidgetScreen}, size {s.WidgetScale:0.##}, " +
                     $"finish {s.PanelFinish}, {s.WidgetFps} frames a second";
        var units = new List<string>();
        if (s.WidgetMap) units.Add(s.WidgetMapVisualizer ? "world map (with the visualizer)" : "world map");
        if (s.VuMeters) units.Add("VU meters");
        if (s.SpectrumAnalyzer) units.Add(s.SpectrumVisualizer ? "spectrum analyzer (with the visualizer)" : "spectrum analyzer");
        if (s.EqualizerUnit) units.Add("equalizer");
        if (s.LyricsUnit) units.Add("lyrics panel");
        yield return "Units: " + (units.Count > 0 ? string.Join(", ", units) : "none");
        yield return $"Backlight: {(s.Backlight ? "on, " + s.BacklightPlace : "off")}; lyrics {(s.LyricsShown ? "on" : "off")}; " +
                     $"equalizer {(s.EqualizerOn ? "on" : "off")}; visualizer up to {s.VisualizerMaxSize} px at {s.VisualizerFps} frames a second";
        yield return $"Weather alerts: {(s.WeatherAlerts ? s.WeatherAlertInterrupt ? "on, severe ones interrupt" : "on" : "off")}; " +
                     $"WX key {(s.WidgetWxKey ? "shown" : "hidden")}";
        yield return $"Updates: {(s.CheckForUpdates ? "checked automatically" : "checked by hand")}, " +
                     $"{(s.InstallUpdatesAutomatically ? "installed by themselves" : "installed when chosen")}";
        yield return $"Starts with Windows: {(s.StartWithWindows ? "yes" : "no")}; closes to the notification area: {(s.CloseToTray ? "yes" : "no")}; " +
                     $"resumes playing: {(s.ResumeOnStartup ? "yes" : "no")}";
        yield return $"Library: {app.Library.Stations.Count:N0} saved stations, {app.Library.Stations.Count(x => x.Rating > 0):N0} with stars, " +
                     $"{app.Library.Lists.Count:N0} lists, {app.Music.Tracks.Count:N0} songs in My music";
        yield return $"Playing: {(app.Player.IsActive ? "yes" : "no")}";
    }

    private static List<string> UpdateLogs()
    {
        try
        {
            return Directory.Exists(UpdateService.Folder)
                ? Directory.GetFiles(UpdateService.Folder, "*.log").OrderBy(File.GetLastWriteTime).ToList()
                : new List<string>();
        }
        catch { return new List<string>(); }
    }

    // Read even while the app is writing to it
    private static string? Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
        catch { return null; }
    }
}
