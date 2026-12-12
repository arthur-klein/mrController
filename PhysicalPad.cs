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

    public static (ushort Vendor, ushort Product) Identify(int index) =>
        XInputGetCapabilitiesEx(1, index, 0, out var caps) == 0 ? (caps.VendorId, caps.ProductId) : default;

    public static bool IsPresent(string path) => CM_Locate_DevNodeW(out _, path, 0) == 0;

    public static bool Read(int index, out PadReport report)
    {
        uint result = XInputGetStateEx(index, out var state);
        report = state.Gamepad;
        return result == 0;
    }

    public static void Vibrate(int index, int speeds) =>
        XInputSetState(index, ref speeds);

    public static string[] GetCloakPaths(ushort vendor, ushort product)
    {
        string usbStem = $@"USB\VID_{vendor:X4}&PID_{product:X4}";
        string hidStem = $@"HID\VID_{vendor:X4}&PID_{product:X4}";
        var ids = DeviceIds();
        var bases = ids.Where(id => id.StartsWith(usbStem + @"\", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (bases.Length != 1 || !IsRealUsbDevice(bases[0]))
            return [];

        var interfaces = ids.Where(id => (id.StartsWith(usbStem + "&IG_", StringComparison.OrdinalIgnoreCase) ||
            id.StartsWith(hidStem + "&IG_", StringComparison.OrdinalIgnoreCase)) && IsPnpDescendant(id, bases[0]));
        return [.. bases, .. interfaces];
    }

    public static string? HidInstance(string? path)
    {
        if (path is null || !path.StartsWith(@"\\?\HID#", StringComparison.OrdinalIgnoreCase))
            return null;
        var parts = path[4..].Split('#');
        if (parts.Length != 4 || !parts[3].StartsWith('{'))
            return null;
        string id = string.Join('\\', parts.Take(3));
        return CM_Locate_DevNodeW(out _, id, 0) == 0 ? id : null;
    }

    public static string[] PathsForHid(string id)
    {
        var paths = new List<string> { id };
        string parent = id;
        bool physicalBus = false;
        bool xinput = id.Contains("&IG_", StringComparison.OrdinalIgnoreCase);
        string hardware = id.Split('\\')[1].Split("&IG_", StringSplitOptions.None)[0];
        for (int depth = 0; depth < 10 && FindParent(parent) is { } next; depth++)
        {
            parent = next;
            if (parent.StartsWith(@"ROOT\SYSTEM\", StringComparison.OrdinalIgnoreCase) ||
                parent.Contains("VIGEM", StringComparison.OrdinalIgnoreCase))
                return [];
            if (parent.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase) ||
                parent.StartsWith("BTH", StringComparison.OrdinalIgnoreCase))
                physicalBus = true;
            if (xinput &&
                (parent.StartsWith(@"BTHENUM\", StringComparison.OrdinalIgnoreCase) ||
                 parent.StartsWith(@"BTHLEDEVICE\", StringComparison.OrdinalIgnoreCase) ||
                 (parent.StartsWith($@"USB\{hardware}\", StringComparison.OrdinalIgnoreCase) &&
                  IsRealUsbDevice(parent))) &&
                StackHasHidHide(parent))
                paths.Add(parent);
        }
        if (!physicalBus)
            return [];
        int usb = paths.FindIndex(path => path.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase));
        if (usb > 0)
            (paths[0], paths[usb]) = (paths[usb], paths[0]);
        return [.. paths];
    }

    private static bool IsRealUsbDevice(string id) =>
        FindParent(id)?.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsPnpDescendant(string id, string ancestor)
    {
        for (int depth = 0; depth < 5 && FindParent(id) is { } parent; depth++)
        {
            if (StringComparer.OrdinalIgnoreCase.Equals(parent, ancestor))
                return true;
            id = parent;
        }
        return false;
    }

    private static string? FindParent(string id)
    {
        if (CM_Locate_DevNodeW(out uint node, id, 0) != 0 || CM_Get_Parent(out uint parent, node, 0) != 0)
            return null;
        var data = new char[200];
        return CM_Get_Device_IDW(parent, data, (uint)data.Length, 0) == 0 ? new string(data).TrimEnd('\0') : null;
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

    public static bool StackHasHidHide(string path)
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

    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern uint CM_Get_Parent(out uint parent, uint node, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_IDW(uint node, [Out] char[] buffer, uint length, uint flags);
}
