using System.Windows;

namespace MrController;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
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
            if (args is not ["--inicio"])
                MessageBox.Show("O mrController já está aberto.", "mrController", MessageBoxButton.OK, MessageBoxImage.Information);
            return 0;
        }

        try
        {
            CloakLease.Restore();
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            var window = new MainWindow();
            app.SessionEnding += (_, _) => window.Stop();
            return app.Run(window);
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "mrController", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
        finally { mutex.ReleaseMutex(); }
    }
}
