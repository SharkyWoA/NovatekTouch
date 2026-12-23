using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;

namespace ShengControlCenter;

internal sealed unsafe class EdgeGestureService : IDisposable
{
    const string ClassName = "WinSheng.ControlCenter.EdgeGesture";

    // Window messages
    const uint WM_MOUSEACTIVATE = 0x0021;
    const uint WM_CANCELMODE = 0x001F;
    const uint WM_ERASEBKGND = 0x0014;
    const uint WM_PAINT = 0x000F;
    const uint WM_DISPLAYCHANGE = 0x007E;
    const uint WM_INPUT_DEVICE_CHANGE = 0x00FE;
    const uint WM_INPUT = 0x00FF;
    const uint WM_TIMER = 0x0113;
    const uint WM_POWERBROADCAST = 0x0218;
    const uint WM_POINTERUPDATE = 0x0245;
    const uint WM_POINTERDOWN = 0x0246;
    const uint WM_POINTERUP = 0x0247;
    const uint WM_POINTERCAPTURECHANGED = 0x024C;
    const uint WM_POINTERACTIVATE = 0x024B;
    const uint WM_DPICHANGED = 0x02E0;
    const uint WM_SETTINGCHANGE = 0x001A;
    const uint SPI_SETWORKAREA = 0x002F;

    const nint MA_NOACTIVATE = 3;
    const nint PA_NOACTIVATE = 3;
    const uint PT_TOUCH = 2;
    const uint POINTER_FLAG_PRIMARY = 0x00002000;
    const uint POINTER_FLAG_CANCELED = 0x00008000;
    const uint RID_INPUT = 0x10000003;
    const uint RIDI_DEVICEINFO = 0x2000000B;
    const uint RIM_TYPEHID = 2;
    const uint RIDEV_REMOVE = 0x00000001;
    const uint RIDEV_INPUTSINK = 0x00000100;
    const uint RIDEV_DEVNOTIFY = 0x00002000;

    const uint WS_POPUP = 0x80000000;
    const int WS_EX_TOPMOST = 0x00000008;
    const int WS_EX_TRANSPARENT = 0x00000020;
    const int WS_EX_TOOLWINDOW = 0x00000080;
    const int WS_EX_LAYERED = 0x00080000;
    const int WS_EX_NOACTIVATE = 0x08000000;
    const uint LWA_ALPHA = 0x00000002;
    const uint SWP_NOSIZE = 0x0001;
    const uint SWP_NOMOVE = 0x0002;
    const uint SWP_NOZORDER = 0x0004;
    const uint SWP_NOACTIVATE = 0x0010;
    const uint SWP_SHOWWINDOW = 0x0040;
    const int SW_HIDE = 0;

    const uint EVENT_SYSTEM_FOREGROUND = 0x0003u;
    const uint WINEVENT_OUTOFCONTEXT = 0x0000u;
    const uint WINEVENT_SKIPOWNPROCESS = 0x0002u;

    // Timer IDs
    const nuint TimerFadeOsd = 1;
    const nuint TimerRebuild = 2;
    const nuint TimerRearm = 3;
    const nuint TimerPenRearm = 4;

    const int OsdWidthDip = 58;
    const int OsdHeightDip = 184;
    const nuint TimerBackRelease = 5;
    const int BackReleaseMs = 140;
    float backPull, releasePull;
    long releaseStart;
    int backCenter;

    delegate nint WndProc(nint hwnd, uint msg, nint w, nint l);
    delegate bool MonitorEnumProc(nint hMon, nint hdc, nint lprc, nint dwData);
    delegate void WinEventProc(nint hook, uint ev, nint hwnd, int obj, int child, uint tid, uint ms);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WndClass
    {
        public uint Style;
        public WndProc Proc;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string Menu, Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MONITORINFOEXW
    {
        public int CbSize;
        public RECT Monitor;
        public RECT Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DISPLAY_DEVICEW
    {
        public int Cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DEVMODEW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public ushort SpecVersion, DriverVersion, Size, DriverExtra;
        public uint Fields;
        public int PosX, PosY;
        public uint DisplayOrientation, DisplayFixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
        public ushort LogPixels;
        public uint BitsPerPel, PelsWidth, PelsHeight, DisplayFlags, DisplayFrequency;
        public uint ICMMethod, ICMIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct POINTER_INFO
    {
        public uint PointerType;
        public uint PointerId;
        public uint FrameId;
        public uint PointerFlags;
        public nint SourceDevice;
        public nint HwndTarget;
        public POINT PtPixelLocation;
        public POINT PtHimetricLocation;
        public POINT PtPixelLocationRaw;
        public POINT PtHimetricLocationRaw;
        public uint DwTime;
        public uint HistoryCount;
        public int InputData;
        public uint DwKeyStates;
        public ulong PerformanceCount;
        public uint ButtonChangeType;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RAWINPUTDEVICE
    {
        public ushort UsagePage;
        public ushort Usage;
        public uint Flags;
        public nint Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RAWINPUTHEADER
    {
        public uint Type;
        public uint Size;
        public nint Device;
        public nint WParam;
    }

    [StructLayout(LayoutKind.Explicit, Size = 32)]
    internal struct RID_DEVICE_INFO
    {
        [FieldOffset(0)] public uint CbSize;
        [FieldOffset(4)] public uint Type;
        [FieldOffset(8)] public uint VendorId;
        [FieldOffset(12)] public uint ProductId;
        [FieldOffset(16)] public uint VersionNumber;
        [FieldOffset(20)] public ushort UsagePage;
        [FieldOffset(22)] public ushort Usage;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PAINTSTRUCT
    {
        public nint Hdc;
        public int Erase;
        public RECT Paint;
        public int Restore;
        public int IncUpdate;
        public fixed byte Reserved[32];
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern nint GetModuleHandleW(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern ushort RegisterClassW(ref WndClass wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool UnregisterClassW(string name, nint instance);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern nint CreateWindowExW(int ex, string cls, string title, uint style, int x, int y,
        int w, int h, nint parent, nint menu, nint inst, nint param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern nint DefWindowProcW(nint hwnd, uint msg, nint w, nint l);
    [DllImport("user32.dll")] static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(nint hwnd, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint hwnd, int cmd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] static extern bool InvalidateRect(nint hwnd, nint rect, bool erase);
    [DllImport("user32.dll")] static extern nuint SetTimer(nint hwnd, nuint id, uint elapseMs, nint proc);
    [DllImport("user32.dll")] static extern bool KillTimer(nint hwnd, nuint id);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern nint GetShellWindow();
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint hwnd, out RECT rect);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(nint hwnd, char* buf, int maxCount);
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(nint hdc, nint clip, MonitorEnumProc cb, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfoW(nint hMon, ref MONITORINFOEXW info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevicesW(string dev, uint idx, ref DISPLAY_DEVICEW dd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string dev, int mode, ref DEVMODEW dm);
    [DllImport("user32.dll")] static extern bool GetPointerInfo(uint id, out POINTER_INFO info);
    [DllImport("user32.dll")] static extern bool GetPointerFrameInfo(uint id, ref uint count, nint info);
    [DllImport("user32.dll")] static extern bool RegisterRawInputDevices(RAWINPUTDEVICE* devs, uint num, uint size);
    [DllImport("user32.dll")] static extern uint GetRawInputData(nint hRawInput, uint cmd, byte* data, ref uint size, uint headerSize);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint GetRawInputDeviceInfoW(nint hDev, uint cmd, ref RID_DEVICE_INFO info, ref uint size);
    [DllImport("user32.dll")] static extern uint GetMessageTime();
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] static extern nint SetWinEventHook(uint min, uint max, nint mod, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] static extern nint BeginPaint(nint hwnd, out PAINTSTRUCT ps);
    [DllImport("user32.dll")] static extern bool EndPaint(nint hwnd, ref PAINTSTRUCT ps);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint hwnd, out RECT rc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int DrawTextW(nint hdc, string text, int count, ref RECT rc, uint format);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint hdc);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint hdc, nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint hdc);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] static extern nint CreateSolidBrush(uint color);
    [DllImport("gdi32.dll")] static extern nint CreatePen(int style, int width, uint color);
    [DllImport("gdi32.dll")] static extern bool RoundRect(nint hdc, int l, int t, int r, int b, int rw, int rh);
    [DllImport("gdi32.dll")] static extern int SetBkMode(nint hdc, int mode);
    [DllImport("gdi32.dll")] static extern uint SetTextColor(nint hdc, uint color);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    static extern nint CreateFontW(int h, int w, int esc, int ori, int weight, uint italic, uint under, uint strike,
        uint charset, uint outPrec, uint clipPrec, uint quality, uint pitchFam, string face);

    readonly DispatcherQueue dispatcher = DispatcherQueue.GetForCurrentThread();
    readonly Action onOpenFlyout;
    readonly Action onDismissFlyout;
    readonly Func<bool> isFlyoutVisible;
    readonly Func<bool> isDarkTheme;
    readonly Func<bool> isGamePresetActive;
    readonly WindowsEdgeSwipeManager winSwipes = new();
    readonly WndProc wndProc;
    readonly WinEventProc fgProc;

    EdgeGestureConfig config;
    bool classRegistered;
    bool disposed;

    nint hostHwnd;
    readonly nint[] edgeHwnds = new nint[3];
    nint osdHwnd;
    nint backHwnd;
    nint fgHook;

    EdgeScreen screen;
    int originX;
    int originY;
    bool rawTouchRegistered;
    bool rawPenRegistered;
    bool rawTouchSeen;
    nint rawTouchDevice;
    nint rawPenDevice;
    bool rawTouchDown;
    bool rawTopDown;
    bool pausedFullscreen;
    bool pausedPen;

    EdgeStroke activeStroke;
    EdgeStroke rawTopStroke;
    nint strokeForegroundHwnd;
    EdgeSide lastOsdSide = EdgeSide.Left;
    EdgeAction osdChannel = EdgeAction.Brightness;
    bool backArmed;
    EdgeSide backSide = EdgeSide.Left;

    // Channel state (0 = Brightness, 1 = Volume) in fixed 1/1000 percentage points.
    readonly int[] levelFixed = { 50000, 50000 };
    readonly bool[] levelKnown = { false, false };

    int topStarts;
    int topOpens;
    int backTriggers;
    long lastTopStartTick;

    // Dedicated STA worker thread for coalesced WMI brightness & CoreAudio volume COM calls.
    readonly object hwLock = new();
    readonly AutoResetEvent hwSignal = new(false);
    Thread hwThread;
    volatile bool hwStop;
    readonly bool[] hwNeedRefresh = new bool[2];
    readonly int[] hwPendingSet = { -1, -1 };
    readonly ConcurrentQueue<TaskCompletionSource<EdgeHardwareProbeResult>> probeQueue = new();

    internal event Action StateChanged;

    internal sealed record EdgeHardwareProbeResult(
        bool BrightnessOk, int Brightness, bool IsShengPanel, int BrightnessHr,
        bool VolumeOk, int Volume, bool Muted, int VolumeHr);

    internal EdgeGestureService(
        Action onOpenFlyout,
        Action onDismissFlyout,
        Func<bool> isFlyoutVisible,
        Func<bool> isDarkTheme,
        Func<bool> isGamePresetActive)
    {
        this.onOpenFlyout = onOpenFlyout;
        this.onDismissFlyout = onDismissFlyout;
        this.isFlyoutVisible = isFlyoutVisible;
        this.isDarkTheme = isDarkTheme;
        this.isGamePresetActive = isGamePresetActive;
        wndProc = WindowProc;
        fgProc = OnForegroundEvent;
        config = EdgeGestureConfig.Load();

        // Reconcile HKCU managed checkbox state with actual registry backup markers.
        if (winSwipes.TryQueryManagedState(out bool leftManaged, out bool rightManaged))
        {
            config.DisableWinLeftEdge = leftManaged;
            config.DisableWinRightEdge = rightManaged;
        }

        if (config.Enabled)
            ActivateRuntime();
    }

    internal EdgeGestureConfig GetConfigSnapshot() => config.Clone();

    internal EdgeGestureStatusSnapshot GetStatusSnapshot() => new(
        config.Enabled,
        rawTouchRegistered,
        rawTouchSeen,
        rawPenRegistered,
        pausedFullscreen,
        pausedPen,
        topStarts,
        topOpens,
        backTriggers);

    internal Task<EdgeHardwareProbeResult> ProbeHardwareAsync()
    {
        var tcs = new TaskCompletionSource<EdgeHardwareProbeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (disposed)
        {
            tcs.TrySetResult(new EdgeHardwareProbeResult(false, 0, false, -1, false, 0, false, -1));
            return tcs.Task;
        }
        if (hwThread != null && hwThread.IsAlive)
        {
            probeQueue.Enqueue(tcs);
            hwSignal.Set();
            return tcs.Task;
        }
        // One-shot STA probe when gestures are currently disabled.
        var th = new Thread(() =>
        {
            try
            {
                using var hw = new EdgeHardwareController();
                bool bOk = hw.TryReadBrightness(out int bri, out bool sheng, out int bHr);
                bool vOk = hw.TryReadVolume(out int vol, out bool muted, out int vHr);
                tcs.TrySetResult(new EdgeHardwareProbeResult(bOk, bri, sheng, bHr, vOk, vol, muted, vHr));
            }
            catch
            {
                tcs.TrySetResult(new EdgeHardwareProbeResult(false, 0, false, -1, false, 0, false, -1));
            }
        });
        th.SetApartmentState(ApartmentState.STA);
        th.IsBackground = true;
        th.Start();
        return tcs.Task;
    }

    internal string UpdateConfig(EdgeGestureConfig next, bool applyWindowsSwipes, out bool winSwipesChanged)
    {
        winSwipesChanged = false;
        if (disposed) return null;
        var sanitized = next.Clone();
        string err = null;

        if (applyWindowsSwipes)
        {
            int regErr = winSwipes.Apply(sanitized.DisableWinLeftEdge, sanitized.DisableWinRightEdge, out winSwipesChanged);
            if (regErr != 0)
            {
                err = Lang.T($"更新 Windows 边缘手势设置失败 (错误码 {regErr})", $"Failed to update Windows edge swipe setting (error {regErr})");
                if (winSwipes.TryQueryManagedState(out bool l, out bool r))
                {
                    sanitized.DisableWinLeftEdge = l;
                    sanitized.DisableWinRightEdge = r;
                }
            }
        }

        config = sanitized;
        try { config.Save(); }
        catch (Exception ex) { err ??= ex.Message; }

        if (config.Enabled)
        {
            ActivateRuntime();
            RebuildLayout();
        }
        else
        {
            DeactivateRuntime();
        }
        StateChanged?.Invoke();
        return err;
    }

    internal void OnDisplayOrThemeChanged()
    {
        if (disposed || !config.Enabled) return;
        if (hostHwnd != 0)
            SetTimer(hostHwnd, TimerRebuild, 220, 0);
        if (osdHwnd != 0 && IsWindowVisible(osdHwnd))
            InvalidateRect(osdHwnd, 0, false);
        if (backHwnd != 0 && IsWindowVisible(backHwnd))
            InvalidateRect(backHwnd, 0, false);
    }

    internal void NotifyGamePresetStateChanged()
    {
        if (disposed || !config.Enabled) return;
        dispatcher.TryEnqueue(() =>
        {
            if (disposed || !config.Enabled) return;
            UpdateFullscreenPauseState();
        });
    }

    void EnsureWindowClass()
    {
        if (classRegistered) return;
        var wc = new WndClass
        {
            Name = ClassName,
            Proc = wndProc,
            Instance = GetModuleHandleW(null),
        };
        if (RegisterClassW(ref wc) == 0)
            throw new Win32Exception();
        classRegistered = true;
    }

    nint CreatePopup(int extraEx, byte alpha, string title)
    {
        nint inst = GetModuleHandleW(null);
        nint h = CreateWindowExW(
            WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST | WS_EX_LAYERED | extraEx,
            ClassName, title, WS_POPUP, 0, 0, 1, 1, 0, 0, inst, 0);
        if (h == 0) return 0;
        // UpdateLayeredWindow cannot follow SetLayeredWindowAttributes on the same HWND.
        if (extraEx == 0) SetLayeredWindowAttributes(h, 0, alpha, LWA_ALPHA);
        return h;
    }

    void ActivateRuntime()
    {
        EnsureWindowClass();
        if (hostHwnd == 0)
        {
            hostHwnd = CreateWindowExW(
                WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, ClassName, "ShengEdgeHost",
                WS_POPUP, 0, 0, 1, 1, 0, 0, GetModuleHandleW(null), 0);
            for (int i = 0; i < 3; i++)
                edgeHwnds[i] = CreatePopup(0, 1, $"ShengEdgeStrip{i}");
            osdHwnd = CreatePopup(WS_EX_TRANSPARENT, 0, "ShengEdgeOsd");
            backHwnd = CreatePopup(WS_EX_TRANSPARENT, 0, "ShengEdgeBack");
        }
        if (fgHook == 0)
        {
            fgHook = SetWinEventHook(
                EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND,
                0, fgProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        }
        StartHardwareWorker();
        RebuildLayout();
    }

    void DeactivateRuntime()
    {
        CancelAllStrokes();
        pausedFullscreen = false;
        pausedPen = false;
        rawTouchSeen = false;
        rawTouchDevice = 0;
        rawPenDevice = 0;
        if (fgHook != 0)
        {
            UnhookWinEvent(fgHook);
            fgHook = 0;
        }
        UpdateRawInputRegistration(wantTouch: false, wantPen: false);
        if (hostHwnd != 0)
        {
            KillTimer(hostHwnd, TimerFadeOsd);
            KillTimer(hostHwnd, TimerBackRelease);
            KillTimer(hostHwnd, TimerRebuild);
            KillTimer(hostHwnd, TimerRearm);
            KillTimer(hostHwnd, TimerPenRearm);
        }
        for (int i = 0; i < 3; i++)
        {
            if (edgeHwnds[i] != 0) { DestroyWindow(edgeHwnds[i]); edgeHwnds[i] = 0; }
        }
        if (osdHwnd != 0) { DestroyWindow(osdHwnd); osdHwnd = 0; }
        if (backHwnd != 0) { DestroyWindow(backHwnd); backHwnd = 0; }
        if (hostHwnd != 0) { DestroyWindow(hostHwnd); hostHwnd = 0; }
        StopHardwareWorker();
    }

    void StartHardwareWorker()
    {
        if (hwThread != null && hwThread.IsAlive) return;
        hwStop = false;
        hwThread = new Thread(HardwareWorkerLoop);
        hwThread.SetApartmentState(ApartmentState.STA);
        hwThread.IsBackground = true;
        hwThread.Name = "ShengEdgeHwWorker";
        hwThread.Start();
    }

    void StopHardwareWorker()
    {
        hwStop = true;
        hwSignal.Set();
        if (hwThread != null)
        {
            try { hwThread.Join(1200); } catch { }
            hwThread = null;
        }
    }

    void HardwareWorkerLoop()
    {
        using var hw = new EdgeHardwareController();
        long[] lastWriteTick = { 0, 0 };

        while (!hwStop)
        {
            hwSignal.WaitOne(250);
            if (hwStop) break;

            while (probeQueue.TryDequeue(out var tcs))
            {
                bool bOk = hw.TryReadBrightness(out int bri, out bool sheng, out int bHr);
                bool vOk = hw.TryReadVolume(out int vol, out bool muted, out int vHr);
                tcs.TrySetResult(new EdgeHardwareProbeResult(bOk, bri, sheng, bHr, vOk, vol, muted, vHr));
            }

            for (int ch = 0; ch < 2; ch++)
            {
                bool doRefresh;
                int pendingVal;
                lock (hwLock)
                {
                    doRefresh = hwNeedRefresh[ch];
                    hwNeedRefresh[ch] = false;
                    pendingVal = hwPendingSet[ch];
                    if (pendingVal >= 0)
                    {
                        long now = Environment.TickCount64;
                        if (now - lastWriteTick[ch] >= 18)
                            hwPendingSet[ch] = -1;
                        else
                            pendingVal = -1;
                    }
                }

                if (doRefresh)
                {
                    if (ch == 0 && hw.TryReadBrightness(out int bri, out _, out _))
                    {
                        dispatcher.TryEnqueue(() => ApplyHardwareRead(0, bri));
                    }
                    else if (ch == 1 && hw.TryReadVolume(out int vol, out _, out _))
                    {
                        dispatcher.TryEnqueue(() => ApplyHardwareRead(1, vol));
                    }
                }

                if (pendingVal >= 0)
                {
                    if (ch == 0) hw.TrySetBrightness(pendingVal, out _);
                    else hw.TrySetVolume(pendingVal, out _);
                    lastWriteTick[ch] = Environment.TickCount64;
                }
            }

            bool more;
            lock (hwLock)
                more = hwPendingSet[0] >= 0 || hwPendingSet[1] >= 0 || hwNeedRefresh[0] || hwNeedRefresh[1];
            if (more && !hwStop)
            {
                Thread.Sleep(18);
                hwSignal.Set();
            }
        }
    }

    void ApplyHardwareRead(int ch, int pct)
    {
        if (disposed) return;
        // Only adopt live value if user isn't actively dragging that channel right now.
        if (!activeStroke.Live || !activeStroke.Moved || (int)activeStroke.Action != ch)
        {
            levelFixed[ch] = Math.Clamp(pct, ch == 0 ? 1 : 0, 100) * EdgeGestureMath.FixedScale;
            levelKnown[ch] = true;
        }
        else if (!levelKnown[ch])
        {
            levelFixed[ch] = Math.Clamp(pct, ch == 0 ? 1 : 0, 100) * EdgeGestureMath.FixedScale;
            levelKnown[ch] = true;
        }
        if (osdHwnd != 0 && IsWindowVisible(osdHwnd) && (int)osdChannel == ch)
            InvalidateRect(osdHwnd, 0, false);
    }

    void RequestHardwareRefresh(EdgeAction channel)
    {
        int ch = channel == EdgeAction.Brightness ? 0 : 1;
        lock (hwLock) hwNeedRefresh[ch] = true;
        hwSignal.Set();
    }

    void RequestHardwareSet(EdgeAction channel, int deltaFixed)
    {
        int ch = channel == EdgeAction.Brightness ? 0 : 1;
        int nextFixed = EdgeGestureMath.ApplyFixedDelta(levelFixed[ch], deltaFixed, channel);
        levelFixed[ch] = nextFixed;
        int pct = EdgeGestureMath.FixedToPercent(nextFixed, channel);
        lock (hwLock) hwPendingSet[ch] = pct;
        hwSignal.Set();
    }

    void UpdateRawInputRegistration(bool wantTouch, bool wantPen)
    {
        if (hostHwnd == 0)
        {
            rawTouchRegistered = false;
            rawPenRegistered = false;
            return;
        }
        if (wantTouch != rawTouchRegistered)
        {
            var dev = new RAWINPUTDEVICE
            {
                UsagePage = NovatekHidDecoder.DigitizerUsagePage,
                Usage = NovatekHidDecoder.TouchUsage,
                Flags = wantTouch ? (RIDEV_INPUTSINK | RIDEV_DEVNOTIFY) : RIDEV_REMOVE,
                Target = wantTouch ? hostHwnd : 0,
            };
            bool ok = RegisterRawInputDevices(&dev, 1, (uint)sizeof(RAWINPUTDEVICE));
            rawTouchRegistered = wantTouch && ok;
        }
        if (wantPen != rawPenRegistered)
        {
            var dev = new RAWINPUTDEVICE
            {
                UsagePage = NovatekHidDecoder.DigitizerUsagePage,
                Usage = NovatekHidDecoder.PenUsage,
                Flags = wantPen ? (RIDEV_INPUTSINK | RIDEV_DEVNOTIFY) : RIDEV_REMOVE,
                Target = wantPen ? hostHwnd : 0,
            };
            bool ok = RegisterRawInputDevices(&dev, 1, (uint)sizeof(RAWINPUTDEVICE));
            rawPenRegistered = wantPen && ok;
        }
    }

    bool FindTargetMonitor(out MONITORINFOEXW chosen)
    {
        MONITORINFOEXW best = default;
        bool foundSheng = false;
        bool foundPrimary = false;

        MonitorEnumProc cb = (hMon, _, _, _) =>
        {
            var mi = new MONITORINFOEXW { CbSize = Marshal.SizeOf<MONITORINFOEXW>() };
            if (!GetMonitorInfoW(hMon, ref mi)) return true;
            var dd = new DISPLAY_DEVICEW { Cb = Marshal.SizeOf<DISPLAY_DEVICEW>() };
            for (uint idx = 0; EnumDisplayDevicesW(mi.DeviceName, idx, ref dd, 0); idx++)
            {
                if (dd.DeviceID != null && dd.DeviceID.StartsWith(@"MONITOR\XMI6500\", StringComparison.OrdinalIgnoreCase))
                {
                    best = mi;
                    foundSheng = true;
                    return false;
                }
                dd.Cb = Marshal.SizeOf<DISPLAY_DEVICEW>();
            }
            if ((mi.Flags & 1u) != 0 && !foundPrimary)
            {
                best = mi;
                foundPrimary = true;
            }
            return true;
        };
        EnumDisplayMonitors(0, 0, cb, 0);
        GC.KeepAlive(cb);
        chosen = best;
        return foundSheng || foundPrimary;
    }

    void RebuildLayout()
    {
        if (disposed || !config.Enabled || hostHwnd == 0) return;
        CancelAllStrokes();
        rawTouchDevice = 0;
        rawPenDevice = 0;
        rawTouchDown = false;
        rawTopDown = false;

        if (!FindTargetMonitor(out var mi))
        {
            HideAllStrips();
            return;
        }

        originX = mi.Monitor.Left;
        originY = mi.Monitor.Top;
        SetWindowPos(hostHwnd, 0, originX, originY, 1, 1, SWP_NOZORDER | SWP_NOACTIVATE);

        var dm = new DEVMODEW { Size = (ushort)Marshal.SizeOf<DEVMODEW>() };
        EnumDisplaySettingsW(mi.DeviceName, -1, ref dm);
        int dpi = (int)GetDpiForWindow(hostHwnd);
        if (dpi <= 0) dpi = 96;
        screen = new EdgeScreen(
            mi.Monitor.Right - originX,
            mi.Monitor.Bottom - originY,
            dpi,
            (int)dm.DisplayOrientation);

        bool wantTouchRaw = config.UseRawHidPassive || config.TopEnabled;
        bool wantPenRaw = config.PauseOnPenProximity && !config.UseRawHidPassive;
        UpdateRawInputRegistration(wantTouchRaw, wantPenRaw);

        UpdateFullscreenPauseState();
        SyncStripWindows();
        StateChanged?.Invoke();
    }

    void HideAllStrips()
    {
        for (int i = 0; i < 3; i++)
            if (edgeHwnds[i] != 0) ShowWindow(edgeHwnds[i], SW_HIDE);
    }

    void SyncStripWindows()
    {
        if (disposed || hostHwnd == 0) return;
        bool suppressStrips = !config.Enabled || config.UseRawHidPassive || pausedFullscreen || pausedPen;
        for (int i = 0; i < 3; i++)
        {
            if (edgeHwnds[i] == 0) continue;
            var side = (EdgeSide)i;
            if (suppressStrips || !config.IsEdgeEnabled(side) || screen.Width <= 0 || screen.Height <= 0)
            {
                ShowWindow(edgeHwnds[i], SW_HIDE);
            }
            else
            {
                var r = EdgeGestureMath.ComputeStripRect(screen, config, side);
                SetWindowPos(edgeHwnds[i], new nint(-1), originX + r.X, originY + r.Y, r.Width, r.Height,
                    SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }
        }
    }

    void RaiseStripWindows()
    {
        if (disposed || !config.Enabled || config.UseRawHidPassive || pausedFullscreen || pausedPen) return;
        for (int i = 0; i < 3; i++)
        {
            if (edgeHwnds[i] != 0 && IsWindowVisible(edgeHwnds[i]))
                SetWindowPos(edgeHwnds[i], new nint(-1), 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
    }

    bool IsForegroundFullscreen()
    {
        nint fg = GetForegroundWindow();
        if (fg == 0 || fg == GetShellWindow()) return false;
        GetWindowThreadProcessId(fg, out uint pid);
        if (pid == (uint)Environment.ProcessId) return false;

        char* clsBuf = stackalloc char[64];
        int len = GetClassNameW(fg, clsBuf, 64);
        if (len > 0)
        {
            string cls = new string(clsBuf, 0, len);
            if (cls.Equals("Progman", StringComparison.OrdinalIgnoreCase) ||
                cls.Equals("WorkerW", StringComparison.OrdinalIgnoreCase) ||
                cls.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||
                cls.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase))
                return false;
        }

        if (!GetWindowRect(fg, out RECT rc)) return false;
        nint hMon = MonitorFromWindow(fg, 2u);
        if (hMon == 0) return false;
        var mi = new MONITORINFOEXW { CbSize = Marshal.SizeOf<MONITORINFOEXW>() };
        if (!GetMonitorInfoW(hMon, ref mi)) return false;

        // Require exact full-monitor coverage (excludes normal maximized windows which respect taskbar work area).
        return rc.Left <= mi.Monitor.Left &&
               rc.Top <= mi.Monitor.Top &&
               rc.Right >= mi.Monitor.Right &&
               rc.Bottom >= mi.Monitor.Bottom;
    }

    void UpdateFullscreenPauseState()
    {
        bool shouldPause = config.PauseInFullscreen && (isGamePresetActive() || IsForegroundFullscreen());
        if (shouldPause == pausedFullscreen) return;
        pausedFullscreen = shouldPause;
        if (pausedFullscreen) CancelAllStrokes();
        SyncStripWindows();
        StateChanged?.Invoke();
    }

    void OnForegroundEvent(nint hook, uint ev, nint hwnd, int obj, int child, uint tid, uint ms)
    {
        if (disposed || !config.Enabled) return;
        dispatcher.TryEnqueue(() =>
        {
            if (disposed || !config.Enabled || hostHwnd == 0) return;
            UpdateFullscreenPauseState();
            if (!pausedFullscreen && !pausedPen && !config.UseRawHidPassive)
                SetTimer(hostHwnd, TimerRearm, 180, 0);
        });
    }

    void CancelAllStrokes()
    {
        activeStroke.Live = false;
        activeStroke.Armed = false;
        rawTopStroke.Live = false;
        if (osdHwnd != 0) ShowWindow(osdHwnd, SW_HIDE);
        HideBackWave();
    }

    void NoteTopStart()
    {
        long now = Environment.TickCount64;
        if (topStarts == 0 || now - lastTopStartTick > 250)
            topStarts++;
        lastTopStartTick = now;
    }

    void TriggerTopFlyout()
    {
        if (isFlyoutVisible()) return;
        topOpens++;
        if (osdHwnd != 0) ShowWindow(osdHwnd, SW_HIDE);
        HideBackWave();
        dispatcher.TryEnqueue(() =>
        {
            if (!disposed) onOpenFlyout();
        });
        StateChanged?.Invoke();
    }

    void BeginActiveStroke(EdgeSide edge, uint contactId, int x, int y, uint tickMs)
    {
        FinishActiveStroke(allowFireBack: false);
        strokeForegroundHwnd = GetForegroundWindow();
        if (edge == EdgeSide.Top) NoteTopStart();
        activeStroke = EdgeGestureMath.BeginStroke(config, edge, contactId, x, y, tickMs);
    }

    void UpdateActiveStroke(uint contactId, int x, int y, uint tickMs)
    {
        bool wasFirst = !activeStroke.Moved;
        EdgeAction action = EdgeGestureMath.UpdateStroke(ref activeStroke, screen, config, contactId, x, y, tickMs, out int deltaFixed);
        if (action == EdgeAction.OpenFlyout)
        {
            TriggerTopFlyout();
            return;
        }
        if (action == EdgeAction.NavBack)
        {
            backArmed = activeStroke.Armed;
            backSide = activeStroke.Edge;
            if (config.ShowOsd)
            {
                if (wasFirst && osdHwnd != 0) ShowWindow(osdHwnd, SW_HIDE);
                ShowBackWave(y, activeStroke.InwardPx);
            }
            return;
        }
        if (!activeStroke.Live) HideBackWave();

        if (action != EdgeAction.Brightness && action != EdgeAction.Volume)
            return;

        if (wasFirst)
        {
            if (isFlyoutVisible()) dispatcher.TryEnqueue(() => onDismissFlyout());
            if (lastOsdSide != activeStroke.Edge && osdHwnd != 0) ShowWindow(osdHwnd, SW_HIDE);
            lastOsdSide = activeStroke.Edge;
            RequestHardwareRefresh(action);
        }
        RequestHardwareSet(action, deltaFixed);
        if (config.ShowOsd) ShowOsd(action);
    }

    void FinishActiveStroke(bool allowFireBack)
    {
        if (!allowFireBack) HideBackWave();
        else if (releasePull == 0 && backPull > 0 && backHwnd != 0 && IsWindowVisible(backHwnd))
        {
            releasePull = backPull;
            releaseStart = Environment.TickCount64;
            AnimateBackRelease();
        }
        bool fire = EdgeGestureMath.CompleteBackStroke(ref activeStroke);
        if (!fire || !allowFireBack) return;

        if (isFlyoutVisible())
        {
            dispatcher.TryEnqueue(() => onDismissFlyout());
            return;
        }

        nint fg = GetForegroundWindow();
        if (strokeForegroundHwnd == 0 || fg != strokeForegroundHwnd || fg == GetShellWindow())
            return;

        // Abort if any modifier key is physically held down.
        int[] mods = { 0x12, 0x11, 0x10, 0x5B, 0x5C, 0x25 };
        for (int i = 0; i < mods.Length; i++)
            if ((GetAsyncKeyState(mods[i]) & 0x8000) != 0)
                return;

        var binding = config.BackUseBrowserKey
            ? new ChordBinding { Vk = 0xA6, Extended = true }
            : new ChordBinding { Vk = 0x25, Extended = true, Modifiers = (uint)ChordMods.LAlt };

        if (KeySender.Send(binding, out _))
        {
            backTriggers++;
            StateChanged?.Invoke();
        }
    }

    void HandleStripPointer(nint hwnd, uint msg, nint w)
    {
        uint pointerId = (uint)(w & 0xFFFF);
        if (!GetPointerInfo(pointerId, out var pi) || (pi.PointerFlags & POINTER_FLAG_CANCELED) != 0)
        {
            if (pointerId == activeStroke.ContactId) FinishActiveStroke(false);
            return;
        }
        if (pi.PointerType != PT_TOUCH || !config.Enabled || config.UseRawHidPassive || pausedFullscreen || pausedPen)
            return;

        int x = pi.PtPixelLocation.X - originX;
        int y = pi.PtPixelLocation.Y - originY;

        if (msg == WM_POINTERDOWN)
        {
            if ((pi.PointerFlags & POINTER_FLAG_PRIMARY) == 0)
            {
                FinishActiveStroke(false);
                return;
            }
            EdgeSide side = hwnd == edgeHwnds[0] ? EdgeSide.Left
                : hwnd == edgeHwnds[1] ? EdgeSide.Right : EdgeSide.Top;
            BeginActiveStroke(side, pointerId, x, y, pi.DwTime);
        }
        else if (pointerId == activeStroke.ContactId && activeStroke.Live)
        {
            uint frameCount = 0;
            GetPointerFrameInfo(pointerId, ref frameCount, 0);
            if (frameCount > 1)
                FinishActiveStroke(false);
            else
                UpdateActiveStroke(pointerId, x, y, pi.DwTime);

            if (msg == WM_POINTERUP)
                FinishActiveStroke(true);
        }
    }

    void HandleRawInput(nint lParam)
    {
        if (!config.Enabled || (!rawTouchRegistered && !rawPenRegistered)) return;

        uint size = 0;
        if (GetRawInputData(lParam, RID_INPUT, null, ref size, (uint)sizeof(RAWINPUTHEADER)) != 0 || size == 0 || size > 8192)
            return;

        byte* buf = stackalloc byte[(int)size];
        if (GetRawInputData(lParam, RID_INPUT, buf, ref size, (uint)sizeof(RAWINPUTHEADER)) == uint.MaxValue)
            return;

        var hdr = *(RAWINPUTHEADER*)buf;
        if (hdr.Type != RIM_TYPEHID) return;

        bool isTouch = rawTouchDevice != 0 && hdr.Device == rawTouchDevice;
        bool isPen = rawPenDevice != 0 && hdr.Device == rawPenDevice;

        if (!isTouch && !isPen)
        {
            var di = new RID_DEVICE_INFO { CbSize = (uint)sizeof(RID_DEVICE_INFO) };
            uint diSize = (uint)sizeof(RID_DEVICE_INFO);
            if (GetRawInputDeviceInfoW(hdr.Device, RIDI_DEVICEINFO, ref di, ref diSize) == uint.MaxValue)
                return;
            if (di.VendorId != NovatekHidDecoder.VendorId || di.ProductId != NovatekHidDecoder.ProductId ||
                di.UsagePage != NovatekHidDecoder.DigitizerUsagePage)
                return;
            if (di.Usage == NovatekHidDecoder.TouchUsage) { rawTouchDevice = hdr.Device; isTouch = true; }
            else if (di.Usage == NovatekHidDecoder.PenUsage) { rawPenDevice = hdr.Device; isPen = true; }
            else return;
        }

        int hidOffset = sizeof(RAWINPUTHEADER);
        if (size < (uint)(hidOffset + 8)) return;
        uint sizeHid = *(uint*)(buf + hidOffset);
        uint count = *(uint*)(buf + hidOffset + 4);
        int payloadOffset = hidOffset + 8;
        if (sizeHid == 0 || count == 0 || (long)payloadOffset + (long)sizeHid * count > size)
            return;

        if (isPen)
        {
            for (uint i = 0; i < count; i++)
            {
                var slice = new ReadOnlySpan<byte>(buf + payloadOffset + (int)(i * sizeHid), (int)sizeHid);
                if (NovatekHidDecoder.TryDecodePenProximity(slice, out bool penActive) && penActive)
                {
                    if (!pausedPen)
                    {
                        pausedPen = true;
                        CancelAllStrokes();
                        SyncStripWindows();
                        StateChanged?.Invoke();
                    }
                    if (hostHwnd != 0) SetTimer(hostHwnd, TimerPenRearm, 1500, 0);
                }
            }
            return;
        }

        if (isTouch && sizeHid == NovatekHidDecoder.TouchReportLength)
        {
            uint now = GetMessageTime();
            for (uint i = 0; i < count; i++)
            {
                var slice = new ReadOnlySpan<byte>(buf + payloadOffset + (int)(i * sizeHid), (int)sizeHid);
                var pt = NovatekHidDecoder.DecodeTouchReport(slice, screen);
                if (pt.ContactCount < 0) continue;
                if (!rawTouchSeen && pt.ContactCount > 0)
                {
                    rawTouchSeen = true;
                    StateChanged?.Invoke();
                }
                if (config.UseRawHidPassive)
                {
                    if (!pausedFullscreen)
                        HandleRawPassiveTouch(pt, now);
                }
                else
                {
                    if (!pausedFullscreen && !pausedPen)
                        HandleRawTopBackup(pt, now);
                }
            }
        }
    }

    void HandleRawTopBackup(EdgeTouchPoint pt, uint now)
    {
        if (pt.ContactCount == 0)
        {
            rawTopDown = false;
            rawTopStroke.Live = false;
            return;
        }
        if (pt.ContactCount != 1 || isFlyoutVisible() || !config.TopEnabled)
        {
            rawTopDown = true;
            rawTopStroke.Live = false;
            return;
        }
        if (!rawTopDown)
        {
            rawTopDown = true;
            if (EdgeGestureMath.IsInTopRawZone(screen, config, pt.X, pt.Y))
            {
                NoteTopStart();
                rawTopStroke = EdgeGestureMath.BeginStroke(config, EdgeSide.Top, (uint)pt.ContactId, pt.X, pt.Y, now);
            }
        }
        else if (rawTopStroke.Live)
        {
            if (rawTopStroke.ContactId != (uint)pt.ContactId)
                rawTopStroke.Live = false;
            else if (EdgeGestureMath.UpdateStroke(ref rawTopStroke, screen, config, (uint)pt.ContactId, pt.X, pt.Y, now, out _) == EdgeAction.OpenFlyout)
                TriggerTopFlyout();
        }
    }

    void HandleRawPassiveTouch(EdgeTouchPoint pt, uint now)
    {
        if (pt.ContactCount == 0)
        {
            rawTouchDown = false;
            FinishActiveStroke(true);
            return;
        }
        if (pt.ContactCount != 1 || isFlyoutVisible())
        {
            FinishActiveStroke(false);
            rawTouchDown = true;
            return;
        }
        if (!rawTouchDown)
        {
            rawTouchDown = true;
            EdgeSide edge = EdgeGestureMath.HitTest(screen, config, pt.X, pt.Y);
            if (EdgeGestureMath.IsInTopRawZone(screen, config, pt.X, pt.Y))
                edge = EdgeSide.Top;
            BeginActiveStroke(edge, (uint)pt.ContactId, pt.X, pt.Y, now);
        }
        else if (activeStroke.ContactId != (uint)pt.ContactId)
        {
            FinishActiveStroke(false);
        }
        else if (activeStroke.Live)
        {
            UpdateActiveStroke((uint)pt.ContactId, pt.X, pt.Y, now);
        }
    }

    void ShowOverlayRect(nint hwnd, int x, int y, int w, int h)
    {
        if (hwnd == 0) return;
        if (!IsWindowVisible(hwnd) || accentDark != isDarkTheme()) RefreshAccent(isDarkTheme());
        SetWindowPos(hwnd, new nint(-1), x, y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        InvalidateRect(hwnd, 0, false);
    }

    void ShowOsd(EdgeAction channel)
    {
        if (osdHwnd == 0 || hostHwnd == 0) return;
        osdChannel = channel;
        SetTimer(hostHwnd, TimerFadeOsd, 960, 0);
        int ow = EdgeGestureMath.DipToPx(screen, OsdWidthDip);
        int oh = EdgeGestureMath.DipToPx(screen, OsdHeightDip);
        int pad = EdgeGestureMath.DipToPx(screen, 32);
        int x = lastOsdSide == EdgeSide.Left ? originX + pad : originX + screen.Width - pad - ow;
        int y = originY + (screen.Height - oh) / 2;
        ShowOverlayRect(osdHwnd, x, y, ow, oh);
    }

    void HideBackWave()
    {
        if (hostHwnd != 0 && releasePull > 0) KillTimer(hostHwnd, TimerBackRelease);
        releasePull = backPull = 0;
        if (backHwnd != 0 && IsWindowVisible(backHwnd)) ShowWindow(backHwnd, SW_HIDE);
    }

    void AnimateBackRelease()
    {
        if (releasePull <= 0 || backHwnd == 0 || hostHwnd == 0) return;
        float remaining = 1 - (Environment.TickCount64 - releaseStart) / (float)BackReleaseMs;
        if (remaining <= 0 || SetTimer(hostHwnd, TimerBackRelease, 15, 0) == 0)
        {
            HideBackWave();
            return;
        }
        backPull = releasePull * remaining * remaining;
        InvalidateRect(backHwnd, 0, false);
    }

    void ShowBackWave(int touchY, int inwardPx)
    {
        if (backHwnd == 0) return;
        if (inwardPx <= 0) { HideBackWave(); return; }
        int w = EdgeGestureMath.DipToPx(screen, 48);
        int h = Math.Min(screen.Height, EdgeGestureMath.DipToPx(screen, 156));
        int top = Math.Clamp(touchY - h / 2, 0, screen.Height - h);
        backCenter = Math.Clamp(touchY - top, h / 5, h - h / 5);
        float threshold = Math.Max(1, EdgeGestureMath.DipToPx(screen, config.BackDistanceDip));
        // Progressively resist overdrag. The actual navigation threshold stays in EdgeGestureMath.
        backPull = 1 - MathF.Exp(-1.65f * inwardPx / threshold);
        int x = backSide == EdgeSide.Left ? 0 : screen.Width - w;
        ShowOverlayRect(backHwnd, originX + x, originY + top, w, h);
    }

    static uint Rgb(int r, int g, int b) => (uint)(r | (g << 8) | (b << 16));

    const uint Exterior = 0x00ff00fe;
    const int Samples = 3;
    uint overlayAccent;
    bool accentDark;

    void RefreshAccent(bool dark)
    {
        try
        {
            var settings = new Windows.UI.ViewManagement.UISettings();
            var color = settings.GetColorValue(dark
                ? Windows.UI.ViewManagement.UIColorType.AccentLight2
                : Windows.UI.ViewManagement.UIColorType.AccentDark1);
            overlayAccent = Rgb(color.R, color.G, color.B);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            overlayAccent = dark ? Rgb(96, 205, 255) : Rgb(0, 103, 192);
        }
        accentDark = dark;
    }

    int Dip(int value) => EdgeGestureMath.DipToPx(screen, value) * Samples;

    void DrawGlyph(nint dc, string glyph, uint color, int size, int width, int height)
    {
        nint font = CreateFontW(-Dip(size), 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 4, 0, "Segoe Fluent Icons");
        nint old = SelectObject(dc, font);
        SetBkMode(dc, 1);
        SetTextColor(dc, color);
        RECT rect = new() { Right = width, Bottom = height };
        DrawTextW(dc, glyph, glyph.Length, ref rect, 0x25);
        SelectObject(dc, old);
        DeleteObject(font);
    }

    [DllImport("gdi32.dll")] static extern nint CreateDIBSection(nint dc, int* info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] static extern bool GdiFlush();
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(nint hwnd, nint dst, nint position,
        ref POINT size, nint src, ref POINT origin, uint key, ref uint blend, uint flags);

    // Compact into the top-left of the same top-down DIB. Each output pixel
    // precedes all unread samples. GDI leaves alpha undefined, so reserve
    // a background key so black accent pixels remain opaque.
    static void ResolveOverlay(uint* pixels, int stride, int height)
    {
        const int count = Samples * Samples;
        for (int y = 0; y < height; y += Samples)
        {
            uint* dst = pixels + y / Samples * stride;
            for (int x = 0; x < stride; x += Samples)
            {
                uint r = 0, g = 0, b = 0, alpha = 0;
                for (int j = 0; j < Samples; j++)
                {
                    uint* row = pixels + (y + j) * stride + x;
                    for (int i = 0; i < Samples; i++)
                    {
                        uint rgb = row[i] & 0xffffff;
                        if (rgb == Exterior) continue;
                        alpha += 255;
                        r += rgb >> 16;
                        g += (rgb >> 8) & 255;
                        b += rgb & 255;
                    }
                }
                // Average over the full footprint for premultiplied BGRA.
                *dst++ = ((alpha + count / 2) / count << 24) | ((r + count / 2) / count << 16)
                    | ((g + count / 2) / count << 8) | ((b + count / 2) / count);
            }
        }
    }

    void PaintOverlay(nint hwnd)
    {
        nint hdc = BeginPaint(hwnd, out var ps);
        if (hdc == 0) return;
        nint dc = 0, bmp = 0, previous = 0;
        try
        {
            if (!GetClientRect(hwnd, out RECT rc)) return;
            POINT size = new() { X = rc.Right, Y = rc.Bottom };
            if (size.X <= 0 || size.Y <= 0 || size.X > 1024 || size.Y > 2048) return;
            int w = size.X * Samples, h = size.Y * Samples;
            dc = CreateCompatibleDC(hdc);
            if (dc == 0) return;
            // BITMAPINFOHEADER, top-down 32-bit BI_RGB, one plane.
            int* info = stackalloc int[10] { 40, w, -h, (32 << 16) | 1, 0, 0, 0, 0, 0, 0 };
            bmp = CreateDIBSection(dc, info, 0, out var bits, 0, 0);
            if (bmp == 0 || bits == 0) return;
            previous = SelectObject(dc, bmp);
            if (previous == 0) return;
            new Span<uint>((void*)bits, w * h).Fill(Exterior);
            if (hwnd == backHwnd) DrawBackWave(dc, (uint*)bits, w, h);
            else DrawOsd(dc, w, h);
            GdiFlush();
            ResolveOverlay((uint*)bits, w, h);
            POINT origin = default;
            uint opacity = hwnd == backHwnd ? (uint)(Math.Min(1f, backPull * 3) * (backArmed ? 232 : 196)) : 236u;
            uint blend = (1u << 24) | (opacity << 16); // AC_SRC_ALPHA
            UpdateLayeredWindow(hwnd, 0, 0, ref size, dc, ref origin, 0, ref blend, 2);
        }
        finally
        {
            if (previous != 0) SelectObject(dc, previous);
            if (bmp != 0) DeleteObject(bmp);
            if (dc != 0) DeleteDC(dc);
            EndPaint(hwnd, ref ps);
        }
    }

    void DrawOsd(nint memDc, int w, int h)
    {
        bool dark = isDarkTheme();
        uint bg = CardFill(dark);
        uint border = CardStroke(dark);
        uint trackBg = dark ? Rgb(84, 84, 84) : Rgb(210, 210, 210);
        uint accent = overlayAccent;
        uint textCol = dark ? Rgb(220, 220, 220) : Rgb(58, 58, 58);

        nint bgBrush = CreateSolidBrush(bg);
        nint borderPen = CreatePen(0, Samples, border);
        nint oldBrush = SelectObject(memDc, bgBrush);
        nint oldPen = SelectObject(memDc, borderPen);
        int rad = Dip(16);
        RoundRect(memDc, 0, 0, w, h, rad, rad);

        int ch = osdChannel == EdgeAction.Brightness ? 0 : 1;
        int pct = EdgeGestureMath.FixedToPercent(levelFixed[ch], osdChannel);

        int padX = (w - Dip(10)) / 2;
        int trackTop = Dip(46);
        int trackBot = h - Dip(36);
        int trackH = Math.Max(4, trackBot - trackTop);
        int trackRad = Math.Max(4, w - 2 * padX);

        nint trkBrush = CreateSolidBrush(trackBg);
        nint nullPen = CreatePen(5, 0, 0);
        SelectObject(memDc, trkBrush);
        SelectObject(memDc, nullPen);
        RoundRect(memDc, padX, trackTop, w - padX, trackBot, trackRad, trackRad);

        int fillH = Math.Clamp(trackH * pct / 100, 0, trackH);
        if (fillH > 0)
        {
            nint accBrush = CreateSolidBrush(accent);
            SelectObject(memDc, accBrush);
            RoundRect(memDc, padX, trackBot - fillH, w - padX, trackBot, trackRad, trackRad);
            SelectObject(memDc, trkBrush);
            DeleteObject(accBrush);
        }

        string icon = osdChannel == EdgeAction.Brightness ? "\uE706"
            : pct == 0 ? "\uE74F" : pct < 34 ? "\uE993" : pct < 67 ? "\uE994" : "\uE995";
        DrawGlyph(memDc, icon, accent, 18, w, trackTop);
        SetTextColor(memDc, textCol);
        nint font = CreateFontW(-Dip(13), 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, 4, 0, "Segoe UI");
        nint oldFont = SelectObject(memDc, font);
        RECT botRc = new() { Left = 0, Top = trackBot, Right = w, Bottom = h - 4 * Samples };
        string valText = $"{pct}%";
        DrawTextW(memDc, valText, valText.Length, ref botRc, 0x25);

        SelectObject(memDc, oldFont);
        SelectObject(memDc, oldBrush);
        SelectObject(memDc, oldPen);
        DeleteObject(font);
        DeleteObject(trkBrush);
        DeleteObject(nullPen);
        DeleteObject(bgBrush);
        DeleteObject(borderPen);
    }

    static uint CardFill(bool dark) => dark ? Rgb(44, 44, 44) : Rgb(250, 250, 250);
    static uint CardStroke(bool dark) => dark ? Rgb(68, 68, 68) : Rgb(222, 222, 222);

    void DrawBackWave(nint dc, uint* pixels, int w, int h)
    {
        bool left = backSide == EdgeSide.Left;
        int center = backCenter * Samples;
        float depth = (w - Samples) * backPull;
        float reach = h * (0.29f + 0.21f * backPull);
        // A smooth taper meets the edge tangentially at both ends.
        for (int y = 0; y < h; y++)
        {
            float distance = y + 0.5f - center;
            float radius = Math.Min(reach, distance < 0 ? center : h - center);
            float u = Math.Abs(distance) / radius;
            if (u >= 1) continue;
            float t = 1 - u * u;
            int span = (int)(depth * t * t * t + 0.5f);
            new Span<uint>(pixels + y * w + (left ? 0 : w - span), span).Fill(0x202124);
        }

        float reveal = Math.Clamp((backPull - 0.35f) / 0.4f, 0, 1);
        if (reveal <= 0) return;
        int size = Dip(backArmed ? 16 : 14);
        int cx = (int)(depth * 0.54f);
        if (!left) cx = w - cx;
        int shade = (int)(32 + (backArmed ? 223 : 175) * reveal);
        nint font = CreateFontW(-size, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 4, 0, "Segoe Fluent Icons");
        nint old = SelectObject(dc, font);
        SetBkMode(dc, 1);
        SetTextColor(dc, Rgb(shade, shade, shade));
        RECT rect = new() { Left = cx - size, Right = cx + size, Top = center - size, Bottom = center + size };
        DrawTextW(dc, left ? "\uE76B" : "\uE76C", 1, ref rect, 0x25);
        SelectObject(dc, old);
        DeleteObject(font);
    }

    nint WindowProc(nint hwnd, uint msg, nint w, nint l)
    {
        if (hwnd == hostHwnd)
        {
            switch (msg)
            {
                case WM_DISPLAYCHANGE:
                case WM_DPICHANGED:
                case WM_POWERBROADCAST:
                    SetTimer(hostHwnd, TimerRebuild, 240, 0);
                    return 1;
                case WM_SETTINGCHANGE:
                    if ((uint)w == SPI_SETWORKAREA)
                        SetTimer(hostHwnd, TimerRebuild, 240, 0);
                    break;
                case WM_INPUT:
                    HandleRawInput(l);
                    break;
                case WM_INPUT_DEVICE_CHANGE:
                    rawTouchDevice = 0;
                    rawPenDevice = 0;
                    rawTouchDown = false;
                    rawTopDown = false;
                    FinishActiveStroke(false);
                    break;
                case WM_TIMER:
                    KillTimer(hostHwnd, (nuint)w);
                    if ((nuint)w == TimerBackRelease) AnimateBackRelease();
                    else if ((nuint)w == TimerFadeOsd)
                    {
                        if (osdHwnd != 0) ShowWindow(osdHwnd, SW_HIDE);
                    }
                    else if ((nuint)w == TimerRebuild)
                    {
                        RebuildLayout();
                    }
                    else if ((nuint)w == TimerRearm)
                    {
                        RaiseStripWindows();
                    }
                    else if ((nuint)w == TimerPenRearm)
                    {
                        if (pausedPen)
                        {
                            pausedPen = false;
                            SyncStripWindows();
                            StateChanged?.Invoke();
                        }
                    }
                    return 0;
            }
            return DefWindowProcW(hwnd, msg, w, l);
        }

        if (hwnd == osdHwnd)
        {
            if (msg == WM_ERASEBKGND) return 1;
            if (msg == WM_PAINT) { PaintOverlay(hwnd); return 0; }
            return DefWindowProcW(hwnd, msg, w, l);
        }

        if (hwnd == backHwnd)
        {
            if (msg == WM_ERASEBKGND) return 1;
            if (msg == WM_PAINT) { PaintOverlay(hwnd); return 0; }
            return DefWindowProcW(hwnd, msg, w, l);
        }

        // Edge strip windows
        switch (msg)
        {
            case WM_MOUSEACTIVATE:
                return MA_NOACTIVATE;
            case WM_POINTERACTIVATE:
                return PA_NOACTIVATE;
            case WM_POINTERDOWN:
            case WM_POINTERUPDATE:
            case WM_POINTERUP:
                HandleStripPointer(hwnd, msg, w);
                return 0;
            case WM_POINTERCAPTURECHANGED:
            case WM_CANCELMODE:
                // Capture loss after pointer-up must not interrupt the release animation.
                if (msg == WM_CANCELMODE || (activeStroke.Live && (uint)(w & 0xFFFF) == activeStroke.ContactId))
                    FinishActiveStroke(false);
                return 0;
        }
        return DefWindowProcW(hwnd, msg, w, l);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        DeactivateRuntime();
        if (classRegistered)
        {
            UnregisterClassW(ClassName, GetModuleHandleW(null));
            classRegistered = false;
        }
        hwSignal.Dispose();
        GC.KeepAlive(wndProc);
        GC.KeepAlive(fgProc);
    }
}
