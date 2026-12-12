using System.Windows;
using System.Windows.Threading;

namespace MrController;

internal static class Program
{
    private const string ShowEvent = @"Local\mrController.Show";
    private const string ExitEvent = @"Local\mrController.Exit";

    private static bool Signal(string name)
    {
        if (!EventWaitHandle.TryOpenExisting(name, out var signal))
            return false;
        using (signal)
            return signal.Set();
    }

    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--sair"])
            return Signal(ExitEvent) ? 0 : 1;

        if (args is ["--ativar-inicio"] or ["--desativar-inicio"])
        {
            try { Startup.SetEnabled(args[0] == "--ativar-inicio"); return 0; }
            catch { return 1; }
        }
        if (args is ["--reiniciar-usb", var instance, var rawToken] &&
            Guid.TryParseExact(rawToken, "N", out Guid usbToken))
            return UsbRestart.Run(instance, usbToken);
        if (args is ["--vigiar", var pid, var time, var token] &&
            int.TryParse(pid, out int processId) && long.TryParse(time, out long startTime) &&
            Guid.TryParseExact(token, "N", out Guid leaseToken))
        {
            try { CloakLease.Watch(processId, startTime, leaseToken); return 0; }
            catch { return 1; }
        }
        if (args is ["--restaurar"])
        {
            try { CloakLease.Recover(); return 0; }
            catch { return 1; }
        }

        using var mutex = CloakLease.CreateMutex();
        if (!CloakLease.Acquire(mutex, args is ["--inicio"] ? 4000 : 0))
        {
            if (args is not ["--inicio"] && !Signal(ShowEvent))
                MessageBox.Show("O mrController já está aberto.", "mrController", MessageBoxButton.OK, MessageBoxImage.Information);
            return 0;
        }

        try
        {
            CloakLease.Restore();
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            var window = new MainWindow();
            app.SessionEnding += (_, _) => window.Stop();
            using var show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEvent);
            using var exit = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEvent);
            RegisteredWaitHandle showWait = Watch(show, app.Dispatcher, window.RestoreWindow);
            RegisteredWaitHandle exitWait = Watch(exit, app.Dispatcher, window.Exit);
            try { return app.Run(window); }
            finally
            {
                showWait.Unregister(null);
                exitWait.Unregister(null);
            }
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "mrController", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
        finally { mutex.ReleaseMutex(); }
    }

    private static RegisteredWaitHandle Watch(EventWaitHandle signal, Dispatcher dispatcher, Action callback) =>
        ThreadPool.RegisterWaitForSingleObject(signal, (_, _) =>
        {
            if (!dispatcher.HasShutdownStarted)
                dispatcher.BeginInvoke(callback);
        }, null, Timeout.Infinite, executeOnlyOnce: false);
}
