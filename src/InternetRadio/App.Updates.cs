using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using InternetRadio.Services;

namespace InternetRadio;

/// <summary>
/// The app's side of updates (see <see cref="UpdateService"/>): when a downloaded update goes in by itself (at a quiet
/// moment, as Windows starts the app, or on Exit), what the app comes back as, and what it says afterwards.
/// </summary>
public partial class App
{
    private DispatcherTimer? _quietTimer;

    /// <summary>
    /// Started again by an update that went in by itself (--silent): the windows come back without taking the focus,
    /// just behind the window in front, or minimized as they were (--minimized).
    /// </summary>
    private bool _comeBackQuietly, _comeBackMinimized;

    private UpdateRecord.Outcome _lastUpdate;
    private Version? _lastUpdateVersion;
    private bool _lastUpdateToldBefore, _testInstalling, _rendered;

    /// <summary>How long the PC has to be left alone before an update goes in by itself.</summary>
    private static TimeSpan QuietAfter => UpdateService.Quick ? TimeSpan.FromSeconds(5) : TimeSpan.FromMinutes(3);

    /// <summary>At start, once the settings are in: did the update started last time go in? (Said once the app is up.)</summary>
    private void CheckLastUpdate(bool restarted)
    {
        _lastUpdate = UpdateRecord.AfterStart(Settings.Current, UpdateService.Current, restarted, UpdateService.InstallerRunning,
                                              DateTime.Now, out _lastUpdateVersion, out _lastUpdateToldBefore);
        if (_lastUpdate == UpdateRecord.Outcome.None) return;
        Settings.SaveNow();
        string v = _lastUpdateVersion is { } wanted ? Releases.Text(wanted) : "";
        Log.Info(_lastUpdate switch
        {
            UpdateRecord.Outcome.Installed => $"Update: version {v} is in",
            UpdateRecord.Outcome.NotInstalled => $"Update: version {v} didn't go in (the installer's log is in {UpdateService.Folder}); it's tried again by itself a day later",
            _ => "Update: its installer is still at work",
        });
    }

    /// <summary>
    /// Windows starting the app, with an update downloaded that may go in by itself: it goes in first, and the app comes
    /// back as Windows starts it once it's in. True when the installer is running (the app closes).
    /// </summary>
    private bool InstallAsWindowsStarts()
    {
        var s = Settings.Current;
        if (!s.CheckForUpdates || !s.InstallUpdatesAutomatically || !UpdateService.Installed) return false;
        if (UpdateService.FindReady() is not { } ready || UpdateRecord.Skipped(s, ready.Version)
            || UpdateRecord.RecentlyFailed(s, ready.Version, DateTime.Now)) return false;
        string? error = UpdateService.RunInstaller(Settings, ready, "auto", "/RELAUNCH=autostart");
        if (error == null) return true;
        Log.Info("Update: as Windows started the app: " + error);
        return false;
    }

    /// <summary>Once the app is up: says what became of the last update, then checks for updates on a timer.</summary>
    private void StartUpdates()
    {
        if (_lastUpdate == UpdateRecord.Outcome.NotInstalled && _lastUpdateVersion is { } failed)
        {
            string v = Releases.Text(failed);
            Updates.ShowProblem($"Version {v} didn't install last time. It's tried again by itself a day later, or you can install it now.");
            if (!_lastUpdateToldBefore)
                Tray?.Notify("Update not installed", $"Version {v} of {AppName} couldn't be installed. It's tried again tomorrow; Settings has more.",
                             () => ShowSettingsPage("UpdatesCard"));
        }
        Updates.Found += (_, u) => Tray?.Notify($"{AppName} {u.VersionText} is available",
                                                "Open Settings to see what's new and install it.", () => ShowSettingsPage("UpdatesCard"));
        Updates.Downloaded += (_, _) => InstallIfQuiet();
        Updates.Changed += (_, _) => TestActions();
        Updates.Start();
        _quietTimer = new DispatcherTimer { Interval = UpdateService.Quick ? TimeSpan.FromSeconds(2) : TimeSpan.FromMinutes(1) };
        _quietTimer.Tick += (_, _) => InstallIfQuiet();
        _quietTimer.Start();
    }

    /// <summary>A downloaded update that may go in by itself goes in now, if this is a quiet moment.</summary>
    private void InstallIfQuiet()
    {
        if (_exiting || !_started) return;
        var s = Settings.Current;
        if (!s.CheckForUpdates || !s.InstallUpdatesAutomatically || !UpdateService.Installed) return;
        if (UpdateService.FindReady() is not { } ready || UpdateRecord.Skipped(s, ready.Version)
            || UpdateRecord.RecentlyFailed(s, ready.Version, DateTime.Now)) return;
        if (UpdateService.TestAction == "exit")
        {
            Log.Info("Test: exiting with an update waiting");
            ExitApp();
            return;
        }
        if (QuietMoment()) InstallUpdate(ready, "auto");
    }

    /// <summary>
    /// A quiet moment for an update: the radio is off and nothing is recording, or about to (a scheduled recording or
    /// the alarm in the next 15 minutes); none of the app's windows is in front (unless it's minimized), and no dialog or
    /// visualizer is open; and the PC has been left alone for a few minutes.
    /// </summary>
    private bool QuietMoment()
    {
        if (Player.State != PlaybackState.Stopped || Recorder.IsRecording || Scheduler.RunningCount > 0) return false;
        var now = DateTime.Now;
        var soon = now.AddMinutes(15);
        if (Scheduler.Schedules.Any(r => RecordingScheduler.NextStart(r, now) is { } start && start <= soon)) return false;
        if (Alarm.NextOccurrence is { } alarm && alarm <= soon) return false;
        foreach (Window w in Windows)
        {
            // (A minimized window isn't in the way, even when Windows still counts it as the one in front)
            if (w.IsActive && w.WindowState != WindowState.Minimized) return false;
            if (w.IsVisible && !ReferenceEquals(w, _mainWindow) && !ReferenceEquals(w, _widget)) return false;
        }
        return Native.IdleTime() >= QuietAfter;
    }

    /// <summary>
    /// Runs a downloaded update's installer ("auto" or "click") and exits; the installer brings the app back as it was
    /// (see installer\ReadyRadio.iss). False when it couldn't be started (the Updates card says why).
    /// </summary>
    private bool InstallUpdate((Version Version, string File) ready, string mode)
    {
        var more = new List<string>();
        if (mode == "auto")
        {
            // The radio comes back as it was: in the notification area, minimized, or showing
            Window? home = IsWidgetMode ? _mainWindow : _widget;
            if (home is not { IsVisible: true }) more.Add("/TRAY=1");
            else if (home.WindowState == WindowState.Minimized) more.Add("/MINIMIZED=1");
        }
        else if (Player.IsActive)
        {
            more.Add("/RESUME=1"); // (still playing what was playing)
        }
        string? error = UpdateService.RunInstaller(Settings, ready, mode, string.Join(' ', more));
        if (error != null)
        {
            Updates.ShowProblem(error);
            if (mode == "auto")
            {
                UpdateRecord.Failed(Settings.Current, ready.Version, DateTime.Now);
                Settings.Save();
            }
            return false;
        }
        _updating = true;
        ExitApp();
        return true;
    }

    /// <summary>
    /// Download and install (the Updates card): downloads it with its progress shown, then installs it with the
    /// installer's progress shown; the app comes back on the Updates card. A copy that isn't installed gets the release page.
    /// </summary>
    public async Task InstallAvailableUpdateAsync()
    {
        if (Updates.Available is not { } u || Updates.IsDownloading) return;
        if (!UpdateService.Installed)
        {
            Shell.Open(u.PageUrl);
            return;
        }
        if (await Updates.DownloadAsync(u) is not { } file) return;
        InstallUpdate((u.Version, file), "click");
    }

    /// <summary>
    /// The app is exiting (not to restart, nor as Windows signs out or shuts down, which would cut the installer off): a
    /// downloaded update that may go in by itself goes in now, with nothing shown, and the app isn't started again.
    /// </summary>
    private void InstallAtExit()
    {
        if (Settings?.Current is not { } s) return;
        if (!s.CheckForUpdates || !s.InstallUpdatesAutomatically || !UpdateService.Installed) return;
        if (UpdateService.FindReady() is not { } ready || UpdateRecord.Skipped(s, ready.Version)
            || UpdateRecord.RecentlyFailed(s, ready.Version, DateTime.Now)) return;
        string? error = UpdateService.RunInstaller(Settings, ready, "exit");
        if (error != null) Log.Info("Update: on exit: " + error);
    }

    /// <summary>Shows a window as the app comes back after an update that went in by itself: without taking the focus.</summary>
    private void ShowQuietly(Window w)
    {
        w.ShowActivated = false;
        if (_comeBackMinimized) w.WindowState = WindowState.Minimized;
        w.Show();
        w.ShowActivated = true;
        if (_comeBackMinimized || w.Topmost) return;
        // Just behind the window in front, so it doesn't cover what's being worked on
        var handle = new WindowInteropHelper(w).Handle;
        var front = Native.GetForegroundWindow();
        if (handle == IntPtr.Zero || front == IntPtr.Zero || front == handle || Native.IsTopmost(front)) return;
        Native.SetWindowPos(handle, front, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    // ------------------------------------------------------------------ test aids (test copies only)

    private void TestActions()
    {
        if (UpdateService.TestAction is not { } action || Updates.IsChecking || _exiting) return;
        if (action == "install" && Updates.Available != null && !_testInstalling)
        {
            _testInstalling = true;
            Dispatcher.BeginInvoke(() => _ = InstallAvailableUpdateAsync());
        }
        else if (action.StartsWith("render:", StringComparison.Ordinal) && !_rendered && Updates.Status.StartsWith("Last checked", StringComparison.Ordinal))
        {
            _rendered = true;
            Dispatcher.BeginInvoke(() => RenderUpdatesCard(action["render:".Length..]));
        }
    }

    /// <summary>Draws Settings' Updates card to a picture (READYRADIO_TEST_ACTION=render:file.png), then hides the window.</summary>
    private async void RenderUpdatesCard(string file)
    {
        ShowSettingsPage("UpdatesCard");
        await Task.Delay(TimeSpan.FromSeconds(3));
        try
        {
            if (Views.SettingsView.Card("UpdatesCard") is not { } card) throw new InvalidOperationException("No Updates card");
            var dpi = VisualTreeHelper.GetDpi(card);
            double w = card.ActualWidth, h = card.ActualHeight;
            var bitmap = new RenderTargetBitmap((int)(w * dpi.DpiScaleX), (int)(h * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            var drawing = new DrawingVisual();
            using (var dc = drawing.RenderOpen())
            {
                // (The window's backdrop isn't part of it: the theme's solid background stands in)
                var back = TryFindResource("SolidBackgroundFillColorBaseBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20));
                dc.DrawRectangle(back, null, new Rect(0, 0, w, h));
                dc.DrawRectangle(new VisualBrush(card), null, new Rect(0, 0, w, h));
            }
            bitmap.Render(drawing);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(file)) png.Save(stream);
            Log.Info("Test: the Updates card was drawn to " + file);
        }
        catch (Exception ex)
        {
            Log.Error("Test: drawing the Updates card failed", ex);
        }
        _mainWindow?.Hide();
    }

    private static class Native
    {
        public const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010;
        private const int GWL_EXSTYLE = -20, WS_EX_TOPMOST = 0x0008;

        [StructLayout(LayoutKind.Sequential)]
        private struct LastInput
        {
            public uint Size;
            public uint Time;
        }

        [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput info);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

        /// <summary>How long since the last key press or mouse move anywhere on the PC.</summary>
        public static TimeSpan IdleTime()
        {
            var info = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
            if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
            return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.Time));
        }

        public static bool IsTopmost(IntPtr hwnd) => ((long)GetWindowLongPtr(hwnd, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0;
    }
}
