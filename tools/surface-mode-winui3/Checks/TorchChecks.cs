using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ShengControlCenter;

// Scripted two-byte HID fixture. Never opens a device or launches the UI.
internal static class TorchChecks
{
    sealed class FakeHid : ITorchHid
    {
        internal readonly List<string> Writes = new();
        internal TorchStatus Status;
        internal byte Level = 16;
        internal bool Malformed, FailRenew;
        internal int DelayedReads;
        internal Action Opening;
        internal bool Disposed;

        public bool Read(byte[] report)
        {
            if (report.Length != 2 || report[0] is not (4 or 5)) throw new InvalidOperationException();
            if (report[0] == 5) report[1] = DelayedReads-- > 0 ? (byte)16 : Level;
            else
            {
                report[1] = (byte)Status;
                if (Status == TorchStatus.Starting) Status = TorchStatus.On;
                if (Status == TorchStatus.Stopping) Status = TorchStatus.Off;
            }
            if (Malformed) report[0] = 3;
            return true;
        }

        public bool Write(byte[] report)
        {
            if (report.Length != 2) throw new InvalidOperationException();
            Writes.Add($"{report[0]}/{report[1]}");
            switch (report)
            {
                case [4, 1]:
                    Status = TorchStatus.Starting;
                    Opening?.Invoke();
                    break;
                case [4, 2]: return !FailRenew;
                case [4, 0]: Status = TorchStatus.Stopping; break;
                case [5, >= 1 and <= 16]: Level = report[1]; break;
                default: throw new InvalidOperationException();
            }
            return true;
        }

        public void Dispose() => Disposed = true;
    }

    internal static async Task Run(Action<bool, string> check)
    {
        var old = new TorchService(() => null);
        await old.RefreshAsync();
        check(old.Status == TorchStatus.Missing && !old.CanToggle && !old.CanAdjust, "legacy ShengKeys");
        var hid = new FakeHid();
        var torch = new TorchService(() => { hid.Disposed = false; return hid; });
        await torch.RefreshAsync();
        check(torch.Level == 16 && torch.CanToggle && hid.Writes.Count == 0, "passive discovery at full preset");
        await torch.SetLevelAsync(0);
        await torch.SetLevelAsync(17);
        check(torch.Level == 16, "invalid brightness rejected");
        await torch.SetLevelAsync(7);
        check(torch.Level == 7 && hid.Writes.Count == 0, "off-state preset never touches hardware");
        await torch.ToggleAsync();
        check(torch.Leased && torch.Status == TorchStatus.On && string.Join(" ", hid.Writes) == "5/7 4/1",
            "brightness before power, wait until power confirmed");
        await torch.RefreshAsync(true);
        check(hid.Writes[^1] == "4/2", "renew after confirmation");
        hid.DelayedReads = 2;
        await Task.WhenAll(torch.SetLevelAsync(4), torch.SetLevelAsync(5), torch.SetLevelAsync(6));
        check(torch.Level == 6 && hid.Level == 6 && hid.Writes.Count == 4 && hid.Writes[^1] == "5/6",
            "coalesce brightness inputs without repeating on or renewing");
        var dragging = torch.SetLevelAsync(10);
        await torch.ToggleAsync();
        await dragging;
        check(torch.Status == TorchStatus.Off && !torch.Leased && hid.Writes.Count == 5 && hid.Writes[^1] == "4/0" && hid.Disposed,
            "manual turn-off and release");
        hid.Writes.Clear();
        hid.Status = TorchStatus.On;
        await torch.RefreshAsync(true);
        await torch.RefreshAsync(true);
        check(!torch.Leased && !torch.CanAdjust && hid.Writes.Count == 0, "no renewal of another client");
        hid.Status = TorchStatus.Unsupported;
        await torch.RefreshAsync();
        await torch.ToggleAsync();
        check(!torch.CanToggle && hid.Writes.Count == 0, "unsupported hardware blocked");
        hid.Status = TorchStatus.Off;
        await torch.RefreshAsync();
        foreach (var stopped in new[] { TorchStatus.TimedOut, TorchStatus.Busy, TorchStatus.Fault, TorchStatus.Suspended })
        {
            await torch.ToggleAsync();
            check(torch.Leased, "explicit retry");
            hid.Writes.Clear();
            hid.Status = stopped;
            await torch.RefreshAsync(true);
            await torch.RefreshAsync(true);
            check(!torch.Leased && torch.Status == stopped && hid.Writes.Count == 0, "no auto-restart after " + stopped);
        }
        check(!torch.CanToggle, "blocked while sleeping");
        hid.Status = TorchStatus.Off;
        await torch.RefreshAsync();
        await torch.ToggleAsync();
        hid.FailRenew = true;
        await torch.RefreshAsync(true);
        check(!torch.Leased && torch.Status == TorchStatus.IoError && hid.Writes[^1] == "4/0", "fail closed on lease error");
        hid.Malformed = true;
        await torch.RefreshAsync();
        check(!torch.CanToggle && torch.Status == TorchStatus.IoError, "reject unrelated report ID");
        hid = new FakeHid();
        await torch.RefreshAsync();
        await torch.ToggleAsync();
        await torch.StopAsync();
        check(!torch.Leased && hid.Writes[^1] == "4/0" && hid.Disposed, "quit while lit");

        using var proceed = new ManualResetEventSlim();
        var opening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked = new FakeHid { Opening = () =>
        {
            opening.SetResult();
            if (!proceed.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
        }};
        var closing = new TorchService(() => blocked);
        await closing.RefreshAsync();
        var start = closing.ToggleAsync();
        await opening.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var exit = closing.StopAsync();
        proceed.Set();
        await Task.WhenAll(start, exit);
        check(string.Join(" ", blocked.Writes) == "5/16 4/1 4/0" && blocked.Disposed, "quit during start sends stop last");
    }
}
