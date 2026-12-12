using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace MrController;

internal sealed record TriggerLimits(int Left = 255, int Right = 255);

internal sealed record Settings(int LeftLimit = 255, int RightLimit = 255, bool Enabled = false,
    bool KeepInTray = true, Dictionary<string, TriggerLimits>? OtherControllers = null, string? SelectedController = null)
{
    internal const string OriginalController = "2DC8:3106";

    public TriggerLimits For(string? controller)
    {
        if (controller is null or OriginalController)
            return new TriggerLimits(LeftLimit, RightLimit);
        return OtherControllers?.TryGetValue(controller, out var limits) == true && limits is not null
            ? new TriggerLimits(Math.Clamp(limits.Left, 1, 255), Math.Clamp(limits.Right, 1, 255))
            : new TriggerLimits();
    }

    public Settings ChangeLimits(string? controller, TriggerLimits limits)
    {
        if (controller is null or OriginalController)
            return this with { LeftLimit = limits.Left, RightLimit = limits.Right };
        var updated = OtherControllers is null ? new Dictionary<string, TriggerLimits>() : new(OtherControllers);
        updated[controller] = limits;
        return this with { OtherControllers = updated };
    }

    public static Settings Load()
    {
        try
        {
            var settings = LocalState.Read<Settings>("ajustes.json") ?? new Settings();
            return settings with { LeftLimit = Math.Clamp(settings.LeftLimit, 1, 255),
                RightLimit = Math.Clamp(settings.RightLimit, 1, 255) };
        }
        catch (IOException) { return new Settings(); }
        catch (JsonException) { return new Settings(); }
    }
}

internal static class LocalState
{
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CorrigeGatilhos");

    public static T? Read<T>(string name)
    {
        string file = Path.Combine(Folder, name);
        return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(file)) : default;
    }

    public static void Write<T>(string name, T value)
    {
        Directory.CreateDirectory(Folder);
        string file = Path.Combine(Folder, name);
        string temp = file + ".tmp";
        using (var stream = File.Create(temp))
        {
            JsonSerializer.Serialize(stream, value);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temp, file, overwrite: true);
    }

    public static void Remove(string name) => File.Delete(Path.Combine(Folder, name));
}

internal sealed record CloakLease(Guid Token, string[] DevicePaths, string? AddedApp, bool EnabledCloak)
{
    private const string FileName = "hid-hide.json";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "CorrigeGatilhosRestaurar";
    private const string MutexName = @"Global\CorrigeGatilhos.Session.v1";
    private static StringComparer IgnoreCase => StringComparer.OrdinalIgnoreCase;

    public static Guid CurrentToken => LocalState.Read<CloakLease>(FileName)?.Token
        ?? throw new InvalidOperationException("A sessão do HidHide foi interrompida.");

    public static bool OwnsDevice(Guid token, string instance)
    {
        var lease = LocalState.Read<CloakLease>(FileName);
        return lease?.Token == token && lease.DevicePaths.Contains(instance, IgnoreCase);
    }

    public static Mutex CreateMutex() => new(false, MutexName);

    public static bool Acquire(Mutex mutex, int milliseconds)
    {
        try { return mutex.WaitOne(milliseconds); }
        catch (AbandonedMutexException) { return true; }
    }

    public static EventWaitHandle Apply(string[] paths)
    {
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("Executável indefinido.");
        using var hide = new HidHide();
        string[] blocked = hide.Devices;
        string[] allowed = hide.Apps;
        bool active = hide.Active;
        if (hide.Inverse || (!active && blocked.Length > 0) || blocked.Intersect(paths, IgnoreCase).Any())
            throw new InvalidOperationException("Há uma regra do HidHide em conflito. Revise as regras desse aplicativo antes de ativar.");

        string ntPath = HidHide.AppPath(exe);
        string? addedApp = allowed.Contains(ntPath, IgnoreCase) ? null : ntPath;
        using var parent = Process.GetCurrentProcess();
        var lease = new CloakLease(Guid.NewGuid(), paths, addedApp, !active);
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, lease.ReadyEvent);
        var stop = new EventWaitHandle(false, EventResetMode.ManualReset, lease.ReadyEvent + ".Stop");
        try
        {
            var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("--vigiar");
            start.ArgumentList.Add(parent.Id.ToString());
            start.ArgumentList.Add(parent.StartTime.ToFileTimeUtc().ToString());
            start.ArgumentList.Add(lease.Token.ToString("N"));
            using var watchdog = Process.Start(start);
            if (watchdog is null || !ready.WaitOne(TimeSpan.FromSeconds(8)))
                throw new InvalidOperationException("A proteção de recuperação do controle não iniciou.");

            using var run = Registry.CurrentUser.CreateSubKey(RunKey);
            run.SetValue(RunValue, $"\"{exe}\" --restaurar");
            LocalState.Write(FileName, lease);
            if (addedApp is not null)
                hide.Apps = [.. allowed, addedApp];
            hide.Devices = [.. blocked, .. paths];
            if (!active)
                hide.Active = true;
            return stop;
        }
        catch
        {
            stop.Dispose();
            throw;
        }
    }

    public static void Restore(Guid? expected = null)
    {
        var lease = LocalState.Read<CloakLease>(FileName);
        if (expected is not null && lease?.Token != expected)
            return;

        if (lease is not null)
        {
            using var hide = new HidHide();
            var blocked = hide.Devices;
            var remaining = blocked.Except(lease.DevicePaths, IgnoreCase).ToArray();
            if (remaining.Length != blocked.Length)
                hide.Devices = remaining;
            if (lease.EnabledCloak && remaining.Length == 0 && hide.Active)
                hide.Active = false;
            if (lease.AddedApp is not null)
            {
                var allowed = hide.Apps;
                var clean = allowed.Where(path => !IgnoreCase.Equals(path, lease.AddedApp)).ToArray();
                if (clean.Length != allowed.Length)
                    hide.Apps = clean;
            }
            LocalState.Remove(FileName);
        }
        using var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        run?.DeleteValue(RunValue, throwOnMissingValue: false);
    }

    public static void Extend(string[] paths)
    {
        var lease = LocalState.Read<CloakLease>(FileName)
            ?? throw new InvalidOperationException("A sessão do HidHide foi interrompida.");
        using var hide = new HidHide();
        var blocked = hide.Devices;
        var additional = paths.Except(blocked, IgnoreCase).ToArray();
        if (hide.Inverse || !hide.Active || !lease.DevicePaths.All(path => blocked.Contains(path, IgnoreCase)))
            throw new InvalidOperationException("A configuração do HidHide mudou durante a correção.");
        if (additional.Length == 0)
            return;
        LocalState.Write(FileName, lease with { DevicePaths = [.. lease.DevicePaths, .. additional] });
        hide.Devices = [.. blocked, .. additional];
    }

    private static string EventName(Guid token) => $@"Local\CorrigeGatilhos.Restauracao.{token:N}";
    private string ReadyEvent => EventName(Token);

    public static void Watch(int pid, long startFileTime, Guid token)
    {
        using var process = Process.GetProcessById(pid);
        if (process.StartTime.ToFileTimeUtc() != startFileTime)
            return;
        using var ready = EventWaitHandle.OpenExisting(EventName(token));
        using var stop = EventWaitHandle.OpenExisting(EventName(token) + ".Stop");
        using var exited = new ProcessExitHandle(process);
        ready.Set();
        if (WaitHandle.WaitAny([stop, exited]) == 1)
            Recover(token);
    }

    public static void Recover(Guid? expected = null)
    {
        using var mutex = CreateMutex();
        if (!Acquire(mutex, expected is null ? 0 : 10000))
            return;
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                try { Restore(expected); return; }
                catch when (attempt < 19) { Thread.Sleep(250); }
            }
        }
        finally { mutex.ReleaseMutex(); }
    }

    private sealed class ProcessExitHandle : WaitHandle
    {
        public ProcessExitHandle(Process process) =>
            SafeWaitHandle = new Microsoft.Win32.SafeHandles.SafeWaitHandle(process.Handle, ownsHandle: false);
    }
}
