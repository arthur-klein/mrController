using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace MrController;

internal static class UsbRestart
{
    public static void Request(string instance, Guid token)
    {
        if (TryScheduledRestart(token, out int result))
        {
            CheckResult(result);
            return;
        }

        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        start.ArgumentList.Add("--reiniciar-usb");
        start.ArgumentList.Add(instance);
        start.ArgumentList.Add(token.ToString("N"));
        try
        {
            using var process = Process.Start(start);
            if (process is null || !process.WaitForExit(20_000))
                throw new InvalidOperationException("O Windows não terminou de reconectar a porta USB do controle.");
            CheckResult(process.ExitCode);
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            throw new InvalidOperationException("A autorização do Windows foi cancelada. Ative novamente para evitar a entrada dupla.");
        }
    }

    public static int Run(string instance, Guid token) =>
        UsbPort.Cycle(instance, () => CloakLease.OwnsDevice(token, instance));

    private static bool TryScheduledRestart(Guid token, out int result)
    {
        result = 0;
        using var identity = WindowsIdentity.GetCurrent();
        dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
        scheduler.Connect();
        dynamic task;
        try { task = scheduler.GetFolder(@"\").GetTask("mrController USB " + identity.User!.Value); }
        catch (COMException error) when ((uint)error.HResult == 0x80070002)
        {
            return false;
        }

        using var pipe = new NamedPipeServerStream("mrController.Usb." + token.ToString("N"),
            PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        task.Run(token.ToString("N"));
        try
        {
            pipe.WaitForConnectionAsync(deadline.Token).GetAwaiter().GetResult();
            var data = new byte[4];
            pipe.ReadExactlyAsync(data, deadline.Token).AsTask().GetAwaiter().GetResult();
            result = BitConverter.ToInt32(data);
            return true;
        }
        catch (Exception error) when (error is OperationCanceledException or System.IO.IOException)
        {
            throw new InvalidOperationException("O auxiliar USB do mrController não respondeu. Confira a instalação.");
        }
    }

    private static void CheckResult(int result)
    {
        if (result != 0)
            throw new InvalidOperationException(
                $"Falha ao reconectar a porta USB do controle (código {result}). Verifique a conexão e tente novamente.");
    }
}
