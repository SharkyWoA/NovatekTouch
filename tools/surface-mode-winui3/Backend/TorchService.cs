// SPDX-License-Identifier: Apache-2.0
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ShengControlCenter;

internal interface ITorchHid : IDisposable
{
    bool Read(byte[] report);
    bool Write(byte[] report);
}

internal enum TorchStatus
{
    Off = 0, On = 1, Starting = 2, Stopping = 3, Unsupported = 4, Fault = 5,
    Busy = 6, Suspended = 7, TimedOut = 8,
    Checking = 9, Missing = 10, IoError = 11
}

// Owned by the app, not the flyout. Calls originate on the UI thread. Only one
// worker at a time opens or uses the HID collection, including during shutdown.
internal sealed class TorchService(Func<ITorchHid> open)
{
    const byte Power = 4, Brightness = 5;
    enum Operation { Read, Start, Stop, Renew, Adjust, Exit }
    readonly SemaphoreSlim queue = new(1);
    ITorchHid device;
    bool owner, powerPending, adjusting, renewing;
    volatile bool exiting;
    int revision;

    internal event Action Changed;
    internal TorchStatus Status { get; private set; } = TorchStatus.Checking;
    internal int Level { get; private set; } = 16;
    internal bool Leased { get; private set; }
    internal bool CanToggle => !exiting && !powerPending && Status is TorchStatus.Off or TorchStatus.On
        or TorchStatus.Busy or TorchStatus.Fault or TorchStatus.TimedOut;
    internal bool CanAdjust => CanToggle && (Status != TorchStatus.On || Leased);

    internal async Task RefreshAsync(bool renew = false)
    {
        if (exiting || powerPending || renewing) return;
        // A stream of brightness edits must not starve the six-second lease.
        if (renew && Leased)
        {
            renewing = true;
            try { await RunAsync(Operation.Renew); }
            finally { renewing = false; }
        }
        else if (queue.CurrentCount != 0) await RunAsync(Operation.Read);
    }

    internal async Task ToggleAsync()
    {
        if (!CanToggle) return;
        bool start = Status != TorchStatus.On;
        ++revision;
        powerPending = true;
        Status = start ? TorchStatus.Starting : TorchStatus.Stopping;
        Changed?.Invoke();
        try { await RunAsync(start ? Operation.Start : Operation.Stop); }
        finally
        {
            powerPending = false;
            if (!exiting) Changed?.Invoke();
        }
    }

    internal async Task SetLevelAsync(int level)
    {
        if (!CanAdjust || level == Level || level is < 1 or > 16) return;
        Level = level;
        ++revision;
        Changed?.Invoke();
        if (!Leased || adjusting) return; // Off-state presets live only in this process.
        adjusting = true;
        try
        {
            // Coalesce a drag into at most one write per interval, including
            // the last position if it changed while HID was in flight.
            while (true)
            {
                await Task.Delay(150);
                if (!Leased || powerPending || exiting) return;
                int ticket = revision;
                await RunAsync(Operation.Adjust, ticket);
                if (ticket == revision) return;
            }
        }
        finally { adjusting = false; }
    }

    internal Task StopAsync()
    {
        exiting = true;
        Leased = false;
        if (queue.CurrentCount != 0 && !owner) return Task.CompletedTask;
        return RunAsync(Operation.Exit);
    }

    async Task RunAsync(Operation op, int ticket = 0)
    {
        await queue.WaitAsync();
        try
        {
            if (exiting && op != Operation.Exit) return;
            if (op == Operation.Adjust && (ticket != revision || !Leased || powerPending)) return;
            if (op == Operation.Renew && (!Leased || powerPending)) return;
            byte level = (byte)Level;
            var result = await Task.Run(() => Execute(op, level));
            if (exiting) return;
            bool changed = Leased != owner || Status != result.status;
            Leased = owner;
            if (!powerPending || op is Operation.Start or Operation.Stop)
            {
                Status = result.status;
                if (result.level > 0 && (op == Operation.Start || (op == Operation.Adjust && ticket == revision)))
                    Level = result.level;
                if (!powerPending && (changed || result.level > 0)) Changed?.Invoke();
            }
        }
        finally { queue.Release(); }
    }

    byte Read(byte id)
    {
        byte[] report = { id, 0xff };
        if (!device.Read(report) || report[0] != id ||
            (id == Power ? report[1] > 8 : report[1] is < 1 or > 16)) throw new IOException();
        return report[1];
    }

    TorchStatus ReadStatus() => (TorchStatus)Read(Power);

    (TorchStatus status, int level) Execute(Operation op, byte level)
    {
        // A failed or interrupted start must be cancelled even before the first
        // hardware-confirmed On. A passive observer never acquires a lease.
        bool cancel = owner;
        try
        {
            if (op == Operation.Exit || exiting) return (TorchStatus.Off, 0);
            device ??= open();
            if (device == null) return (TorchStatus.Missing, 0);
            var status = ReadStatus();
            if (status != TorchStatus.On) owner = cancel = false;
            if (op == Operation.Start && status is TorchStatus.Off or TorchStatus.Fault or TorchStatus.Busy or TorchStatus.TimedOut)
            {
                if (!device.Write([Brightness, level])) return (ReadFailure(), 0);
                if (exiting) return (TorchStatus.Off, 0);
                if (!device.Write([Power, 1])) return (ReadFailure(), 0);
                cancel = true;
                status = WaitForPower(TorchStatus.Starting);
                owner = status == TorchStatus.On;
            }
            else if (op == Operation.Stop)
            {
                if (!device.Write([Power, 0])) return (ReadFailure(), 0);
                status = WaitForPower(TorchStatus.Stopping);
                owner = false;
            }
            else if (owner && op == Operation.Renew)
            {
                if (!device.Write([Power, 2])) return (ReadFailure(), 0);
                status = ReadStatus();
            }
            else if (owner && op == Operation.Adjust)
            {
                if (!device.Write([Brightness, level])) return (ReadFailure(), 0);
                status = ReadStatus();
            }
            if (status != TorchStatus.On) owner = false;
            int actual = 0;
            if (owner && op is Operation.Start or Operation.Adjust)
            {
                // SET only queues the PMIC work. GET 5 returns the last applied
                // level, which can lag behind a successful SET while the LED is on.
                for (int i = 0; i < 8 && !exiting; i++)
                {
                    actual = Read(Brightness);
                    if (actual == level) break;
                    Thread.Sleep(40);
                    status = ReadStatus();
                    if (status != TorchStatus.On) { owner = false; actual = 0; break; }
                }
            }
            cancel = false;
            return (status, actual);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (TorchStatus.IoError, 0);
        }
        finally
        {
            if (cancel)
            {
                owner = false;
                device?.Write([Power, 0]);
            }
            if (!owner)
            {
                device?.Dispose();
                device = null;
            }
        }
    }

    TorchStatus ReadFailure()
    {
        var status = ReadStatus();
        return status >= TorchStatus.Unsupported ? status : TorchStatus.IoError;
    }

    TorchStatus WaitForPower(TorchStatus pending)
    {
        for (int i = 0; i < 20 && !exiting; i++)
        {
            var status = ReadStatus();
            if (status != pending) return status;
            Thread.Sleep(75);
        }
        throw new IOException();
    }
}
