using System.Windows;
using WidgetMaster.Components.PcStats;

namespace WidgetMaster;

public partial class App : Application
{
    // Checked by the installer so it can wait for the widget to close during an update.
    const string MutexName = "WidgetMasterMutex";
    static Mutex? _mutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        var args = e.Args;
        string? Arg(string name, int offset = 1)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + offset < args.Length ? args[i + offset] : null;
        }

        // ---- Background / elevated modes (no UI) ----
        if (args.Contains("--sensors"))
        {
            var dir = Arg("--sensors") ?? System.IO.Path.GetDirectoryName(TempSources.HelperDataFile)!;
            new Thread(() => SensorHelper.RunHelper(dir)) { IsBackground = false }.Start();
            return;   // ShutdownMode is explicit: the process lives while the helper thread runs
        }
        if (args.Contains("--install-sensors"))
        {
            int code = SensorHelper.Install(Arg("--install-sensors") ?? Environment.UserName, Arg("--install-sensors", 2) ?? "");
            Shutdown(code);
            return;
        }
        if (args.Contains("--selftest-sensors"))
        {
            SensorHelper.SelfTest(Arg("--selftest-sensors") ?? "selftest.txt");
            Shutdown();
            return;
        }
        if (args.Contains("--uninstall-sensors"))
        {
            Shutdown(SensorHelper.Uninstall());
            return;
        }

        // ---- The widget ----
        var snapshot = Arg("--snapshot");
        var snapshotSettings = Arg("--snapshot-settings");
        if (snapshot is null && snapshotSettings is null && Settings.TestFolder is null)
        {
            _mutex = new Mutex(true, MutexName, out bool isNew);
            if (!isNew)
            {
                // Already running: launching it again (Start menu, shortcut) opens Settings in that instance.
                try
                {
                    AllowSetForegroundWindow(-1);
                    using var ev = EventWaitHandle.OpenExisting(ShowSettingsEvent);
                    ev.Set();
                }
                catch { }
                Shutdown();
                return;
            }
        }

        base.OnStartup(e);
        var main = new MainWindow { SnapshotPath = snapshot, SnapshotSettingsPath = snapshotSettings };
        main.Closed += (_, _) => Shutdown();
        main.Show();

        if (_mutex != null)
        {
            var ev = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSettingsEvent);
            new Thread(() =>
            {
                while (ev.WaitOne())
                    Dispatcher.Invoke(() => main.OpenSettings(null));
            }) { IsBackground = true }.Start();
        }
    }

    const string ShowSettingsEvent = "WidgetMasterShowSettings";

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(int processId);

    protected override void OnExit(ExitEventArgs e)
    {
        try { _mutex?.ReleaseMutex(); } catch { }
        base.OnExit(e);
    }
}
