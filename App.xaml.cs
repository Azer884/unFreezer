using System;
using System.Threading;
using System.Windows;

namespace UnFreezer;

public partial class App : Application
{
    Mutex? _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _single = new Mutex(true, @"Local\unFreezer.SingleInstance", out bool created);
        if (!created)
        {
            // An elevated restart waits for the old instance to exit.
            bool elevated = Array.IndexOf(e.Args, "--elevated") >= 0;
            bool got = false;
            if (elevated)
            {
                try { got = _single.WaitOne(8000); }
                catch (AbandonedMutexException) { got = true; }
            }
            if (!got)
            {
                MessageBox.Show("unFreezer is already running. Look for it in the system tray.",
                    "unFreezer", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }
        }

        new MainWindow().Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _single?.ReleaseMutex(); } catch { }
        _single?.Dispose();
        base.OnExit(e);
    }
}
