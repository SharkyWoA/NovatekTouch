using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace ShengControlCenter;

internal sealed class GameDisplayService : IDisposable
{
    const uint EVENT_SYSTEM_FOREGROUND = 0x0003u;
    const uint WINEVENT_OUTOFCONTEXT = 0x0000u;
    const uint WINEVENT_SKIPOWNPROCESS = 0x0002u;

    delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

    [DllImport("user32.dll")]
    static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    readonly DispatcherQueue dispatcher = DispatcherQueue.GetForCurrentThread();
    readonly Win32GameDisplayController display = new();
    readonly Win32GameProcessProvider processes = new();
    readonly GameDisplayEngine engine;
    readonly SemaphoreSlim gate = new(1, 1);
    readonly Action onDisplayApplied;
    readonly DispatcherTimer pollTimer;
    readonly DispatcherTimer fgDebounce;
    readonly DispatcherTimer powerDebounce;
    readonly WinEventDelegate fgCallback;
    IntPtr fgHook;
    bool disposed;
    int tickQueued;

    internal event Action StateChanged;

    internal GameDisplayService(Action onDisplayApplied)
    {
        this.onDisplayApplied = onDisplayApplied;
        var cfg = GameDisplayConfig.Load();
        engine = new GameDisplayEngine(
            cfg,
            display,
            processes,
            GameDisplayConfig.DefaultConfigPath,
            GameDisplayConfig.DefaultRecoveryPath);
        engine.StateChanged += () => dispatcher.TryEnqueue(() =>
        {
            if (disposed) return;
            SyncTimers();
            StateChanged?.Invoke();
        });
        engine.DisplayApplied += () => dispatcher.TryEnqueue(() =>
        {
            if (!disposed) this.onDisplayApplied?.Invoke();
        });

        pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        pollTimer.Tick += (_, _) => RequestTick();

        fgDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        fgDebounce.Tick += (_, _) =>
        {
            fgDebounce.Stop();
            RequestTick();
        };

        powerDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(cfg.PowerRefresh.DebounceMs) };
        powerDebounce.Tick += (_, _) =>
        {
            powerDebounce.Stop();
            _ = HandlePowerChangedAsync();
        };

        fgCallback = OnForegroundWinEvent;
        SyncTimers();
    }

    internal GameDisplayConfig GetConfigSnapshot() => engine.GetConfigSnapshot();

    internal bool IsPresetActive => engine.GetStatus().State != GameDisplayState.Idle;

    internal Task<GameDisplayStatus> GetStatusAsync() => Task.Run(() => engine.GetStatus());

    internal Task<List<DisplayModeInfo>> EnumSupportedModesAsync() => Task.Run(() => display.EnumSupportedModes());

    internal Task<List<GameRunningProcess>> ScanWindowedProcessesAsync() => Task.Run(() => processes.GetVisibleWindowedProcesses());

    internal async Task InitializeAsync()
    {
        if (disposed) return;
        await gate.WaitAsync();
        try
        {
            if (disposed) return;
            await Task.Run(() => engine.Initialize(DateTime.UtcNow));
        }
        finally
        {
            gate.Release();
            if (!disposed) dispatcher.TryEnqueue(SyncTimers);
        }
    }

    internal async Task UpdateConfigAsync(GameDisplayConfig next, bool applyPowerIfChanged = false)
    {
        if (disposed) return;
        await gate.WaitAsync();
        try
        {
            if (disposed) return;
            await Task.Run(() => engine.UpdateConfig(next, saveToDisk: true, applyPowerIfChanged: applyPowerIfChanged));
        }
        finally
        {
            gate.Release();
            if (!disposed) dispatcher.TryEnqueue(SyncTimers);
        }
    }

    internal async Task<GameDisplayOutcome> LaunchPresetAsync(string ruleId)
    {
        if (disposed) return GameDisplayOutcome.Fail(Lang.T("程序正在退出", "Application is exiting"));
        await gate.WaitAsync();
        try
        {
            if (disposed) return GameDisplayOutcome.Fail(Lang.T("程序正在退出", "Application is exiting"));
            return await Task.Run(() => engine.LaunchRulePreSwitch(ruleId, DateTime.UtcNow));
        }
        finally
        {
            gate.Release();
            if (!disposed) dispatcher.TryEnqueue(SyncTimers);
        }
    }

    internal async Task<GameDisplayOutcome> ManualRestoreAsync(bool suppressRunningRules = true)
    {
        if (disposed) return GameDisplayOutcome.Fail(Lang.T("程序正在退出", "Application is exiting"));
        await gate.WaitAsync();
        try
        {
            if (disposed) return GameDisplayOutcome.Fail(Lang.T("程序正在退出", "Application is exiting"));
            return await Task.Run(() => engine.ManualRestoreDesktop(suppressRunningRules));
        }
        finally
        {
            gate.Release();
            if (!disposed) dispatcher.TryEnqueue(SyncTimers);
        }
    }

    internal void OnPowerBroadcast()
    {
        if (disposed) return;
        var cfg = engine.GetConfigSnapshot();
        if (!cfg.PowerRefresh.Enabled) return;
        powerDebounce.Interval = TimeSpan.FromMilliseconds(cfg.PowerRefresh.DebounceMs);
        powerDebounce.Stop();
        powerDebounce.Start();
    }

    async Task HandlePowerChangedAsync()
    {
        if (disposed) return;
        await gate.WaitAsync();
        try
        {
            if (disposed) return;
            await Task.Run(() =>
            {
                bool isAc = display.IsOnAcPower();
                engine.OnPowerStateChanged(isAc, DateTime.UtcNow);
            });
        }
        finally
        {
            gate.Release();
        }
    }

    void OnForegroundWinEvent(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (disposed) return;
        fgDebounce.Stop();
        fgDebounce.Start();
    }

    void RequestTick()
    {
        if (disposed || !engine.NeedsPolling) return;
        if (Interlocked.Exchange(ref tickQueued, 1) != 0) return;
        _ = RunTickAsync();
    }

    async Task RunTickAsync()
    {
        try
        {
            if (disposed) return;
            if (!await gate.WaitAsync(0)) return;
            try
            {
                if (disposed) return;
                await Task.Run(() => engine.Tick(DateTime.UtcNow));
            }
            finally
            {
                gate.Release();
            }
        }
        finally
        {
            Interlocked.Exchange(ref tickQueued, 0);
        }
    }

    void SyncTimers()
    {
        if (disposed) return;
        bool active = engine.NeedsPolling;
        if (active)
        {
            if (fgHook == IntPtr.Zero)
            {
                fgHook = SetWinEventHook(
                    EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND,
                    IntPtr.Zero, fgCallback, 0, 0,
                    WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            }
            if (!pollTimer.IsEnabled) pollTimer.Start();
        }
        else
        {
            if (pollTimer.IsEnabled) pollTimer.Stop();
            fgDebounce.Stop();
            if (fgHook != IntPtr.Zero)
            {
                UnhookWinEvent(fgHook);
                fgHook = IntPtr.Zero;
            }
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        pollTimer.Stop();
        fgDebounce.Stop();
        powerDebounce.Stop();
        if (fgHook != IntPtr.Zero)
        {
            UnhookWinEvent(fgHook);
            fgHook = IntPtr.Zero;
        }
        bool locked = false;
        try
        {
            locked = gate.Wait(1500);
            engine.Shutdown();
        }
        catch { }
        finally
        {
            if (locked) gate.Release();
            gate.Dispose();
        }
        GC.KeepAlive(fgCallback);
    }
}
