using System.Windows;

namespace CBConditions;

public partial class App : Application
{
    // Also checked by the installer, so it can wait for the widget to close during an update.
    const string MutexName = "CBConditionsWidgetMutex";
    static Mutex? _mutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        int snap = Array.IndexOf(e.Args, "--snapshot");
        string? snapshotPath = snap >= 0 && snap + 1 < e.Args.Length ? e.Args[snap + 1] : null;

        if (snapshotPath is null)
        {
            _mutex = new Mutex(true, MutexName, out bool isNew);
            if (!isNew)
            {
                // Already running: nothing to do.
                Shutdown();
                return;
            }
        }

        base.OnStartup(e);
        new MainWindow { SnapshotPath = snapshotPath }.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _mutex?.ReleaseMutex(); } catch { }
        base.OnExit(e);
    }
}
