using System.IO;
using InternetRadio.Models;

namespace InternetRadio.Services;

/// <summary>
/// Checks of the update logic that needs nothing but itself (reading GitHub's release data and what the app remembers
/// about the updates it starts): ReadyRadio.exe --update-selftest result.txt. Exit code 0 when all pass.
/// </summary>
public static class UpdateSelfTest
{
    public static int Run(string outPath)
    {
        var lines = new List<string>();
        int failed = 0;
        void Check(string name, object? actual, object? expected)
        {
            bool ok = Equals(actual, expected);
            if (!ok) failed++;
            lines.Add($"{(ok ? "ok  " : "FAIL")} {name}: {actual ?? "null"}{(ok ? "" : $" (expected {expected ?? "null"})")}");
        }

        const string json = """
            {"tag_name":"v1.6.0","name":"Ready Radio 1.6.0","body":"## What's new\n- **Updates** that [install](https://x) themselves\n\n| File | What |\n|---|---|\n| Setup | Installer |",
             "html_url":"https://github.com/seenixh/ReadyRadio/releases/tag/v1.6.0","draft":false,"prerelease":false,
             "assets":[{"name":"ReadyRadio-Setup-1.6.0.exe","browser_download_url":"https://x/s.exe","size":20},
                       {"name":"ReadyRadio-Setup-1.6.0.exe.sha256","browser_download_url":"https://x/s.sha256","size":10},
                       {"name":"ReadyRadio-Setup-1.5.0.exe","browser_download_url":"https://x/old.exe","size":30}]}
            """;
        var rel = Releases.Parse(json);
        Check("release version", rel?.VersionText, "1.6.0");
        Check("release installer is this version's", rel?.Installer?.Name, "ReadyRadio-Setup-1.6.0.exe");
        Check("release checksum file", rel?.Checksum?.Name, "ReadyRadio-Setup-1.6.0.exe.sha256");
        Check("release no digest", rel?.Installer?.Sha256, null);
        string digest = new('c', 64);
        var withDigest = Releases.Parse(json.Replace("\"size\":20}", $"\"size\":20,\"digest\":\"sha256:{digest.ToUpperInvariant()}\"}}"));
        Check("release digest", withDigest?.Installer?.Sha256, digest);
        Check("release md5 digest ignored", Releases.ParseDigest("md5:abc"), null);
        Check("release draft skipped", Releases.Parse(json.Replace("\"draft\":false", "\"draft\":true")), null);
        Check("release prerelease skipped", Releases.Parse(json.Replace("\"prerelease\":false", "\"prerelease\":true")), null);
        Check("release no installer", Releases.Parse(json.Replace("ReadyRadio-Setup-1.6.0.exe", "Other.exe"))?.Installer, null);
        Check("version tag with suffix", Releases.ParseVersion("v1.6.0-beta")?.ToString(), "1.6.0");
        Check("version four parts", Releases.Text(new Version(1, 6, 0, 0)), "1.6.0");
        Check("checksum file", Releases.ParseSha256($"{digest.ToUpperInvariant()}  ReadyRadio-Setup-1.6.0.exe"), digest);
        string notes = Releases.NotesToPlainText(rel?.Notes);
        Check("notes plain", notes.Split('\n')[0], "What's new");
        Check("notes bullet and link", notes.Split('\n')[1], "• Updates that install themselves");
        Check("notes table", notes.Contains("• Setup — Installer"), true);

        var now = new DateTime(2026, 12, 13, 12, 0, 0);
        Version v15 = new(1, 5, 0), v16 = new(1, 6, 0);
        var s = new AppSettings();
        Check("defaults on", s.CheckForUpdates && s.InstallUpdatesAutomatically, true);
        Check("record none", UpdateRecord.AfterStart(s, v15, false, _ => false, now, out _, out _), UpdateRecord.Outcome.None);
        UpdateRecord.Starting(s, v16);
        s.UpdateInstallerPid = 42;
        Check("record still installing", UpdateRecord.AfterStart(s, v15, false, pid => pid == 42, now, out _, out _), UpdateRecord.Outcome.StillInstalling);
        Check("record installed", UpdateRecord.AfterStart(s, v16, true, pid => pid == 42, now, out var wanted, out _), UpdateRecord.Outcome.Installed);
        Check("record installed version", wanted?.ToString(), "1.6.0");
        Check("record cleared", s.UpdateInstalling, null);
        UpdateRecord.Starting(s, v16);
        Check("record failed", UpdateRecord.AfterStart(s, v15, true, _ => false, now, out _, out bool told), UpdateRecord.Outcome.NotInstalled);
        Check("record failed not told before", told, false);
        Check("record waits a day", UpdateRecord.RecentlyFailed(s, v16, now.AddHours(19)), true);
        Check("record tries again", UpdateRecord.RecentlyFailed(s, v16, now.AddHours(21)), false);
        Check("record newer not held", UpdateRecord.RecentlyFailed(s, new Version(1, 6, 1), now), false);
        Check("record clock set back", UpdateRecord.RecentlyFailed(s, v16, now.AddDays(-3)), false);
        UpdateRecord.Starting(s, v16);
        UpdateRecord.AfterStart(s, v15, true, _ => false, now.AddDays(1), out _, out told);
        Check("record failed again told before", told, true);
        UpdateRecord.AfterStart(s, v16, false, _ => false, now, out _, out _);
        Check("record failure forgotten once in", s.UpdateFailed, null);
        s.SkipVersion = "1.6.0";
        Check("record skipped", UpdateRecord.Skipped(s, v16), true);
        Check("record skip per version", UpdateRecord.Skipped(s, new Version(1, 6, 1)), false);

        lines.Insert(0, $"{lines.Count - failed} passed, {failed} failed");
        File.WriteAllLines(outPath, lines);
        return failed == 0 ? 0 : 1;
    }
}
