using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MrController
{
    internal static class UsbPort
    {
        private const uint GetConnectionInfo = 0x220448;
        private const uint CyclePort = 0x220444;
        private const string XboxUsbPrefix = @"USB\VID_2DC8&PID_3106\";
        private static readonly Guid HubInterface = new Guid("f18a0e88-c30c-11d0-8815-00a0c906bed8");
        private static readonly Guid DeviceProperties = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0");

        public static int Cycle(string instance, Func<bool> isCurrent)
        {
            try
            {
                if (!instance.StartsWith(XboxUsbPrefix, StringComparison.OrdinalIgnoreCase) ||
                    !isCurrent())
                    return 13;

                uint node, parent;
                if (CM_Locate_DevNodeW(out node, instance, 0) != 0 ||
                    CM_Get_Parent(out parent, node, 0) != 0)
                    return 1167;

                // DEVPKEY_Device_Address is the downstream port number for a child on a USB hub.
                var key = new DevPropKey(DeviceProperties, 30);
                var address = new byte[4];
                uint bytes = 4, type;
                if (CM_Get_DevNode_PropertyW(node, ref key, out type, address, ref bytes, 0) != 0 || type != 7)
                    return 1167;
                uint port = BitConverter.ToUInt32(address, 0);
                string hub = GetHubInterface(parent);
                if (port == 0 || hub.Length == 0)
                    return 1167;

                using (SafeFileHandle handle = CreateFileW(hub, 0x40000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
                {
                    if (handle.IsInvalid)
                        return Marshal.GetLastWin32Error();

                    int count;
                    var info = new byte[4096];
                    BitConverter.GetBytes(port).CopyTo(info, 0);
                    // Validate the port again through the hub to avoid cycling the wrong device.
                    if (!DeviceIoControl(handle, GetConnectionInfo, info, info.Length, info, info.Length, out count, IntPtr.Zero))
                        return Marshal.GetLastWin32Error();
                    // USB_NODE_CONNECTION_INFORMATION_EX is packed to one byte in usbioctl.h.
                    if (count < 35 || BitConverter.ToUInt16(info, 12) != 0x2DC8 ||
                        BitConverter.ToUInt16(info, 14) != 0x3106 || info[24] != 0 ||
                        BitConverter.ToUInt32(info, 31) != 1 ||
                        !isCurrent())
                        return 1167;

                    // Cycle one downstream port. This invalidates the handles already open in other processes.
                    var cycle = new byte[8];
                    BitConverter.GetBytes(port).CopyTo(cycle, 0);
                    if (!DeviceIoControl(handle, CyclePort, cycle, cycle.Length, cycle, cycle.Length, out count, IntPtr.Zero))
                        return Marshal.GetLastWin32Error();
                    return BitConverter.ToInt32(cycle, 4);
                }
            }
            catch { return 1; }
        }

        private static string GetHubInterface(uint node)
        {
            var id = new char[200];
            if (CM_Get_Device_IDW(node, id, (uint)id.Length, 0) != 0)
                return "";
            string instance = new string(id).TrimEnd('\0');
            Guid hub = HubInterface;
            uint length;
            if (CM_Get_Device_Interface_List_SizeW(out length, ref hub, instance, 0) != 0 || length <= 1)
                return "";
            var paths = new char[length];
            if (CM_Get_Device_Interface_ListW(ref hub, instance, paths, length, 0) != 0)
                return "";
            var present = new string(paths).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
            return present.Length == 1 ? present[0] : "";
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DevPropKey
        {
            public Guid Format;
            public uint Property;

            public DevPropKey(Guid format, uint property)
            {
                Format = format;
                Property = property;
            }
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint CM_Locate_DevNodeW(out uint node, string instanceId, uint flags);

        [DllImport("cfgmgr32.dll", ExactSpelling = true)]
        private static extern uint CM_Get_Parent(out uint parent, uint node, uint flags);

        [DllImport("cfgmgr32.dll", ExactSpelling = true)]
        private static extern uint CM_Get_DevNode_PropertyW(uint node, ref DevPropKey key, out uint propertyType,
            [Out] byte[] buffer, ref uint length, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint CM_Get_Device_IDW(uint node, [Out] char[] buffer, uint length, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint CM_Get_Device_Interface_List_SizeW(out uint length, ref Guid classGuid, string instance, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint CM_Get_Device_Interface_ListW(ref Guid classGuid, string instance, [Out] char[] buffer,
            uint length, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        private static extern SafeFileHandle CreateFileW(string file, uint access, uint share, IntPtr security,
            uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeviceIoControl(SafeFileHandle file, uint code, byte[] input, int inputSize,
            [Out] byte[] output, int outputSize, out int returned, IntPtr overlapped);
    }
}
