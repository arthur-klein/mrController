using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Exceptions;
using Nefarius.ViGEm.Client.Targets;

namespace MrController;

internal sealed record Reading(bool Connected, bool Active, PadReport Original, PadReport Output,
    string? Error = null, bool Restarting = false);

internal sealed class Bridge : IDisposable
{
    private readonly AutoResetEvent wake = new(false);
    private readonly Thread worker;
    private Settings settings;
    private Reading reading = new(false, false, default, default);
    private long requestGeneration;
    private bool stopping;
    private int motors;
    private ViGEmClient? bus;
    private IXbox360Controller? virtualPad;
    private EventWaitHandle? stopGuard;
    private bool restorePending;
    private string[] protectedPaths = [];

    public Bridge(Settings initial)
    {
        settings = initial;
        worker = new Thread(Poll) { IsBackground = true, Name = "Leitura do controle", Priority = ThreadPriority.AboveNormal };
        worker.Start();
    }

    public Reading Current => Volatile.Read(ref reading);

    public void Update(Settings value, bool toggle = false)
    {
        Volatile.Write(ref settings, value);
        if (toggle)
            Interlocked.Increment(ref requestGeneration);
        wake.Set();
    }

    private void Poll()
    {
        using var pacing = new PollTimer(wake);
        int index = -1;
        long lastIdentity = 0;
        long lastTransition = -1000;
        long generation = -1;
        string? fault = null;
        PadReport? lastSent = null;
        int lastMotors = 0;
        try
        {
            while (!Volatile.Read(ref stopping))
            {
                long seenGeneration = Interlocked.Read(ref requestGeneration);
                if (generation != seenGeneration)
                {
                    fault = null;
                    generation = seenGeneration;
                }
                var desired = Volatile.Read(ref settings);
                long now = Environment.TickCount64;
                if (index < 0)
                {
                    index = PhysicalPad.Find();
                    lastIdentity = now;
                }
                PadReport raw = default;
                bool connected = index >= 0 && PhysicalPad.Read(index, out raw);
                if (connected && now - lastIdentity >= 200)
                {
                    connected = PhysicalPad.IsPhysical(index);
                    lastIdentity = now;
                }

                bool releaseCloak = !desired.Enabled || fault is not null;
                if ((releaseCloak && restorePending) || (virtualPad is not null && (!connected || releaseCloak)))
                {
                    StopOutput(connected ? index : -1, releaseCloak);
                    lastSent = null;
                    lastMotors = 0;
                    lastTransition = now;
                }
                if (!connected && index >= 0)
                {
                    index = -1;
                    fault = null;
                }

                if (desired.Enabled && connected && fault is null && virtualPad is null && now - lastTransition >= 200)
                {
                    try
                    {
                        index = StartOutput(index, raw, generation);
                        if (!PhysicalPad.IsPhysical(index) || !PhysicalPad.Read(index, out raw))
                            throw new InvalidOperationException("O 8BitDo saiu do modo XInput durante a ativação. Reconecte-o e tente novamente.");
                    }
                    catch (OperationCanceledException)
                    {
                        StopOutput(index);
                    }
                    catch (Exception error)
                    {
                        fault = Explain(error);
                        StopOutput(index);
                    }
                }

                PadReport output = raw;
                if (virtualPad is not null)
                {
                    try
                    {
                        output = raw.Scale(desired.LeftLimit, desired.RightLimit);
                        if (lastSent != output)
                        {
                            Send(virtualPad, output);
                            lastSent = output;
                        }
                        int nextMotors = Volatile.Read(ref motors);
                        if (nextMotors != lastMotors)
                        {
                            PhysicalPad.Vibrate(index, nextMotors);
                            lastMotors = nextMotors;
                        }
                    }
                    catch (Exception error)
                    {
                        fault = Explain(error);
                        StopOutput(index);
                        lastSent = null;
                        lastMotors = 0;
                        output = raw;
                    }
                }

                bool active = virtualPad is not null;
                if (connected != reading.Connected || active != reading.Active || raw != reading.Original ||
                    output != reading.Output || fault != reading.Error || reading.Restarting)
                    Volatile.Write(ref reading, new Reading(connected, active, raw, output, fault));
                pacing.Wait(virtualPad is not null ? 2 : connected ? 15 : 120);
            }
        }
        catch (Exception error)
        {
            Volatile.Write(ref reading, new Reading(false, false, default, default, Explain(error)));
        }
        finally
        {
            try { StopOutput(index); }
            catch (Exception error)
            {
                Volatile.Write(ref reading, new Reading(false, false, default, default, Explain(error)));
            }
        }
    }

    private int StartOutput(int index, PadReport raw, long generation)
    {
        // Check that the bus can be opened before adding any HidHide rules.
        bus = new ViGEmClient();
        string[] paths = PhysicalPad.GetCloakPaths();
        bool needsRestart = paths.Except(protectedPaths, StringComparer.OrdinalIgnoreCase).Any();
        if (!restorePending)
        {
            restorePending = true;
            stopGuard = CloakLease.Apply(paths);
        }
        else
            CloakLease.Extend(paths);

        if (needsRestart)
        {
            Volatile.Write(ref reading, new Reading(true, false, raw, raw, Restarting: true));
            Guid token = CloakLease.CurrentToken;
            var restart = Task.Run(() => UsbRestart.Request(paths[0], token));
            while (!restart.IsCompleted)
            {
                EnsureActivationRequested(generation);
                wake.WaitOne(45);
            }
            restart.GetAwaiter().GetResult();
            index = FindAfterRestart(generation);
            string[] returned = PhysicalPad.GetCloakPaths();
            if (!StringComparer.OrdinalIgnoreCase.Equals(returned[0], paths[0]))
                throw new InvalidOperationException("O receptor mudou durante a ativação. Tente ativar novamente.");
            CloakLease.Extend(returned);
            paths = [.. paths.Union(returned, StringComparer.OrdinalIgnoreCase)];
        }
        protectedPaths = [.. protectedPaths.Union(paths, StringComparer.OrdinalIgnoreCase)];
        EnsureActivationRequested(generation);
        var target = bus.CreateXbox360Controller();
        target.AutoSubmitReport = false;
        target.FeedbackReceived += (_, feedback) => Volatile.Write(ref motors,
            (feedback.LargeMotor * 257) | ((feedback.SmallMotor * 257) << 16));
        virtualPad = target;
        target.Connect();
        return index;
    }

    private int FindAfterRestart(long generation)
    {
        long deadline = Environment.TickCount64 + 10_000;
        do
        {
            EnsureActivationRequested(generation);
            int index = PhysicalPad.Find();
            if (index >= 0 && PhysicalPad.Read(index, out _))
                return index;
            wake.WaitOne(45);
        } while (Environment.TickCount64 < deadline);
        throw new InvalidOperationException("O 8BitDo não voltou em modo XInput após o reinício do receptor.");
    }

    private void EnsureActivationRequested(long generation)
    {
        if (Volatile.Read(ref stopping) || !Volatile.Read(ref settings).Enabled ||
            Interlocked.Read(ref requestGeneration) != generation)
            throw new OperationCanceledException();
    }

    private static void Send(IXbox360Controller target, PadReport report)
    {
        target.SetButtonsFull(report.Buttons);
        target.LeftTrigger = report.LeftTrigger;
        target.RightTrigger = report.RightTrigger;
        target.LeftThumbX = report.LeftX;
        target.LeftThumbY = report.LeftY;
        target.RightThumbX = report.RightX;
        target.RightThumbY = report.RightY;
        target.SubmitReport();
    }

    private void StopOutput(int index, bool releaseCloak = true)
    {
        var target = virtualPad;
        virtualPad = null;
        try
        {
            try { target?.Disconnect(); }
            catch when (bus is not null) { /* Closing the bus handle also removes its targets. */ }
        }
        finally
        {
            try
            {
                bus?.Dispose();
                bus = null;
                Interlocked.Exchange(ref motors, 0);
                if (target is not null && index >= 0 && PhysicalPad.IsPhysical(index))
                    PhysicalPad.Vibrate(index, 0);
            }
            finally
            {
                if (restorePending && releaseCloak)
                {
                    for (int attempt = 0; ; attempt++)
                    {
                        try { CloakLease.Restore(); break; }
                        catch when (attempt < 5) { Thread.Sleep(120); }
                    }
                    restorePending = false;
                    protectedPaths = [];
                    stopGuard?.Set();
                    stopGuard?.Dispose();
                    stopGuard = null;
                }
            }
        }
    }

    private static string Explain(Exception error) => error is VigemBusNotFoundException
        ? "Instale o ViGEm Bus Driver para usar o controle virtual."
        : error.Message;

    public void Dispose()
    {
        Volatile.Write(ref stopping, true);
        wake.Set();
        worker.Join();
        wake.Dispose();
    }

    private sealed class PollTimer : IDisposable
    {
        private readonly EventWaitHandle timer = new(false, EventResetMode.AutoReset);
        private readonly AutoResetEvent signal;
        private readonly WaitHandle[] handles;

        public PollTimer(AutoResetEvent signal)
        {
            this.signal = signal;
            timer.SafeWaitHandle.Dispose();
            timer.SafeWaitHandle = CreateWaitableTimerExW(IntPtr.Zero, null, 2, 0x001F0003);
            handles = [signal, timer];
        }

        public void Wait(int milliseconds)
        {
            long due = -milliseconds * 10_000L;
            if (milliseconds == 2 && !timer.SafeWaitHandle.IsInvalid &&
                SetWaitableTimer(timer.SafeWaitHandle, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
                WaitHandle.WaitAny(handles);
            else
                signal.WaitOne(milliseconds);
        }

        public void Dispose() => timer.Dispose();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern SafeWaitHandle CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWaitableTimer(SafeWaitHandle handle, ref long dueTime, int period, IntPtr completion,
            IntPtr argument, [MarshalAs(UnmanagedType.Bool)] bool resume);
    }
}
