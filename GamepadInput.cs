using System.Runtime.InteropServices;

namespace MrController;

internal sealed record ControllerEntry(string Id, string Name);

internal sealed record ControllerCandidate(ControllerEntry Entry, Func<GamepadInput?> Open);

internal abstract class GamepadInput : IDisposable
{
    public abstract string Name { get; }
    public abstract string CalibrationKey { get; }
    public abstract string[] Paths { get; }
    public string Id => Paths[0];
    public virtual bool RestartReceiver => false;
    public abstract bool Read(out PadReport report);
    public abstract void Vibrate(int speeds);
    public virtual void Dispose() { }

    public static ControllerCandidate[] List(SdlGamepads sdl)
    {
        var native = ListNative();
        var nativeIds = native.Select(pad => pad.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = native.Select(pad =>
            new ControllerCandidate(new ControllerEntry(pad.Id, pad.Name), () => pad));
        return [.. candidates, .. sdl.List().Where(pad => !nativeIds.Contains(pad.Entry.Id))];
    }

    public static GamepadInput[] ListNative()
    {
        var slots = Enumerable.Range(0, 4).Select(index => (Index: index, Model: PhysicalPad.Identify(index)))
            .Where(slot => slot.Model.Vendor != 0 && slot.Model.Product != 0)
            .GroupBy(slot => slot.Model);
        var devices = new List<GamepadInput>();
        foreach (var group in slots)
        {
            // A model ID alone cannot tell which of two identical controllers owns a slot.
            // Leave those to the HID backend, where an instance path supplies the identity.
            if (group.Count() != 1)
                continue;
            int index = group.Single().Index;
            var (vendor, product) = group.Key;
            var paths = PhysicalPad.GetCloakPaths(vendor, product);
            if (paths.Length > 0 && PhysicalPad.Read(index, out _))
                devices.Add(new NativePad(index, vendor, product, paths));
        }
        return [.. devices];
    }

    private sealed class NativePad(int index, ushort vendor, ushort product, string[] paths) : GamepadInput
    {
        private long nextPresenceCheck;
        public override bool RestartReceiver => vendor == 0x2DC8 && product == 0x3106;
        public override string Name => $"Controle XInput · {vendor:X4}:{product:X4}";
        public override string CalibrationKey => $"{vendor:X4}:{product:X4}";
        public override string[] Paths => paths;
        public override bool Read(out PadReport report)
        {
            bool ok = PhysicalPad.Read(index, out report);
            if (!ok || PhysicalPad.Identify(index) != (vendor, product))
                return false;
            long now = Environment.TickCount64;
            if (now < nextPresenceCheck)
                return true;
            nextPresenceCheck = now + 150;
            return PhysicalPad.IsPresent(paths[0]);
        }

        public override void Vibrate(int speeds)
        {
            if (PhysicalPad.Identify(index) == (vendor, product))
                PhysicalPad.Vibrate(index, speeds);
        }
    }
}

internal sealed class SdlGamepads : IDisposable
{
    private const uint GamepadSubsystem = 0x2000;
    private bool initialized;
    private bool tried;

    public ControllerCandidate[] List()
    {
        if (!tried)
        {
            tried = true;
            try
            {
                SDL_SetHint("SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS", "1");
                SDL_SetHint("SDL_JOYSTICK_RAWINPUT", "0");
                SDL_SetHint("SDL_JOYSTICK_WGI", "0");
                // The native reader handles XInput. Let SDL fall back to paths it can identify individually.
                SDL_SetHint("SDL_XINPUT_ENABLED", "0");
                initialized = SDL_InitSubSystem(GamepadSubsystem);
                if (initialized)
                    SDL_SetGamepadEventsEnabled(false);
            }
            catch (DllNotFoundException) { }
        }
        if (!initialized)
            return [];

        SDL_UpdateGamepads();
        IntPtr devices = SDL_GetGamepads(out int count);
        if (devices == IntPtr.Zero)
            return [];
        var candidates = new List<ControllerCandidate>();
        try
        {
            for (int i = 0; i < count; i++)
            {
                uint id = unchecked((uint)Marshal.ReadInt32(devices, i * sizeof(uint)));
                string? path = PhysicalPad.HidInstance(Utf8(SDL_GetGamepadPathForID(id)));
                if (path is null)
                    continue;
                string[] paths = PhysicalPad.PathsForHid(path);
                if (paths.Length == 0)
                    continue;
                string name = Utf8(SDL_GetGamepadNameForID(id)) ?? "Controle HID";
                var key = $"{SDL_GetGamepadVendorForID(id):X4}:{SDL_GetGamepadProductForID(id):X4}";
                if (key == "0000:0000")
                    key += ":" + name;
                if (!candidates.Any(candidate => StringComparer.OrdinalIgnoreCase.Equals(candidate.Entry.Id, paths[0])))
                    candidates.Add(new ControllerCandidate(new ControllerEntry(paths[0], name), () =>
                    {
                        IntPtr pad = SDL_OpenGamepad(id);
                        return pad == IntPtr.Zero ? null : new SdlPad(pad, name, key, paths);
                    }));
            }
        }
        finally { SDL_free(devices); }
        return [.. candidates];
    }

    public void Dispose()
    {
        if (initialized)
            SDL_QuitSubSystem(GamepadSubsystem);
    }

    private static string? Utf8(IntPtr value) => Marshal.PtrToStringUTF8(value);

    private sealed class SdlPad(IntPtr pad, string name, string key, string[] paths) : GamepadInput
    {
        // SDL standard gamepad order through D-pad right, excluding auxiliary buttons.
        private static readonly ushort[] Buttons =
            [4096, 8192, 16384, 32768, 32, 1024, 16, 64, 128, 256, 512, 1, 2, 4, 8];
        private int motorSpeeds;
        private long rumbleDeadline;

        public override string Name => name;
        public override string CalibrationKey => key;
        public override string[] Paths => paths;

        public override bool Read(out PadReport report)
        {
            SDL_UpdateGamepads();
            report = default;
            if (!SDL_GamepadConnected(pad))
                return false;
            ushort buttons = 0;
            for (int i = 0; i < Buttons.Length; i++)
                if (SDL_GetGamepadButton(pad, i))
                    buttons |= Buttons[i];
            report = new PadReport(buttons, Trigger(SDL_GetGamepadAxis(pad, 4)), Trigger(SDL_GetGamepadAxis(pad, 5)),
                SDL_GetGamepadAxis(pad, 0), Invert(SDL_GetGamepadAxis(pad, 1)),
                SDL_GetGamepadAxis(pad, 2), Invert(SDL_GetGamepadAxis(pad, 3)));
            if (motorSpeeds != 0 && Environment.TickCount64 >= rumbleDeadline)
                Vibrate(motorSpeeds);
            return true;
        }

        internal static byte Trigger(short value) => (byte)((Math.Max(0, (int)value) * 255 + 16383) / 32767);
        internal static short Invert(short value) => value switch
        {
            short.MinValue => short.MaxValue,
            short.MaxValue => short.MinValue,
            _ => (short)-value
        };

        public override void Vibrate(int speeds)
        {
            motorSpeeds = speeds;
            rumbleDeadline = Environment.TickCount64 + 500;
            SDL_RumbleGamepad(pad, (ushort)speeds, (ushort)(speeds >> 16), 750);
        }

        public override void Dispose() => SDL_CloseGamepad(pad);
    }

    private const string Library = "SDL3.dll";
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SDL_InitSubSystem(uint flags);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void SDL_QuitSubSystem(uint flags);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SDL_SetHint([MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void SDL_SetGamepadEventsEnabled([MarshalAs(UnmanagedType.I1)] bool enabled);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void SDL_UpdateGamepads();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr SDL_GetGamepads(out int count);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void SDL_free(IntPtr buffer);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr SDL_GetGamepadPathForID(uint id);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr SDL_OpenGamepad(uint id);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void SDL_CloseGamepad(IntPtr gamepad);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr SDL_GetGamepadNameForID(uint id);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern ushort SDL_GetGamepadVendorForID(uint id);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern ushort SDL_GetGamepadProductForID(uint id);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SDL_GamepadConnected(IntPtr gamepad);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern short SDL_GetGamepadAxis(IntPtr gamepad, int axis);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SDL_GetGamepadButton(IntPtr gamepad, int button);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SDL_RumbleGamepad(IntPtr gamepad, ushort low, ushort high, uint duration);
}
