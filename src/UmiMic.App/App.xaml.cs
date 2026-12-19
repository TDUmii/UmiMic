using System.Windows;
using System.Threading;

namespace UmiMic.App;

public partial class App : Application
{
    private Mutex? _instance;
    private EventWaitHandle? _show;
    private RegisteredWaitHandle? _wait;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--apply-update", var parent] && int.TryParse(parent, out int parentId))
        {
            UpdateInstaller.Apply(parentId);
            Shutdown();
            return;
        }
        _instance = new Mutex(true, @"Local\UmiMic.app.1", out var primary);
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\UmiMic.open.1");
        if (!primary)
        {
            _show.Set();
            _instance.Dispose();
            _instance = null;
            Shutdown();
            return;
        }
        var window = new MainWindow();
        MainWindow = window;
        _wait = ThreadPool.RegisterWaitForSingleObject(_show, (_,_) =>
        {
            if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(window.BringBack);
        }, null, Timeout.Infinite, false);
        window.Show();
        if (e.Args is ["--updated", var updateId]) _ = UpdateInstaller.Confirm(updateId);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _wait?.Unregister(null);
        _show?.Dispose();
        _instance?.ReleaseMutex();
        _instance?.Dispose();
        base.OnExit(e);
    }
}
