using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MrController;

internal sealed class HidHide : IDisposable
{
    private const uint GetApps = 0x80016000;
    private const uint SetApps = 0x80016004;
    private const uint GetDevices = 0x80016008;
    private const uint SetDevices = 0x8001600C;
    private const uint GetActive = 0x80016010;
    private const uint SetActive = 0x80016014;
    private const uint GetInverse = 0x80016018;
    private readonly SafeFileHandle handle;

    public HidHide()
    {
        handle = CreateFileW(@"\\.\HidHide", 0x80000000, 7, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (!handle.IsInvalid)
            return;
        int code = Marshal.GetLastWin32Error();
        handle.Dispose();
        if (code is 2 or 3)
            throw new InvalidOperationException("Instale o driver HidHide e reinicie se o instalador solicitar.");
        throw new Win32Exception(code, $"Não foi possível abrir o HidHide (Windows {code}).");
    }

    public string[] Apps { get => GetList(GetApps); set => PutList(SetApps, value); }
    public string[] Devices { get => GetList(GetDevices); set => PutList(SetDevices, value); }
    public bool Active { get => ReadFlag(GetActive); set => Request(SetActive, [(byte)(value ? 1 : 0)], null); }
    public bool Inverse => ReadFlag(GetInverse);

    public static string AppPath(string path)
    {
        string root = Path.GetPathRoot(path) ?? throw new InvalidOperationException("Local do executável inválido.");
        var device = new StringBuilder(4096);
        if (root.Length != 3 || QueryDosDeviceW(root[..2], device, device.Capacity) == 0 ||
            !device.ToString().StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Execute o programa de uma unidade local do Windows.");
        return device.ToString().Split('\0')[0] + path[2..];
    }

    private bool ReadFlag(uint code)
    {
        var output = new byte[1];
        if (Request(code, null, output) != 1)
            throw new InvalidOperationException("O HidHide retornou uma configuração inválida.");
        return output[0] != 0;
    }

    private string[] GetList(uint code)
    {
        for (int capacity = 4096; capacity <= 1_048_576; capacity *= 2)
        {
            var output = new byte[capacity];
            if (DeviceIoControl(handle, code, null, 0, output, output.Length, out int count, IntPtr.Zero))
                return Encoding.Unicode.GetString(output, 0, count).Split('\0', StringSplitOptions.RemoveEmptyEntries);
            int error = Marshal.GetLastWin32Error();
            if (error is not (122 or 234 or 111))
                throw new Win32Exception(error);
        }
        throw new InvalidOperationException("A lista de configuração do HidHide é grande demais.");
    }

    private void PutList(uint code, string[] values) =>
        Request(code, Encoding.Unicode.GetBytes(values.Length == 0 ? "\0\0" : string.Join('\0', values) + "\0\0"), null);

    private int Request(uint code, byte[]? input, byte[]? output)
    {
        if (!DeviceIoControl(handle, code, input, input?.Length ?? 0, output, output?.Length ?? 0, out int count, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return count;
    }

    public void Dispose() => handle.Dispose();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string file, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint code, byte[]? input, int inputSize,
        [Out] byte[]? output, int outputSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern uint QueryDosDeviceW(string drive, StringBuilder target, int max);
}
