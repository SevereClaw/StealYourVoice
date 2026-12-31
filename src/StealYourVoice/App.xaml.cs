using System;
using System.Threading;
using System.Windows;

namespace StealYourVoice;

public partial class App : Application
{
    private Mutex? _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // build check: draw the drop zones into a picture and quit
        int ri = Array.IndexOf(e.Args, "--render-zones");
        if (ri >= 0 && ri + 1 < e.Args.Length)
        {
            try
            {
                var counts = new System.Collections.Generic.Dictionary<string, int>
                    { ["tl"] = 2, ["br"] = 1, ["top"] = 3, ["left"] = 0 };
                DockZones.RenderPreview(e.Args[ri + 1], 1920, 1040, "bl", counts);
            }
            catch (Exception ex) { System.IO.File.WriteAllText(e.Args[ri + 1] + ".err", ex.ToString()); }
            Shutdown();
            return;
        }

        // build check: the tray menu as a picture
        int ti = Array.IndexOf(e.Args, "--render-tray");
        if (ti >= 0 && ti + 1 < e.Args.Length)
        {
            try { TrayMenu.RenderPreview(e.Args[ti + 1]); }
            catch (Exception ex) { System.IO.File.WriteAllText(e.Args[ti + 1] + ".err", ex.ToString()); }
            Shutdown();
            return;
        }

        int di = Array.IndexOf(e.Args, "--selftest-denoise");
        if (di >= 0 && di + 1 < e.Args.Length)
        {
            string report;
            try { report = Audio.Denoiser.SelfTest(); }
            catch (Exception ex) { report = "FAIL: " + ex; }
            System.IO.File.WriteAllText(e.Args[di + 1], report);
            Shutdown();
            return;
        }

        // build check: every tab of the panel as a picture
        int pi = Array.IndexOf(e.Args, "--render-panel");
        if (pi >= 0 && pi + 1 < e.Args.Length)
        {
            var dir = e.Args[pi + 1];
            Settings.ReadOnly = true;
            try
            {
                var panel = new MainWindow();
                panel.Show();
                var wait = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                wait.Tick += (_, _) =>
                {
                    wait.Stop();
                    try { panel.RenderPages(dir); }
                    catch (Exception ex) { System.IO.File.WriteAllText(dir + ".err", ex.ToString()); }
                    Shutdown();
                };
                wait.Start();
            }
            catch (Exception ex) { System.IO.File.WriteAllText(dir + ".err", ex.ToString()); Shutdown(); }
            return;
        }

        bool updated = Array.IndexOf(e.Args, "--updated") >= 0;
        HookCrashes();
        Log.Info($"запуск v{Updater.Current.ToString(3)}{(updated ? " (после обновления)" : "")}, Windows {Environment.OSVersion.Version}");

        _single = new Mutex(true, "StealYourVoice.SingleInstance", out bool created);
        if (!created && updated)
        {
            // the old version is still shutting down — wait for it to release the mutex
            try { created = _single.WaitOne(TimeSpan.FromSeconds(15)); }
            catch (AbandonedMutexException) { created = true; }
        }
        if (updated) Updater.CleanupOld();

        if (!created)
        {
            MessageBox.Show("Steal Your Voice уже запущен — ищи его в трее.", "Steal Your Voice");
            Shutdown();
            return;
        }

        var w = new MainWindow();
        MainWindow = w;
        bool minimized = false;
        foreach (var a in e.Args)
            if (a == "--tray") minimized = true;
        if (!minimized) w.Show();
    }

    private readonly System.Collections.Generic.Queue<DateTime> _recentErrors = new();

    /// <summary>Every unhandled error goes to log.txt. UI errors are survived unless they repeat in a loop.</summary>
    private void HookCrashes()
    {
        DispatcherUnhandledException += (_, ev) =>
        {
            Log.Error("ошибка в интерфейсе", ev.Exception);
            var now = DateTime.Now;
            _recentErrors.Enqueue(now);
            while (_recentErrors.Count > 0 && now - _recentErrors.Peek() > TimeSpan.FromSeconds(10)) _recentErrors.Dequeue();
            if (_recentErrors.Count <= 3)
            {
                ev.Handled = true; // keep the panel (and the mic chain) alive
                return;
            }
            Log.Warn("ошибки повторяются — программа закрывается");
            try
            {
                MessageBox.Show("Steal Your Voice упал из-за повторяющейся ошибки.\n\nПодробности записаны в журнал:\n" + Log.FilePath,
                    "Steal Your Voice", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch { /* ignore */ }
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ev) =>
            Log.Error(ev.IsTerminating ? "критическая ошибка, программа закрывается" : "ошибка в фоновом потоке", ev.ExceptionObject as Exception);
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, ev) =>
        {
            Log.Error("ошибка в фоновой задаче", ev.Exception);
            ev.SetObserved();
        };
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Info($"выход (код {e.ApplicationExitCode})");
        try { _single?.ReleaseMutex(); } catch { /* ignore */ }
        base.OnExit(e);
    }
}
