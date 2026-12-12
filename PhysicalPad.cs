using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace MrController;

[StructLayout(LayoutKind.Sequential)]
internal record struct PadReport(ushort Buttons, byte LeftTrigger, byte RightTrigger,
    short LeftX, short LeftY, short RightX, short RightY)
{
    public readonly PadReport Scale(int leftLimit, int rightLimit) => this with
    {
        LeftTrigger = ScaleTrigger(LeftTrigger, leftLimit),
        RightTrigger = ScaleTrigger(RightTrigger, rightLimit)
    };

    public static byte ScaleTrigger(byte original, int max) =>
        (byte)Math.Min(255, (original * 255 + max / 2) / max);
}

internal static class PhysicalPad
{
    private const ushort Vendor = 0x2DC8;
    private const ushort Product = 0x3106;
    private const string UsbStem = @"USB\VID_2DC8&PID_3106";
    private const string HidStem = @"HID\VID_2DC8&PID_3106";
    private const uint BufferSmall = 0x1A;
    private static readonly DevPropKey StackKey = new(new Guid("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), 14);

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputState
    {
        public uint Packet;
        public PadReport Gamepad;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedCaps
    {
        public byte Type, Subtype;
        public ushort Flags;
        public PadReport Gamepad;
        public uint MotorSpeeds;
        public ushort VendorId, ProductId, Version;
        public uint Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct DevPropKey(Guid Format, uint Property);

    public static int Find()
    {
        for (int i = 0; i < 4; i++)
            if (IsPhysical(i))
                return i;
        return -1;
    }

    public static bool IsPhysical(int index) =>
        XInputGetCapabilitiesEx(1, index, 0, out var caps) == 0 &&
        caps.VendorId == Vendor && caps.ProductId == Product;

    public static bool Read(int index, out PadReport report)
    {
        uint result = XInputGetStateEx(index, out var state);
        report = state.Gamepad;
        return result == 0;
    }

    public static void Vibrate(int index, int speeds) =>
        XInputSetState(index, ref speeds);

    public static string[] GetCloakPaths()
    {
        var ids = DeviceIds();
        var bases = ids.Where(id => id.StartsWith(UsbStem + @"\", StringComparison.OrdinalIgnoreCase)).ToArray();
        var hid = ids.Where(id => id.StartsWith(HidStem + "&IG_", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (bases.Length != 1 || hid.Length == 0)
            throw new InvalidOperationException("Conecte apenas um 8BitDo deste modelo em modo XInput.");

        var required = bases.Concat(hid).ToArray();
        foreach (string path in required)
        {
            if (!StackHasHidHide(path))
                throw new InvalidOperationException(
                    "O HidHide ainda não está no dispositivo. Reconecte o cabo ou receptor USB. Se continuar, reinicie o Windows.");
        }
        var interfaces = ids.Where(id => id.StartsWith(UsbStem + "&IG_", StringComparison.OrdinalIgnoreCase))
            .Where(StackHasHidHide);
        return [.. required, .. interfaces];
    }

    private static string[] DeviceIds()
    {
        const uint present = 0x100;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            uint result = CM_Get_Device_ID_List_SizeW(out uint chars, null, present);
            if (result != 0)
                throw new Win32Exception($"Falha ao enumerar controles ({result:X}).");
            var data = new char[chars];
            result = CM_Get_Device_ID_ListW(null, data, chars, present);
            if (result == 0)
                return new string(data).Split('\0', StringSplitOptions.RemoveEmptyEntries);
            if (result != BufferSmall)
                break;
        }
        throw new InvalidOperationException("O Windows não conseguiu listar os dispositivos.");
    }

    private static bool StackHasHidHide(string path)
    {
        if (CM_Locate_DevNodeW(out uint node, path, 0) != 0)
            return false;
        var key = StackKey;
        uint bytes = 0;
        if (CM_Get_DevNode_PropertyW(node, ref key, out _, null, ref bytes, 0) != BufferSmall || bytes == 0)
            return false;
        var data = new byte[bytes];
        return CM_Get_DevNode_PropertyW(node, ref key, out _, data, ref bytes, 0) == 0 &&
            Encoding.Unicode.GetString(data, 0, (int)bytes)
                .Split('\0').Contains(@"\Driver\HidHide", StringComparer.OrdinalIgnoreCase);
    }

    // The XInput 1.4 extended state includes Guide. Extended capabilities identify the physical pad by VID/PID.
    [DllImport("xinput1_4.dll", EntryPoint = "#100", ExactSpelling = true)]
    private static extern uint XInputGetStateEx(int index, out XInputState state);

    [DllImport("xinput1_4.dll", EntryPoint = "#108", ExactSpelling = true)]
    private static extern uint XInputGetCapabilitiesEx(int reserved, int index, int flags, out ExtendedCaps caps);

    [DllImport("xinput1_4.dll", ExactSpelling = true)]
    private static extern uint XInputSetState(int index, ref int speeds);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_ID_List_SizeW(out uint length, string? filter, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_ID_ListW(string? filter, [Out] char[] buffer, uint length, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Locate_DevNodeW(out uint node, string instanceId, uint flags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern uint CM_Get_DevNode_PropertyW(uint node, ref DevPropKey key, out uint propertyType,
        [Out] byte[]? buffer, ref uint length, uint flags);
}
