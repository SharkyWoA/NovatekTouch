using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace ShengControlCenter;

internal enum EdgeSide
{
    Left = 0,
    Right = 1,
    Top = 2,
    None = 3,
}

internal enum EdgeAction
{
    Brightness = 0,
    Volume = 1,
    OpenFlyout = 2,
    NavBack = 3,
    Ignore = 4,
}

internal readonly record struct EdgeScreen(int Width, int Height, int Dpi, int Rotation);
internal readonly record struct EdgeRect(int X, int Y, int Width, int Height);
internal readonly record struct EdgeTouchPoint(int X, int Y, int ContactCount, int ContactId);

internal sealed class EdgeGestureConfig
{
    internal static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    static readonly UTF8Encoding Utf8NoBom = new(false);

    public int Version { get; set; } = 1;
    public bool Enabled { get; set; } = false;
    public bool LeftEnabled { get; set; } = true;
    public bool RightEnabled { get; set; } = true;
    public bool TopEnabled { get; set; } = true;
    public bool BackEnabled { get; set; } = true;
    public bool BackUseBrowserKey { get; set; } = false;
    public bool SwapLeftRight { get; set; } = false;
    public bool InvertSlide { get; set; } = false;
    public bool ShowOsd { get; set; } = true;
    public bool UseRawHidPassive { get; set; } = false;
    public bool PauseInFullscreen { get; set; } = true;
    public bool PauseOnPenProximity { get; set; } = true;
    public int StripWidthDip { get; set; } = 14;
    public int StripInsetDip { get; set; } = 0;
    public int SlopDip { get; set; } = 12;
    public int TravelPercent { get; set; } = 54;
    public int BackDistanceDip { get; set; } = 52;
    public bool DisableWinLeftEdge { get; set; } = false;
    public bool DisableWinRightEdge { get; set; } = false;

    internal static string DefaultConfigPath =>
        Path.Combine(GameDisplayConfig.DefaultDataDir, "edge_gestures.json");

    internal bool IsEdgeEnabled(EdgeSide edge) => edge switch
    {
        EdgeSide.Left => LeftEnabled,
        EdgeSide.Right => RightEnabled,
        EdgeSide.Top => TopEnabled,
        _ => false,
    };

    internal void EnsureDefaults()
    {
        if (Version <= 0) Version = 1;
        StripWidthDip = Math.Clamp(StripWidthDip, 8, 32);
        StripInsetDip = Math.Clamp(StripInsetDip, 0, 24);
        SlopDip = Math.Clamp(SlopDip, 6, 24);
        TravelPercent = Math.Clamp(TravelPercent, 25, 90);
        BackDistanceDip = Math.Clamp(BackDistanceDip, 28, 96);
    }

    internal EdgeGestureConfig Clone()
    {
        var copy = new EdgeGestureConfig
        {
            Version = Version,
            Enabled = Enabled,
            LeftEnabled = LeftEnabled,
            RightEnabled = RightEnabled,
            TopEnabled = TopEnabled,
            BackEnabled = BackEnabled,
            BackUseBrowserKey = BackUseBrowserKey,
            SwapLeftRight = SwapLeftRight,
            InvertSlide = InvertSlide,
            ShowOsd = ShowOsd,
            UseRawHidPassive = UseRawHidPassive,
            PauseInFullscreen = PauseInFullscreen,
            PauseOnPenProximity = PauseOnPenProximity,
            StripWidthDip = StripWidthDip,
            StripInsetDip = StripInsetDip,
            SlopDip = SlopDip,
            TravelPercent = TravelPercent,
            BackDistanceDip = BackDistanceDip,
            DisableWinLeftEdge = DisableWinLeftEdge,
            DisableWinRightEdge = DisableWinRightEdge,
        };
        copy.EnsureDefaults();
        return copy;
    }

    internal void ResetGestureTuning()
    {
        LeftEnabled = true;
        RightEnabled = true;
        TopEnabled = true;
        BackEnabled = true;
        BackUseBrowserKey = false;
        SwapLeftRight = false;
        InvertSlide = false;
        ShowOsd = true;
        UseRawHidPassive = false;
        PauseInFullscreen = true;
        PauseOnPenProximity = true;
        StripWidthDip = 14;
        StripInsetDip = 0;
        SlopDip = 12;
        TravelPercent = 54;
        BackDistanceDip = 52;
    }

    internal static EdgeGestureConfig Load(string path = null)
    {
        path ??= DefaultConfigPath;
        try
        {
            if (File.Exists(path))
            {
                string raw = File.ReadAllText(path, Encoding.UTF8);
                var cfg = JsonSerializer.Deserialize<EdgeGestureConfig>(raw, JsonOpts);
                if (cfg != null)
                {
                    cfg.EnsureDefaults();
                    return cfg;
                }
            }
        }
        catch { }
        var def = new EdgeGestureConfig();
        def.EnsureDefaults();
        return def;
    }

    internal void Save(string path = null)
    {
        path ??= DefaultConfigPath;
        EnsureDefaults();
        string dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = path + ".tmp";
        string json = JsonSerializer.Serialize(this, JsonOpts);
        File.WriteAllText(tmp, json, Utf8NoBom);
        File.Move(tmp, path, overwrite: true);
    }
}

internal struct EdgeStroke
{
    internal uint ContactId;
    internal uint StartTickMs;
    internal EdgeSide Edge;
    internal int AnchorX;
    internal int AnchorY;
    internal bool Live;
    internal bool Moved;
    internal EdgeAction Action;
    internal bool Armed;
    internal int InwardPx;
}

internal static class EdgeGestureMath
{
    internal const int FixedScale = 1000;
    internal const int MinBrightnessFixed = 1000;
    internal const int MinVolumeFixed = 0;
    internal const int MaxPercentFixed = 100000;

    internal static int DipToPx(EdgeScreen screen, int dip)
    {
        int dpi = screen.Dpi > 0 ? screen.Dpi : 96;
        return (dip * dpi + 48) / 96;
    }

    internal static EdgeRect ComputeStripRect(EdgeScreen screen, EdgeGestureConfig cfg, EdgeSide edge)
    {
        if (screen.Width <= 0 || screen.Height <= 0)
            return default;
        int widthPx = DipToPx(screen, Math.Clamp(cfg.StripWidthDip, 8, 32));
        int insetPx = DipToPx(screen, Math.Clamp(cfg.StripInsetDip, 0, 24));
        int marginY = screen.Height / 10;
        if (edge == EdgeSide.Top)
        {
            int marginX = screen.Width / 12;
            int topH = DipToPx(screen, Math.Clamp(cfg.StripWidthDip, 18, 32));
            return new EdgeRect(marginX, 0, Math.Max(1, screen.Width - 2 * marginX), Math.Max(1, topH));
        }
        int x = edge == EdgeSide.Left ? insetPx : Math.Max(0, screen.Width - widthPx - insetPx);
        return new EdgeRect(x, marginY, Math.Max(1, widthPx), Math.Max(1, screen.Height - 2 * marginY));
    }

    internal static EdgeSide HitTest(EdgeScreen screen, EdgeGestureConfig cfg, int x, int y)
    {
        for (int i = 0; i < 3; i++)
        {
            var side = (EdgeSide)i;
            if (!cfg.IsEdgeEnabled(side)) continue;
            var r = ComputeStripRect(screen, cfg, side);
            if (x >= r.X && x < r.X + r.Width && y >= r.Y && y < r.Y + r.Height)
                return side;
        }
        return EdgeSide.None;
    }

    internal static bool IsInTopRawZone(EdgeScreen screen, EdgeGestureConfig cfg, int x, int y)
    {
        if (!cfg.TopEnabled || screen.Width <= 0 || screen.Height <= 0) return false;
        int marginX = screen.Width / 12;
        int zoneH = DipToPx(screen, 32);
        return x >= marginX && x < screen.Width - marginX && y >= 0 && y < zoneH;
    }

    internal static EdgeStroke BeginStroke(EdgeGestureConfig cfg, EdgeSide edge, uint contactId, int x, int y, uint tickMs)
    {
        bool enabled = edge != EdgeSide.None && cfg.IsEdgeEnabled(edge);
        EdgeAction action = EdgeAction.Ignore;
        if (edge == EdgeSide.Top)
            action = EdgeAction.OpenFlyout;
        else if (edge == EdgeSide.Left)
            action = cfg.SwapLeftRight ? EdgeAction.Volume : EdgeAction.Brightness;
        else if (edge == EdgeSide.Right)
            action = cfg.SwapLeftRight ? EdgeAction.Brightness : EdgeAction.Volume;

        return new EdgeStroke
        {
            ContactId = contactId,
            StartTickMs = tickMs,
            Edge = edge,
            AnchorX = x,
            AnchorY = y,
            Live = enabled,
            Moved = false,
            Action = action,
            Armed = false,
            InwardPx = 0,
        };
    }

    // Returns action for this pointer update; deltaFixed is signed 1/1000 percentage points.
    internal static EdgeAction UpdateStroke(
        ref EdgeStroke stroke,
        EdgeScreen screen,
        EdgeGestureConfig cfg,
        uint contactId,
        int x,
        int y,
        uint tickMs,
        out int deltaFixed)
    {
        deltaFixed = 0;
        if (!stroke.Live || contactId != stroke.ContactId)
            return EdgeAction.Ignore;

        uint elapsed = unchecked(tickMs - stroke.StartTickMs);
        if (!stroke.Moved && elapsed > 800u)
        {
            stroke.Live = false;
            return EdgeAction.Ignore;
        }

        int dx = Math.Abs(x - stroke.AnchorX);
        int dyUp = stroke.AnchorY - y;
        int slopPx = DipToPx(screen, cfg.SlopDip);

        if (stroke.Edge == EdgeSide.Top)
        {
            int down = -dyUp;
            if (down < -DipToPx(screen, 10) || (dx > DipToPx(screen, 25) && dx * 2 > Math.Abs(down) * 3))
            {
                stroke.Live = false;
                return EdgeAction.Ignore;
            }
            if (down >= DipToPx(screen, 26) && down >= dx)
            {
                stroke.Live = false;
                return EdgeAction.OpenFlyout;
            }
            return EdgeAction.Ignore;
        }

        int inward = stroke.Edge == EdgeSide.Left ? (x - stroke.AnchorX) : (stroke.AnchorX - x);
        if (!stroke.Moved)
        {
            int lockPx = DipToPx(screen, Math.Clamp(cfg.SlopDip, 8, 16));
            if (cfg.BackEnabled && inward >= lockPx && 4 * inward >= 5 * Math.Abs(dyUp))
            {
                stroke.Action = EdgeAction.NavBack;
                stroke.Moved = true;
            }
            else if (Math.Abs(dyUp) >= slopPx && 2 * Math.Abs(dyUp) >= 3 * dx)
            {
                stroke.Moved = true;
                dyUp -= dyUp < 0 ? -slopPx : slopPx;
            }
            else
            {
                if ((dx >= lockPx && (!cfg.BackEnabled || inward < 0) && dx >= Math.Abs(dyUp)) ||
                    (dx > DipToPx(screen, 48) && Math.Abs(dyUp) > DipToPx(screen, 48)))
                {
                    stroke.Live = false;
                }
                return EdgeAction.Ignore;
            }
        }

        if (stroke.Action == EdgeAction.NavBack)
        {
            stroke.InwardPx = Math.Clamp(inward, 0, Math.Max(0, screen.Width));
            int backThreshold = DipToPx(screen, cfg.BackDistanceDip);
            stroke.Armed = inward >= backThreshold && inward >= Math.Abs(dyUp);
            if (elapsed > 3000u || Math.Abs(dyUp) > DipToPx(screen, 115))
            {
                stroke.Live = false;
                stroke.Armed = false;
                return EdgeAction.Ignore;
            }
            return EdgeAction.NavBack;
        }

        if (dx > DipToPx(screen, 80))
        {
            stroke.Live = false;
            return EdgeAction.Ignore;
        }

        stroke.AnchorY = y;
        int travelPx = Math.Clamp(screen.Height * Math.Clamp(cfg.TravelPercent, 25, 90) / 100, 1, Math.Max(1, screen.Height));
        int clampedDy = Math.Clamp(dyUp, -travelPx, travelPx);
        int rawDelta = (int)((long)clampedDy * MaxPercentFixed / travelPx);
        deltaFixed = cfg.InvertSlide ? -rawDelta : rawDelta;
        return stroke.Action;
    }

    internal static bool CompleteBackStroke(ref EdgeStroke stroke)
    {
        bool fire = stroke.Live && stroke.Action == EdgeAction.NavBack && stroke.Armed;
        stroke.Live = false;
        stroke.Armed = false;
        return fire;
    }

    internal static int ApplyFixedDelta(int currentFixed, int deltaFixed, EdgeAction channel)
    {
        int min = channel == EdgeAction.Brightness ? MinBrightnessFixed : MinVolumeFixed;
        return Math.Clamp(currentFixed + deltaFixed, min, MaxPercentFixed);
    }

    internal static int FixedToPercent(int fixedVal, EdgeAction channel)
    {
        int min = channel == EdgeAction.Brightness ? 1 : 0;
        return Math.Clamp((fixedVal + 500) / FixedScale, min, 100);
    }
}

// Matches NovatekTouch.c (VID 0x0603, PID 0x3653):
//   Collection 1 (0x0D:0x04): Report ID 0x01, 64 bytes, 10 parallel contacts (x:0..30479, y:0..20319)
//   Collection 5 (0x0D:0x02): Report ID 0x0A, Focus Pen (bit0=Tip, bit1=InRange)
internal static class NovatekHidDecoder
{
    internal const uint VendorId = 0x0603u;
    internal const uint ProductId = 0x3653u;
    internal const ushort DigitizerUsagePage = 0x0D;
    internal const ushort TouchUsage = 0x04;
    internal const ushort PenUsage = 0x02;
    internal const byte TouchReportId = 0x01;
    internal const byte PenReportId = 0x0A;
    internal const int TouchReportLength = 64;
    internal const int MaxLogicalX = 30479;
    internal const int MaxLogicalY = 20319;

    internal static EdgeTouchPoint DecodeTouchReport(ReadOnlySpan<byte> report, EdgeScreen screen)
    {
        if (report.Length != TouchReportLength || report[0] != TouchReportId || report[63] > 10 ||
            screen.Width <= 1 || screen.Height <= 1)
            return new EdgeTouchPoint(0, 0, -1, 0);

        int count = 0;
        int lastId = 0;
        int mappedX = 0;
        int mappedY = 0;
        int n = report[63];

        for (int i = 0; i < n; i++)
        {
            int off = 1 + 6 * i;
            byte flags = report[off];
            if ((flags & 1) == 0) continue; // Tip not down
            int lx = report[off + 2] | (report[off + 3] << 8);
            int ly = report[off + 4] | (report[off + 5] << 8);
            if ((flags & 7) != 7 || lx > MaxLogicalX || ly > MaxLogicalY)
                return new EdgeTouchPoint(0, 0, -1, 0);

            lastId = report[off + 1];
            count++;

            int a, b;
            if ((screen.Rotation & 1) != 0)
            {
                a = ly * (screen.Width - 1) / MaxLogicalY;
                b = lx * (screen.Height - 1) / MaxLogicalX;
            }
            else
            {
                a = lx * (screen.Width - 1) / MaxLogicalX;
                b = ly * (screen.Height - 1) / MaxLogicalY;
            }
            mappedX = (screen.Rotation == 1 || screen.Rotation == 2) ? (screen.Width - 1 - a) : a;
            mappedY = screen.Rotation >= 2 ? (screen.Height - 1 - b) : b;
        }
        return new EdgeTouchPoint(mappedX, mappedY, count, lastId);
    }

    internal static bool TryDecodePenProximity(ReadOnlySpan<byte> report, out bool penActive)
    {
        penActive = false;
        if (report.Length < 2 || report[0] != PenReportId)
            return false;
        // bit 0 = Tip Switch, bit 1 = In Range
        penActive = (report[1] & 0x03) != 0;
        return true;
    }
}

internal interface IEdgeRegistryStore
{
    bool TryReadDword(string subKey, string valueName, out uint? value, out int error);
    int WriteDword(string subKey, string valueName, uint? value);
}

internal sealed class Win32HkcuEdgeRegistryStore : IEdgeRegistryStore
{
    public bool TryReadDword(string subKey, string valueName, out uint? value, out int error)
    {
        value = null;
        error = 0;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: false);
            if (key == null) return true;
            object raw = key.GetValue(valueName);
            if (raw == null) return true;
            if (raw is int i)
            {
                value = unchecked((uint)i);
                return true;
            }
            error = 13; // ERROR_INVALID_DATA
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            error = 5;
            return false;
        }
        catch
        {
            error = 31;
            return false;
        }
    }

    public int WriteDword(string subKey, string valueName, uint? value)
    {
        try
        {
            if (!value.HasValue)
            {
                using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: true);
                if (key == null) return 0;
                key.DeleteValue(valueName, throwOnMissingValue: false);
                return 0;
            }
            using var writeKey = Registry.CurrentUser.CreateSubKey(subKey, writable: true);
            if (writeKey == null) return 5;
            writeKey.SetValue(valueName, unchecked((int)value.Value), RegistryValueKind.DWord);
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return 5;
        }
        catch
        {
            return 29;
        }
    }
}

// Safely manages optional HKCU suppression of Windows left/right touch edge swipes.
// Saves original values (including "absent" state) before writing 0 and restores cleanly.
internal sealed class WindowsEdgeSwipeManager
{
    internal const string WispTouchKey = @"Software\Microsoft\Wisp\Touch";
    internal const string CurrentTouchKey = @"Software\Microsoft\Windows\CurrentVersion\Touch";
    internal const string BackupKey = @"Software\WinSheng\EdgeGestures";
    internal const uint AbsentSentinel = 2u;
    const uint BackupMagicMask = 0xFFFFFF00u;
    const uint BackupMagic = 0x53450000u;

    static readonly (string Key, string Name)[] Slots =
    {
        (WispTouchKey, "Left_Edgy_Enabled"),
        (WispTouchKey, "Right_Edgy_Enabled"),
        (CurrentTouchKey, "EnableC2DEdgyGesture"),
        (BackupKey, "RestoreLeft"),
        (BackupKey, "RestoreRight"),
    };

    readonly IEdgeRegistryStore store;

    internal WindowsEdgeSwipeManager(IEdgeRegistryStore store = null)
    {
        this.store = store ?? new Win32HkcuEdgeRegistryStore();
    }

    int ReadSlot(int idx, out uint encoded)
    {
        encoded = AbsentSentinel;
        if (!store.TryReadDword(Slots[idx].Key, Slots[idx].Name, out uint? raw, out int err))
            return err;
        if (!raw.HasValue)
        {
            encoded = AbsentSentinel;
            return 0;
        }
        uint v = raw.Value;
        if (idx < 3 && v > 1u) return 13;
        if (idx >= 3 && ((v & BackupMagicMask) != BackupMagic || (v & 0xFu) > 2u || ((v >> 4) & 0xFu) > 2u))
            return 13;
        encoded = v;
        return 0;
    }

    int WriteSlot(int idx, uint encoded)
    {
        uint? payload = encoded == AbsentSentinel ? null : encoded;
        return store.WriteDword(Slots[idx].Key, Slots[idx].Name, payload);
    }

    internal bool TryQueryManagedState(out bool leftManaged, out bool rightManaged)
    {
        leftManaged = false;
        rightManaged = false;
        if (ReadSlot(3, out uint lBak) != 0 || ReadSlot(4, out uint rBak) != 0)
            return false;
        leftManaged = lBak != AbsentSentinel;
        rightManaged = rBak != AbsentSentinel;
        return true;
    }

    internal int Apply(bool disableLeft, bool disableRight, out bool systemChanged)
    {
        systemChanged = false;
        uint[] oldVals = new uint[5];
        uint[] targetVals = new uint[5];
        int[] writeOrder = new int[5];
        int count = 0;

        for (int i = 0; i < 5; i++)
        {
            int err = ReadSlot(i, out oldVals[i]);
            if (err != 0) return err;
            targetVals[i] = oldVals[i];
        }

        for (int side = 0; side < 2; side++)
        {
            bool disable = side == 0 ? disableLeft : disableRight;
            int first = side == 0 ? 0 : 1;
            int last = side == 0 ? 0 : 2;
            int backupIdx = 3 + side;

            if (disable)
            {
                if (oldVals[backupIdx] == AbsentSentinel)
                {
                    uint token = BackupMagic | (oldVals[first] & 0xFu);
                    if (side == 1) token |= (oldVals[2] & 0xFu) << 4;
                    targetVals[backupIdx] = token;
                    writeOrder[count++] = backupIdx;
                }
                for (int s = first; s <= last; s++)
                {
                    if (oldVals[s] != 0u)
                    {
                        targetVals[s] = 0u;
                        writeOrder[count++] = s;
                    }
                }
            }
            else if (oldVals[backupIdx] != AbsentSentinel)
            {
                for (int s = first; s <= last; s++)
                {
                    if (oldVals[s] == 0u)
                    {
                        uint orig = (oldVals[backupIdx] >> (4 * (s - first))) & 0xFu;
                        if (orig != oldVals[s])
                        {
                            targetVals[s] = orig;
                            writeOrder[count++] = s;
                        }
                    }
                }
                targetVals[backupIdx] = AbsentSentinel;
                writeOrder[count++] = backupIdx;
            }
        }

        for (int i = 0; i < count; i++)
        {
            int slot = writeOrder[i];
            int err = WriteSlot(slot, targetVals[slot]);
            if (err != 0)
            {
                for (int r = i - 1; r >= 0; r--)
                    WriteSlot(writeOrder[r], oldVals[writeOrder[r]]);
                systemChanged = false;
                return err;
            }
            if (slot < 3) systemChanged = true;
        }
        return 0;
    }
}

// Lightweight native COM controller for WMI internal display brightness (DISPLAY\XMI6500\ preferred)
// and CoreAudio default multimedia output volume (scalar, preserving mute state).
internal sealed unsafe class EdgeHardwareController : IDisposable
{
    static readonly Guid ClsidWbemLocator = new("4590F811-1D3A-11D0-891F-00AA004B2E24");
    static readonly Guid IidWbemLocator = new("DC12A687-737F-11CF-884D-00AA004B2E24");
    static readonly Guid ClsidMmDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    static readonly Guid IidMmDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    static readonly Guid IidAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct NativeVariant
    {
        [FieldOffset(0)] public ushort Vt;
        [FieldOffset(8)] public byte ByteVal;
        [FieldOffset(8)] public short BoolVal;
        [FieldOffset(8)] public int IntVal;
        [FieldOffset(8)] public uint UIntVal;
        [FieldOffset(8)] public nint PtrVal;
    }

    const ushort VtEmpty = 0;
    const ushort VtI4 = 3;
    const ushort VtBstr = 8;
    const ushort VtBool = 11;
    const ushort VtUi1 = 17;
    const ushort VtUi4 = 19;
    const uint ClsctxInprocServer = 1u;
    const int WbemFlagForwardOnly = 0x20;
    const int WbemFlagReturnImmediately = 0x10;
    const int WbemFlagConnectUseMaxWait = 0x80;

    [DllImport("ole32.dll")]
    static extern int CoInitializeEx(nint reserved, uint coInit);
    [DllImport("ole32.dll")]
    static extern void CoUninitialize();
    [DllImport("ole32.dll")]
    static extern int CoCreateInstance(ref Guid rclsid, nint outer, uint clsCtx, ref Guid riid, out nint ppv);
    [DllImport("ole32.dll")]
    static extern int CoSetProxyBlanket(nint proxy, uint authnSvc, uint authzSvc, nint serverPrinc,
        uint authnLevel, uint impLevel, nint authInfo, uint caps);
    [DllImport("oleaut32.dll")]
    static extern int VariantClear(ref NativeVariant v);
    [DllImport("oleaut32.dll", CharSet = CharSet.Unicode)]
    static extern nint SysAllocString(string s);
    [DllImport("oleaut32.dll")]
    static extern void SysFreeString(nint bstr);

    nint wbemServices;
    nint wbemParams;
    nint wbemPathBstr;
    nint wbemMethodBstr;
    nint mmEnumerator;
    nint audioEndpoint;
    bool shengPanel;
    bool comOwned;

    static void ReleaseCom(ref nint ptr)
    {
        if (ptr == 0) return;
        var vtbl = *(nint**)ptr;
        var rel = (delegate* unmanaged[Stdcall]<nint, uint>)vtbl[2];
        rel(ptr);
        ptr = 0;
    }

    static void FreeBstr(ref nint bstr)
    {
        if (bstr == 0) return;
        SysFreeString(bstr);
        bstr = 0;
    }

    internal void EnsureComInitialized()
    {
        if (comOwned) return;
        int hr = CoInitializeEx(0, 2u); // COINIT_APARTMENTTHREADED
        if (hr >= 0) comOwned = true;
    }

    int ConnectWmi()
    {
        if (wbemServices != 0) return 0;
        EnsureComInitialized();
        Guid clsid = ClsidWbemLocator;
        Guid iid = IidWbemLocator;
        int hr = CoCreateInstance(ref clsid, 0, ClsctxInprocServer, ref iid, out nint locator);
        if (hr < 0) return hr;
        nint ns = SysAllocString(@"ROOT\WMI");
        try
        {
            var vtbl = *(nint**)locator;
            var connect = (delegate* unmanaged[Stdcall]<nint, nint, nint, nint, nint, int, nint, nint, out nint, int>)vtbl[3];
            hr = connect(locator, ns, 0, 0, 0, WbemFlagConnectUseMaxWait, 0, 0, out wbemServices);
            if (hr < 0) return hr;
            // RPC_C_AUTHN_WINNT=10, RPC_C_AUTHN_LEVEL_CALL=3, RPC_C_IMP_LEVEL_IMPERSONATE=3
            hr = CoSetProxyBlanket(wbemServices, 10u, 0u, 0, 3u, 3u, 0, 0u);
            if (hr < 0) ReleaseCom(ref wbemServices);
            return hr;
        }
        finally
        {
            SysFreeString(ns);
            ReleaseCom(ref locator);
        }
    }

    static int WbemGet(nint obj, string prop, out NativeVariant val)
    {
        val = default;
        var vtbl = *(nint**)obj;
        var fn = (delegate* unmanaged[Stdcall]<nint, char*, int, out NativeVariant, nint, nint, int>)vtbl[4];
        fixed (char* pName = prop)
            return fn(obj, pName, 0, out val, 0, 0);
    }

    static int WbemPut(nint obj, string prop, ref NativeVariant val)
    {
        var vtbl = *(nint**)obj;
        var fn = (delegate* unmanaged[Stdcall]<nint, char*, int, ref NativeVariant, int, int>)vtbl[5];
        fixed (char* pName = prop)
            return fn(obj, pName, 0, ref val, 0);
    }

    internal bool TryReadBrightness(out int percent, out bool isSheng, out int hr)
    {
        percent = 0;
        isSheng = false;
        shengPanel = false;
        ReleaseCom(ref wbemParams);
        FreeBstr(ref wbemPathBstr);
        if (wbemMethodBstr == 0) wbemMethodBstr = SysAllocString("WmiSetBrightness");

        hr = ConnectWmi();
        if (hr < 0) return false;

        nint bClass = SysAllocString("WmiMonitorBrightness");
        nint bMethods = SysAllocString("WmiMonitorBrightnessMethods");
        nint enumObj = 0;
        nint row = 0;
        nint cls = 0;
        nint sig = 0;
        string matchedInstance = null;
        int candidates = 0;

        try
        {
            var svcVtbl = *(nint**)wbemServices;
            var createEnum = (delegate* unmanaged[Stdcall]<nint, nint, int, nint, out nint, int>)svcVtbl[18];
            hr = createEnum(wbemServices, bClass, WbemFlagForwardOnly | WbemFlagReturnImmediately, 0, out enumObj);
            if (hr < 0) return false;

            var enumVtbl = *(nint**)enumObj;
            var nextFn = (delegate* unmanaged[Stdcall]<nint, int, uint, out nint, out uint, int>)enumVtbl[4];

            while (true)
            {
                hr = nextFn(enumObj, 1500, 1u, out row, out uint returned);
                if (hr == 0x00040004) { hr = unchecked((int)0x800705B4); return false; } // WBEM_S_TIMEDOUT
                if (hr < 0) return false;
                if (returned == 0 || row == 0) break;

                NativeVariant vId = default, vAct = default, vBri = default;
                try
                {
                    if (WbemGet(row, "InstanceName", out vId) >= 0 &&
                        WbemGet(row, "Active", out vAct) >= 0 &&
                        WbemGet(row, "CurrentBrightness", out vBri) >= 0 &&
                        vId.Vt == VtBstr && vId.PtrVal != 0 &&
                        vAct.Vt == VtBool && vAct.BoolVal != 0 &&
                        vBri.Vt == VtUi1 && vBri.ByteVal <= 100)
                    {
                        string inst = Marshal.PtrToStringBSTR(vId.PtrVal);
                        candidates++;
                        bool matchSheng = inst.StartsWith(@"DISPLAY\XMI6500\", StringComparison.OrdinalIgnoreCase);
                        if (matchSheng || matchedInstance == null)
                        {
                            matchedInstance = inst;
                            percent = vBri.ByteVal;
                            shengPanel = matchSheng;
                        }
                    }
                }
                finally
                {
                    VariantClear(ref vId);
                    VariantClear(ref vAct);
                    VariantClear(ref vBri);
                    ReleaseCom(ref row);
                }
                if (shengPanel) break;
            }
            ReleaseCom(ref enumObj);

            if (string.IsNullOrEmpty(matchedInstance) || (!shengPanel && candidates != 1))
            {
                hr = unchecked((int)0x80070490); // ERROR_NOT_FOUND
                return false;
            }
            isSheng = shengPanel;

            // Find matching WmiMonitorBrightnessMethods instance path
            hr = createEnum(wbemServices, bMethods, WbemFlagForwardOnly | WbemFlagReturnImmediately, 0, out enumObj);
            if (hr < 0) return false;
            enumVtbl = *(nint**)enumObj;
            nextFn = (delegate* unmanaged[Stdcall]<nint, int, uint, out nint, out uint, int>)enumVtbl[4];

            while (true)
            {
                hr = nextFn(enumObj, 1500, 1u, out row, out uint returned);
                if (hr < 0 || returned == 0 || row == 0)
                {
                    hr = hr < 0 ? hr : unchecked((int)0x80070490);
                    return false;
                }
                NativeVariant vId = default, vPath = default;
                try
                {
                    if (WbemGet(row, "InstanceName", out vId) >= 0 &&
                        vId.Vt == VtBstr && vId.PtrVal != 0 &&
                        string.Equals(Marshal.PtrToStringBSTR(vId.PtrVal), matchedInstance, StringComparison.OrdinalIgnoreCase))
                    {
                        hr = WbemGet(row, "__PATH", out vPath);
                        if (hr < 0 || vPath.Vt != VtBstr || vPath.PtrVal == 0)
                        {
                            hr = hr < 0 ? hr : unchecked((int)0x80004005);
                            return false;
                        }
                        wbemPathBstr = SysAllocString(Marshal.PtrToStringBSTR(vPath.PtrVal));
                        break;
                    }
                }
                finally
                {
                    VariantClear(ref vId);
                    VariantClear(ref vPath);
                    ReleaseCom(ref row);
                }
            }
            ReleaseCom(ref enumObj);

            var getObj = (delegate* unmanaged[Stdcall]<nint, nint, int, nint, out nint, nint, int>)svcVtbl[6];
            hr = getObj(wbemServices, bMethods, 0, 0, out cls, 0);
            if (hr < 0 || cls == 0) return false;

            var clsVtbl = *(nint**)cls;
            var getMethod = (delegate* unmanaged[Stdcall]<nint, char*, int, out nint, nint, int>)clsVtbl[19];
            fixed (char* pMethod = "WmiSetBrightness")
                hr = getMethod(cls, pMethod, 0, out sig, 0);
            if (hr < 0 || sig == 0) return false;

            var sigVtbl = *(nint**)sig;
            var spawn = (delegate* unmanaged[Stdcall]<nint, int, out nint, int>)sigVtbl[15];
            hr = spawn(sig, 0, out wbemParams);
            if (hr < 0 || wbemParams == 0) return false;

            var vTimeout = new NativeVariant { Vt = VtI4, IntVal = 0 };
            hr = WbemPut(wbemParams, "Timeout", ref vTimeout);
            return hr >= 0;
        }
        finally
        {
            SysFreeString(bClass);
            SysFreeString(bMethods);
            ReleaseCom(ref row);
            ReleaseCom(ref enumObj);
            ReleaseCom(ref sig);
            ReleaseCom(ref cls);
        }
    }

    internal bool TrySetBrightness(int percent, out int hr)
    {
        percent = Math.Clamp(percent, 1, 100);
        if (wbemServices == 0 || wbemParams == 0 || wbemPathBstr == 0)
        {
            if (!TryReadBrightness(out _, out _, out hr)) return false;
        }
        var vBri = new NativeVariant { Vt = VtUi1, ByteVal = (byte)percent };
        hr = WbemPut(wbemParams, "Brightness", ref vBri);
        if (hr < 0) return false;

        nint outObj = 0;
        try
        {
            var svcVtbl = *(nint**)wbemServices;
            var exec = (delegate* unmanaged[Stdcall]<nint, nint, nint, int, nint, nint, out nint, nint, int>)svcVtbl[24];
            hr = exec(wbemServices, wbemPathBstr, wbemMethodBstr, 0, 0, wbemParams, out outObj, 0);
            if (hr < 0)
            {
                // Invalidate cached WMI handles so next gesture reconnects cleanly.
                ReleaseCom(ref wbemParams);
                ReleaseCom(ref wbemServices);
                return false;
            }
            if (outObj != 0)
            {
                NativeVariant rv = default;
                try
                {
                    int rhr = WbemGet(outObj, "ReturnValue", out rv);
                    if (rhr >= 0 && (rv.Vt == VtI4 || rv.Vt == VtUi4) && rv.UIntVal != 0)
                    {
                        hr = unchecked((int)(0x80070000u | (rv.UIntVal & 0xFFFFu)));
                        return false;
                    }
                }
                finally
                {
                    VariantClear(ref rv);
                }
            }
            return true;
        }
        finally
        {
            ReleaseCom(ref outObj);
        }
    }

    internal bool TryReadVolume(out int percent, out bool muted, out int hr)
    {
        percent = 0;
        muted = false;
        EnsureComInitialized();
        ReleaseCom(ref audioEndpoint);

        if (mmEnumerator == 0)
        {
            Guid clsid = ClsidMmDeviceEnumerator;
            Guid iid = IidMmDeviceEnumerator;
            hr = CoCreateInstance(ref clsid, 0, ClsctxInprocServer, ref iid, out mmEnumerator);
            if (hr < 0 || mmEnumerator == 0) return false;
        }

        nint device = 0;
        try
        {
            var enumVtbl = *(nint**)mmEnumerator;
            var getDefault = (delegate* unmanaged[Stdcall]<nint, int, int, out nint, int>)enumVtbl[4];
            hr = getDefault(mmEnumerator, 0, 1, out device); // eRender=0, eMultimedia=1
            if (hr < 0 || device == 0) return false;

            Guid volIid = IidAudioEndpointVolume;
            var devVtbl = *(nint**)device;
            var activate = (delegate* unmanaged[Stdcall]<nint, ref Guid, uint, nint, out nint, int>)devVtbl[3];
            hr = activate(device, ref volIid, ClsctxInprocServer, 0, out audioEndpoint);
            if (hr < 0 || audioEndpoint == 0) return false;

            var volVtbl = *(nint**)audioEndpoint;
            var getScalar = (delegate* unmanaged[Stdcall]<nint, out float, int>)volVtbl[9];
            hr = getScalar(audioEndpoint, out float scalar);
            if (hr < 0) return false;
            percent = Math.Clamp((int)Math.Round(scalar * 100f), 0, 100);

            var getMute = (delegate* unmanaged[Stdcall]<nint, out int, int>)volVtbl[15];
            if (getMute(audioEndpoint, out int m) >= 0) muted = m != 0;
            return true;
        }
        finally
        {
            ReleaseCom(ref device);
        }
    }

    internal bool TrySetVolume(int percent, out int hr)
    {
        percent = Math.Clamp(percent, 0, 100);
        if (audioEndpoint == 0)
        {
            if (!TryReadVolume(out _, out _, out hr)) return false;
        }
        Guid ctx = Guid.Empty;
        var volVtbl = *(nint**)audioEndpoint;
        var setScalar = (delegate* unmanaged[Stdcall]<nint, float, ref Guid, int>)volVtbl[7];
        hr = setScalar(audioEndpoint, percent / 100f, ref ctx);
        if (hr < 0) ReleaseCom(ref audioEndpoint);
        return hr >= 0;
    }

    public void Dispose()
    {
        ReleaseCom(ref wbemParams);
        ReleaseCom(ref wbemServices);
        FreeBstr(ref wbemPathBstr);
        FreeBstr(ref wbemMethodBstr);
        ReleaseCom(ref audioEndpoint);
        ReleaseCom(ref mmEnumerator);
        if (comOwned)
        {
            CoUninitialize();
            comOwned = false;
        }
    }
}

internal readonly record struct EdgeGestureStatusSnapshot(
    bool Enabled,
    bool RawHidActive,
    bool RawTouchSeen,
    bool PenHidActive,
    bool PausedFullscreen,
    bool PausedPen,
    int TopStarts,
    int TopOpens,
    int BackTriggers);
