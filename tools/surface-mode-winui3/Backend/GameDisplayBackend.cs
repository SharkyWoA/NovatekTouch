using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;

namespace ShengControlCenter;

internal enum DisplayStretchPreset
{
    Unchanged = 0,
    KeepAspect = 1,
    StretchFill = 2,
}

internal enum GameDisplayState
{
    Idle = 0,
    PreLaunchWaiting = 1,
    GameActive = 2,
}

internal readonly record struct DisplayModeInfo(int Width, int Height, int RefreshRate, int BitsPerPel);

internal sealed class DisplaySnapshot
{
    public int Width { get; set; }
    public int Height { get; set; }
    public int RefreshRate { get; set; }
    public bool? StretchEnabled { get; set; }
    public string CapturedAtUtc { get; set; } = "";

    internal DisplaySnapshot Clone() => new()
    {
        Width = Width,
        Height = Height,
        RefreshRate = RefreshRate,
        StretchEnabled = StretchEnabled,
        CapturedAtUtc = CapturedAtUtc,
    };

    internal string FormatShort()
    {
        string stretch = StretchEnabled.HasValue
            ? (StretchEnabled.Value ? Lang.T("拉伸铺满", "Stretch") : Lang.T("保持比例", "Aspect Fit"))
            : Lang.T("缩放未知", "Scaling N/A");
        return $"{Width}×{Height} @ {RefreshRate} Hz ({stretch})";
    }
}

internal sealed class GameDisplayRule
{
    public string Id { get; set; } = NewRuleId();
    public string Name { get; set; } = "";
    public string ProcessName { get; set; } = "";
    public string LaunchTarget { get; set; } = "";
    public string LaunchArgs { get; set; } = "";
    public string WorkingDirectory { get; set; } = "";
    public int Width { get; set; } = 1524;
    public int Height { get; set; } = 1016;
    public int RefreshRate { get; set; } = 60;
    public DisplayStretchPreset StretchMode { get; set; } = DisplayStretchPreset.KeepAspect;
    public bool Enabled { get; set; } = true;
    public int DelayBeforeLaunchMs { get; set; } = 600;
    public int WaitForProcessTimeoutSec { get; set; } = 90;

    internal static string NewRuleId() => Guid.NewGuid().ToString("N")[..12];

    internal GameDisplayRule Clone() => new()
    {
        Id = Id,
        Name = Name,
        ProcessName = ProcessName,
        LaunchTarget = LaunchTarget,
        LaunchArgs = LaunchArgs,
        WorkingDirectory = WorkingDirectory,
        Width = Width,
        Height = Height,
        RefreshRate = RefreshRate,
        StretchMode = StretchMode,
        Enabled = Enabled,
        DelayBeforeLaunchMs = DelayBeforeLaunchMs,
        WaitForProcessTimeoutSec = WaitForProcessTimeoutSec,
    };

    internal bool HasLaunchTarget => !string.IsNullOrWhiteSpace(LaunchTarget);

    internal List<string> GetNormalizedProcessNames()
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(ProcessName)) return result;
        foreach (string raw in ProcessName.Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string norm = NormalizeProcessName(raw);
            if (norm.Length > 0 && !result.Contains(norm, StringComparer.OrdinalIgnoreCase))
                result.Add(norm);
        }
        return result;
    }

    internal static string NormalizeProcessName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string s = raw.Trim().Trim('"');
        if (s.Contains('\\') || s.Contains('/'))
        {
            try { s = Path.GetFileName(s); } catch { }
        }
        s = s.Trim().ToLowerInvariant();
        if (s.EndsWith(".exe", StringComparison.Ordinal))
            s = s[..^4];
        return s;
    }

    internal string FormatTargetSummary()
    {
        string res = (Width > 0 && Height > 0) ? $"{Width}×{Height}" : Lang.T("保持分辨率", "Keep Res");
        string hz = RefreshRate > 0 ? $"{RefreshRate} Hz" : Lang.T("保持刷新率", "Keep Hz");
        string scale = FormatStretchLabel(StretchMode);
        return $"{res} @ {hz} | {scale}";
    }

    internal static string FormatStretchLabel(DisplayStretchPreset mode) => mode switch
    {
        DisplayStretchPreset.KeepAspect => Lang.T("保持比例", "Aspect Fit"),
        DisplayStretchPreset.StretchFill => Lang.T("拉伸铺满", "Stretch"),
        _ => Lang.T("保持现状", "Unchanged"),
    };
}

internal sealed class PowerRefreshConfig
{
    public bool Enabled { get; set; }
    public int AcRefreshRate { get; set; } = 120;
    public int BatteryRefreshRate { get; set; } = 60;
    public int DebounceMs { get; set; } = 1200;

    internal PowerRefreshConfig Clone() => new()
    {
        Enabled = Enabled,
        AcRefreshRate = AcRefreshRate,
        BatteryRefreshRate = BatteryRefreshRate,
        DebounceMs = DebounceMs,
    };
}

internal sealed class GameDisplayConfig
{
    internal static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    static readonly UTF8Encoding Utf8NoBom = new(false);

    public int Version { get; set; } = 1;
    public bool WatchEnabled { get; set; } = true;
    public int RestoreDelayMs { get; set; } = 800;
    public PowerRefreshConfig PowerRefresh { get; set; } = new();
    public List<GameDisplayRule> Rules { get; set; } = new();

    internal static string DefaultDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinSheng");

    internal static string DefaultConfigPath => Path.Combine(DefaultDataDir, "game_display.json");
    internal static string DefaultRecoveryPath => Path.Combine(DefaultDataDir, "display_recovery.json");

    internal static bool IsValidRuleId(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 32) return false;
        for (int i = 0; i < id.Length; i++)
        {
            char c = id[i];
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                      (c >= '0' && c <= '9') || c == '-' || c == '_';
            if (!ok) return false;
        }
        return true;
    }

    internal void EnsureDefaults()
    {
        if (Version <= 0) Version = 1;
        RestoreDelayMs = Math.Clamp(RestoreDelayMs, 0, 10000);
        PowerRefresh ??= new PowerRefreshConfig();
        if (PowerRefresh.AcRefreshRate <= 0) PowerRefresh.AcRefreshRate = 120;
        if (PowerRefresh.BatteryRefreshRate <= 0) PowerRefresh.BatteryRefreshRate = 60;
        PowerRefresh.DebounceMs = Math.Clamp(PowerRefresh.DebounceMs, 200, 10000);
        Rules ??= new List<GameDisplayRule>();

        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Rules.Count; i++)
        {
            var r = Rules[i] ?? (Rules[i] = new GameDisplayRule());
            if (!IsValidRuleId(r.Id) || !seenIds.Add(r.Id))
            {
                string nextId;
                do { nextId = GameDisplayRule.NewRuleId(); } while (!seenIds.Add(nextId));
                r.Id = nextId;
            }
            r.Name ??= "";
            r.ProcessName ??= "";
            r.LaunchTarget ??= "";
            r.LaunchArgs ??= "";
            r.WorkingDirectory ??= "";
            if (r.Width < 0 || r.Height < 0 || (r.Width == 0) != (r.Height == 0))
            {
                r.Width = 0;
                r.Height = 0;
            }
            if (r.RefreshRate < 0) r.RefreshRate = 0;
            if (!Enum.IsDefined(typeof(DisplayStretchPreset), r.StretchMode))
                r.StretchMode = DisplayStretchPreset.Unchanged;
            r.DelayBeforeLaunchMs = Math.Clamp(r.DelayBeforeLaunchMs, 0, 10000);
            r.WaitForProcessTimeoutSec = Math.Clamp(r.WaitForProcessTimeoutSec, 10, 300);
        }
    }

    internal GameDisplayConfig Clone()
    {
        var copy = new GameDisplayConfig
        {
            Version = Version,
            WatchEnabled = WatchEnabled,
            RestoreDelayMs = RestoreDelayMs,
            PowerRefresh = (PowerRefresh ?? new PowerRefreshConfig()).Clone(),
            Rules = new List<GameDisplayRule>(Rules?.Count ?? 0),
        };
        if (Rules != null)
        {
            for (int i = 0; i < Rules.Count; i++)
                copy.Rules.Add(Rules[i].Clone());
        }
        copy.EnsureDefaults();
        return copy;
    }

    internal bool HasEnabledRules
    {
        get
        {
            if (Rules == null) return false;
            for (int i = 0; i < Rules.Count; i++)
                if (Rules[i].Enabled) return true;
            return false;
        }
    }

    internal static GameDisplayConfig Load(string path = null)
    {
        string file = path ?? DefaultConfigPath;
        try
        {
            if (File.Exists(file))
            {
                string text = File.ReadAllText(file, Utf8NoBom);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    var cfg = JsonSerializer.Deserialize<GameDisplayConfig>(text, JsonOpts);
                    if (cfg != null)
                    {
                        cfg.EnsureDefaults();
                        return cfg;
                    }
                }
            }
        }
        catch { }
        var fresh = new GameDisplayConfig();
        fresh.EnsureDefaults();
        return fresh;
    }

    internal void SaveAtomic(string path = null)
    {
        EnsureDefaults();
        WriteJsonAtomic(path ?? DefaultConfigPath, this);
    }

    internal static void WriteJsonAtomic<T>(string path, T value)
    {
        string dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = path + ".tmp." + Guid.NewGuid().ToString("N")[..8];
        try
        {
            string json = JsonSerializer.Serialize(value, JsonOpts);
            File.WriteAllText(tmp, json, Utf8NoBom);
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp))
            {
                try { File.Delete(tmp); } catch { }
            }
        }
    }

    internal static T ReadJsonOrNull<T>(string path) where T : class
    {
        try
        {
            if (!File.Exists(path)) return null;
            string text = File.ReadAllText(path, Utf8NoBom);
            if (string.IsNullOrWhiteSpace(text)) return null;
            return JsonSerializer.Deserialize<T>(text, JsonOpts);
        }
        catch
        {
            return null;
        }
    }
}

internal sealed class DisplayRecoveryState
{
    public bool Active { get; set; }
    public string RuleId { get; set; } = "";
    public string RuleName { get; set; } = "";
    public string WatchProcessNames { get; set; } = "";
    public DisplaySnapshot Baseline { get; set; }
    public bool StretchWasModified { get; set; }
    public string StartedAtUtc { get; set; } = "";

    internal static DisplayRecoveryState Load(string path = null) =>
        GameDisplayConfig.ReadJsonOrNull<DisplayRecoveryState>(path ?? GameDisplayConfig.DefaultRecoveryPath);
}

internal sealed class DisplayApplyResult
{
    public bool Success { get; set; }
    public int AppliedWidth { get; set; }
    public int AppliedHeight { get; set; }
    public int AppliedRefreshRate { get; set; }
    public bool StretchChanged { get; set; }
    public bool? AppliedStretch { get; set; }
    public string Message { get; set; } = "";
}

internal sealed class GameDisplayOutcome
{
    public bool Success { get; set; }
    public string Message { get; set; } = "";

    internal static GameDisplayOutcome Ok(string msg = "") => new() { Success = true, Message = msg ?? "" };
    internal static GameDisplayOutcome Fail(string msg) => new() { Success = false, Message = msg ?? "" };
}

internal sealed class GameRunningProcess
{
    public int Pid { get; set; }
    public string ExeName { get; set; } = "";
    public string NormalizedName { get; set; } = "";
    public string WindowTitle { get; set; } = "";
    public string FullPath { get; set; } = "";
}

internal sealed class GameDisplayStatus
{
    public GameDisplayState State { get; set; }
    public bool WatchEnabled { get; set; }
    public string ActiveRuleId { get; set; }
    public string ActiveRuleName { get; set; }
    public string ActiveTargetSummary { get; set; }
    public DisplaySnapshot SavedBaseline { get; set; }
    public DisplaySnapshot CurrentDisplay { get; set; }
    public bool IsOnAcPower { get; set; }
    public string LastStatusMessage { get; set; }
}

internal interface IGameDisplayController
{
    DisplaySnapshot GetCurrentDisplay();
    List<DisplayModeInfo> EnumSupportedModes();
    DisplayApplyResult ApplyDisplay(int width, int height, int refreshRate, DisplayStretchPreset stretchMode, bool temporary);
    DisplayApplyResult RestoreSnapshot(DisplaySnapshot snapshot, bool restoreStretch, bool temporary);
    bool IsOnAcPower();
}

internal interface IGameProcessProvider
{
    List<GameRunningProcess> GetRunningProcesses();
    int GetForegroundProcessId();
    bool StartLaunchTarget(string target, string args, string workingDir, out int launchedPid, out string error);
}

internal sealed class Win32GameDisplayController : IGameDisplayController
{
    const int ENUM_CURRENT_SETTINGS = -1;
    const uint DM_BITSPERPEL = 0x00040000u;
    const uint DM_PELSWIDTH = 0x00080000u;
    const uint DM_PELSHEIGHT = 0x00100000u;
    const uint DM_DISPLAYFREQUENCY = 0x00400000u;
    const uint CDS_UPDATEREGISTRY = 0x00000001u;
    const uint CDS_TEST = 0x00000002u;
    const int DISP_CHANGE_SUCCESSFUL = 0;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DEVMODEW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplaySettingsExW(string lpszDeviceName, int iModeNum, ref DEVMODEW lpDevMode, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int ChangeDisplaySettingsExW(string lpszDeviceName, ref DEVMODEW lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);

    [DllImport("kernel32.dll")]
    static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

    internal static bool CanBypass(int threshold) =>
        GetSystemPowerStatus(out var status) && status.ACLineStatus == 1 &&
        status.BatteryLifePercent <= 100 && status.BatteryLifePercent < threshold;

    static DEVMODEW NewDevMode() => new() { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };

    public DisplaySnapshot GetCurrentDisplay()
    {
        var dm = NewDevMode();
        if (!EnumDisplaySettingsExW(null, ENUM_CURRENT_SETTINGS, ref dm, 0))
        {
            return new DisplaySnapshot { CapturedAtUtc = DateTime.UtcNow.ToString("o") };
        }
        bool? stretch = HardwareBackend.TryQueryPanelStretchFill(out bool s) ? s : null;
        return new DisplaySnapshot
        {
            Width = (int)dm.dmPelsWidth,
            Height = (int)dm.dmPelsHeight,
            RefreshRate = (int)dm.dmDisplayFrequency,
            StretchEnabled = stretch,
            CapturedAtUtc = DateTime.UtcNow.ToString("o"),
        };
    }

    public List<DisplayModeInfo> EnumSupportedModes()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<DisplayModeInfo>();
        CollectModes(list, seen, only32Bpp: true);
        if (list.Count == 0) CollectModes(list, seen, only32Bpp: false);
        list.Sort((a, b) =>
        {
            int px = ((long)b.Width * b.Height).CompareTo((long)a.Width * a.Height);
            return px != 0 ? px : b.RefreshRate.CompareTo(a.RefreshRate);
        });
        return list;
    }

    static void CollectModes(List<DisplayModeInfo> list, HashSet<string> seen, bool only32Bpp)
    {
        var dm = NewDevMode();
        for (int i = 0; EnumDisplaySettingsExW(null, i, ref dm, 0); i++)
        {
            if (!only32Bpp || dm.dmBitsPerPel == 32)
            {
                string key = $"{dm.dmPelsWidth}x{dm.dmPelsHeight}@{dm.dmDisplayFrequency}";
                if (seen.Add(key))
                    list.Add(new DisplayModeInfo((int)dm.dmPelsWidth, (int)dm.dmPelsHeight, (int)dm.dmDisplayFrequency, (int)dm.dmBitsPerPel));
            }
            dm = NewDevMode();
        }
    }

    internal static DisplayModeInfo? SelectBestMode(
        List<DisplayModeInfo> supported,
        int targetWidth,
        int targetHeight,
        int requestedHz,
        int currentHz,
        bool currentIsPortrait = false)
    {
        if (supported == null || supported.Count == 0) return null;

        int wantW = targetWidth;
        int wantH = targetHeight;
        if (currentIsPortrait && wantW > wantH)
        {
            bool hasRotated = supported.Any(m => m.Width == wantH && m.Height == wantW);
            if (hasRotated) (wantW, wantH) = (wantH, wantW);
        }

        var matching = supported.Where(m => m.Width == wantW && m.Height == wantH).ToList();
        if (matching.Count == 0 && wantW != wantH)
        {
            matching = supported.Where(m => m.Width == wantH && m.Height == wantW).ToList();
        }
        if (matching.Count == 0) return null;

        int desiredHz = requestedHz > 0 ? requestedHz : (currentHz > 0 ? currentHz : 60);
        foreach (var m in matching)
            if (m.RefreshRate == desiredHz) return m;

        DisplayModeInfo? bestLower = null;
        foreach (var m in matching)
        {
            if (m.RefreshRate <= desiredHz && (!bestLower.HasValue || m.RefreshRate > bestLower.Value.RefreshRate))
                bestLower = m;
        }
        if (bestLower.HasValue) return bestLower;

        return matching
            .OrderBy(m => Math.Abs(m.RefreshRate - desiredHz))
            .ThenByDescending(m => m.RefreshRate)
            .First();
    }

    public DisplayApplyResult ApplyDisplay(int width, int height, int refreshRate, DisplayStretchPreset stretchMode, bool temporary)
    {
        var current = GetCurrentDisplay();
        if (current.Width <= 0 || current.Height <= 0)
            return new DisplayApplyResult { Success = false, Message = Lang.T("无法读取当前显示模式", "Failed to read current display mode") };

        var supported = EnumSupportedModes();
        int targetW = width > 0 ? width : current.Width;
        int targetH = height > 0 ? height : current.Height;
        bool isPortrait = current.Width < current.Height;
        var chosen = SelectBestMode(supported, targetW, targetH, refreshRate, current.RefreshRate, isPortrait);
        if (chosen.HasValue)
        {
            targetW = chosen.Value.Width;
            targetH = chosen.Value.Height;
        }
        else if (isPortrait && targetW > targetH)
        {
            (targetW, targetH) = (targetH, targetW);
        }

        int applyHz = chosen.HasValue
            ? chosen.Value.RefreshRate
            : (refreshRate > 0 ? refreshRate : current.RefreshRate);

        var dm = NewDevMode();
        if (!EnumDisplaySettingsExW(null, ENUM_CURRENT_SETTINGS, ref dm, 0))
            return new DisplayApplyResult { Success = false, Message = Lang.T("无法读取当前显示模式", "Failed to read current display mode") };

        bool needModeChange =
            (int)dm.dmPelsWidth != targetW ||
            (int)dm.dmPelsHeight != targetH ||
            (applyHz > 0 && (int)dm.dmDisplayFrequency != applyHz);

        if (needModeChange)
        {
            dm.dmPelsWidth = (uint)targetW;
            dm.dmPelsHeight = (uint)targetH;
            dm.dmBitsPerPel = 32;
            dm.dmFields = DM_PELSWIDTH | DM_PELSHEIGHT | DM_BITSPERPEL;
            if (applyHz > 0)
            {
                dm.dmDisplayFrequency = (uint)applyHz;
                dm.dmFields |= DM_DISPLAYFREQUENCY;
            }

            int testRc = ChangeDisplaySettingsExW(null, ref dm, IntPtr.Zero, CDS_TEST, IntPtr.Zero);
            if (testRc != DISP_CHANGE_SUCCESSFUL && (dm.dmFields & DM_DISPLAYFREQUENCY) != 0)
            {
                dm.dmFields &= ~DM_DISPLAYFREQUENCY;
                testRc = ChangeDisplaySettingsExW(null, ref dm, IntPtr.Zero, CDS_TEST, IntPtr.Zero);
            }
            if (testRc != DISP_CHANGE_SUCCESSFUL)
            {
                return new DisplayApplyResult
                {
                    Success = false,
                    Message = Lang.T($"不支持显示模式 {targetW}×{targetH}@{applyHz}Hz ({testRc})",
                        $"Unsupported display mode {targetW}×{targetH}@{applyHz}Hz ({testRc})"),
                };
            }

            uint flags = temporary ? 0u : CDS_UPDATEREGISTRY;
            int applyRc = ChangeDisplaySettingsExW(null, ref dm, IntPtr.Zero, flags, IntPtr.Zero);
            if (applyRc != DISP_CHANGE_SUCCESSFUL)
            {
                return new DisplayApplyResult
                {
                    Success = false,
                    Message = Lang.T($"切换显示模式失败 ({applyRc})", $"Failed to switch display mode ({applyRc})"),
                };
            }
        }

        bool stretchChanged = false;
        bool? appliedStretch = null;
        if (stretchMode != DisplayStretchPreset.Unchanged)
        {
            bool wantStretch = stretchMode == DisplayStretchPreset.StretchFill;
            if (HardwareBackend.TryQueryPanelStretchFill(out bool curStretch))
            {
                if (curStretch != wantStretch)
                {
                    if (HardwareBackend.TrySetPanelStretchFillTemporary(wantStretch))
                    {
                        stretchChanged = true;
                        appliedStretch = wantStretch;
                    }
                }
                else
                {
                    appliedStretch = curStretch;
                }
            }
        }

        var after = GetCurrentDisplay();
        int finalW = after.Width > 0 ? after.Width : targetW;
        int finalH = after.Height > 0 ? after.Height : targetH;
        int finalHz = after.RefreshRate > 0 ? after.RefreshRate : applyHz;
        return new DisplayApplyResult
        {
            Success = true,
            AppliedWidth = finalW,
            AppliedHeight = finalH,
            AppliedRefreshRate = finalHz,
            StretchChanged = stretchChanged,
            AppliedStretch = appliedStretch ?? after.StretchEnabled,
            Message = $"{finalW}×{finalH} @ {finalHz} Hz",
        };
    }

    public DisplayApplyResult RestoreSnapshot(DisplaySnapshot snapshot, bool restoreStretch, bool temporary)
    {
        if (snapshot == null || snapshot.Width <= 0 || snapshot.Height <= 0)
            return new DisplayApplyResult { Success = false, Message = Lang.T("无效的桌面基线快照", "Invalid display baseline") };

        DisplayStretchPreset stretch = DisplayStretchPreset.Unchanged;
        if (restoreStretch && snapshot.StretchEnabled.HasValue)
            stretch = snapshot.StretchEnabled.Value ? DisplayStretchPreset.StretchFill : DisplayStretchPreset.KeepAspect;

        return ApplyDisplay(snapshot.Width, snapshot.Height, snapshot.RefreshRate, stretch, temporary);
    }

    public bool IsOnAcPower()
    {
        if (!GetSystemPowerStatus(out var status)) return true;
        return status.ACLineStatus != 0;
    }
}

internal sealed class Win32GameProcessProvider : IGameProcessProvider
{
    const uint TH32CS_SNAPPROCESS = 0x00000002u;
    const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000u;
    static readonly Regex SafeSteamUri = new(@"^steam://(rungameid|launch)/\d+(/[^""<>|\r\n]*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr hObject);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryFullProcessImageNameW(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);
    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")]
    static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetWindowTextLengthW(IntPtr hWnd);

    static readonly HashSet<string> ShellExcludes = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "textinputhost", "applicationframehost", "shellexperiencehost",
        "startmenuexperiencehost", "systemsettings", "taskmgr", "searchhost",
        "searchapp", "widgets", "widgetboard", "shengcontrolcenter", "shengsurfacemode",
    };

    public List<GameRunningProcess> GetRunningProcesses()
    {
        var list = new List<GameRunningProcess>();
        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return list;
        try
        {
            var pe = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (Process32FirstW(snap, ref pe))
            {
                do
                {
                    if (pe.th32ProcessID == 0 || string.IsNullOrEmpty(pe.szExeFile)) continue;
                    list.Add(new GameRunningProcess
                    {
                        Pid = (int)pe.th32ProcessID,
                        ExeName = pe.szExeFile,
                        NormalizedName = GameDisplayRule.NormalizeProcessName(pe.szExeFile),
                    });
                } while (Process32NextW(snap, ref pe));
            }
        }
        finally
        {
            CloseHandle(snap);
        }
        return list;
    }

    public int GetForegroundProcessId()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return 0;
        GetWindowThreadProcessId(hwnd, out uint pid);
        return (int)pid;
    }

    internal List<GameRunningProcess> GetVisibleWindowedProcesses()
    {
        int selfPid = Environment.ProcessId;
        var byPid = new Dictionary<int, GameRunningProcess>();
        foreach (var p in GetRunningProcesses()) byPid[p.Pid] = p;

        var picked = new Dictionary<int, GameRunningProcess>();
        EnumWindows((hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd)) return true;
            int len = GetWindowTextLengthW(hWnd);
            if (len <= 0) return true;
            GetWindowThreadProcessId(hWnd, out uint pidU);
            int pid = (int)pidU;
            if (pid <= 0 || pid == selfPid || picked.ContainsKey(pid)) return true;
            if (!byPid.TryGetValue(pid, out var info)) return true;
            if (ShellExcludes.Contains(info.NormalizedName)) return true;

            var sb = new StringBuilder(len + 1);
            GetWindowTextW(hWnd, sb, sb.Capacity);
            string title = sb.ToString().Trim();
            if (title.Length == 0) return true;

            picked[pid] = new GameRunningProcess
            {
                Pid = pid,
                ExeName = info.ExeName,
                NormalizedName = info.NormalizedName,
                WindowTitle = title,
                FullPath = TryGetProcessPath(pid),
            };
            return true;
        }, IntPtr.Zero);

        var list = new List<GameRunningProcess>(picked.Values);
        list.Sort((a, b) => string.Compare(a.WindowTitle, b.WindowTitle, StringComparison.CurrentCultureIgnoreCase));
        return list;
    }

    static string TryGetProcessPath(int pid)
    {
        IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return "";
        try
        {
            int cap = 1024;
            var sb = new StringBuilder(cap);
            if (QueryFullProcessImageNameW(h, 0, sb, ref cap))
                return sb.ToString();
        }
        catch { }
        finally { CloseHandle(h); }
        return "";
    }

    internal static bool IsSafeLaunchTarget(string rawTarget, out bool isSteamUri, out string normalized, out string error)
    {
        isSteamUri = false;
        normalized = "";
        error = null;
        if (string.IsNullOrWhiteSpace(rawTarget))
        {
            error = Lang.T("启动目标为空", "Launch target is empty");
            return false;
        }
        string t = rawTarget.Trim().Trim('"');
        if (t.Contains("://", StringComparison.Ordinal))
        {
            if (!SafeSteamUri.IsMatch(t))
            {
                error = Lang.T("仅支持本地程序路径或 steam://rungameid/<ID> 链接",
                    "Only local executables or steam://rungameid/<ID> URIs are supported");
                return false;
            }
            isSteamUri = true;
            normalized = t;
            return true;
        }
        if (t.StartsWith("-", StringComparison.Ordinal))
        {
            error = Lang.T("无效的启动路径", "Invalid launch path");
            return false;
        }
        normalized = t;
        return true;
    }

    public bool StartLaunchTarget(string target, string args, string workingDir, out int launchedPid, out string error)
    {
        launchedPid = 0;
        if (!IsSafeLaunchTarget(target, out bool isUri, out string trimmed, out error))
            return false;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = trimmed,
                Arguments = args ?? "",
                UseShellExecute = true,
            };
            if (!isUri)
            {
                if (!File.Exists(trimmed))
                {
                    error = Lang.T("找不到启动文件: ", "Launch file not found: ") + trimmed;
                    return false;
                }
                if (!string.IsNullOrWhiteSpace(workingDir) && Directory.Exists(workingDir))
                    psi.WorkingDirectory = workingDir;
                else
                {
                    string parent = Path.GetDirectoryName(trimmed);
                    if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
                        psi.WorkingDirectory = parent;
                }
            }
            using var proc = Process.Start(psi);
            if (proc != null)
            {
                try { launchedPid = proc.Id; } catch { launchedPid = 0; }
            }
            return true;
        }
        catch (Exception ex)
        {
            error = Lang.T("启动失败: ", "Launch failed: ") + ex.Message;
            return false;
        }
    }
}

internal static class PresetShortcutHelper
{
    internal static string CreateDesktopPreLaunchShortcut(GameDisplayRule rule, string selfExePath, out string error)
    {
        error = null;
        if (rule == null || !GameDisplayConfig.IsValidRuleId(rule.Id))
        {
            error = Lang.T("无效的游戏预设", "Invalid game preset");
            return null;
        }
        if (!Win32GameProcessProvider.IsSafeLaunchTarget(rule.LaunchTarget, out bool isUri, out string target, out error))
            return null;
        if (string.IsNullOrWhiteSpace(selfExePath) || !File.Exists(selfExePath))
        {
            error = Lang.T("找不到控制中心程序路径", "Control Center executable not found");
            return null;
        }

        try
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string baseName = SanitizeFileName(string.IsNullOrWhiteSpace(rule.Name) ? rule.ProcessName : rule.Name);
            string suffix = Lang.T(" (先切后启)", " (Display Preset)");
            string lnkPath = Path.Combine(desktop, baseName + suffix + ".lnk");
            string args = $"--launch-preset {rule.Id}";
            string iconLoc = selfExePath + ",0";
            if (!isUri && File.Exists(target) && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                iconLoc = target + ",0";

            string desc = Lang.T(
                $"先切至 {rule.FormatTargetSummary()} 再启动 {rule.Name}",
                $"Switch to {rule.FormatTargetSummary()} and launch {rule.Name}");

            CreateWindowsShortcut(lnkPath, selfExePath, args, Path.GetDirectoryName(selfExePath), desc, iconLoc);
            return lnkPath;
        }
        catch (Exception ex)
        {
            error = Lang.T("生成桌面快捷方式失败: ", "Failed to create desktop shortcut: ") + ex.Message;
            return null;
        }
    }

    static void CreateWindowsShortcut(string lnkPath, string targetPath, string arguments,
        string workingDirectory, string description, string iconLocation)
    {
        Type shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InvalidOperationException("WScript.Shell COM unavailable");
        object shell = Activator.CreateInstance(shellType);
        object shortcut = null;
        try
        {
            shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
            Type scType = shortcut.GetType();
            scType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { targetPath });
            scType.InvokeMember("Arguments", BindingFlags.SetProperty, null, shortcut, new object[] { arguments ?? "" });
            scType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { workingDirectory ?? "" });
            scType.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, new object[] { description ?? "" });
            if (!string.IsNullOrWhiteSpace(iconLocation))
                scType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, new object[] { iconLocation });
            scType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
        }
        finally
        {
            if (shortcut != null && Marshal.IsComObject(shortcut)) Marshal.FinalReleaseComObject(shortcut);
            if (shell != null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
        }
    }

    internal static string SanitizeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Game";
        string cleaned = name.Trim();
        foreach (char c in Path.GetInvalidFileNameChars())
            cleaned = cleaned.Replace(c, '_');
        return cleaned.Length == 0 ? "Game" : cleaned;
    }
}

internal sealed class GameDisplayEngine
{
    readonly object sync = new();
    readonly IGameDisplayController display;
    readonly IGameProcessProvider processes;
    readonly string configPath;
    readonly string recoveryPath;
    readonly Action<int> sleepMs;

    GameDisplayConfig config;
    GameDisplayState state = GameDisplayState.Idle;
    GameDisplayRule activeRule;
    DisplaySnapshot savedBaseline;
    bool stretchWasModified;
    int launchedPid;
    DateTime? preLaunchDeadlineUtc;
    DateTime? pendingRestoreSinceUtc;
    bool? acStateAtGameStart;
    bool? lastObservedAc;
    bool pendingPowerRefreshRecheck;
    string lastStatusMessage = "";
    readonly HashSet<string> suppressedRuleIds = new(StringComparer.OrdinalIgnoreCase);

    internal event Action StateChanged;
    internal event Action DisplayApplied;

    internal GameDisplayEngine(
        GameDisplayConfig config,
        IGameDisplayController display,
        IGameProcessProvider processes,
        string configPath = null,
        string recoveryPath = null,
        Action<int> sleepMs = null)
    {
        this.config = (config ?? new GameDisplayConfig()).Clone();
        this.display = display;
        this.processes = processes;
        this.configPath = configPath;
        this.recoveryPath = recoveryPath;
        this.sleepMs = sleepMs ?? Thread.Sleep;
    }

    internal GameDisplayConfig GetConfigSnapshot()
    {
        lock (sync) return config.Clone();
    }

    internal GameDisplayState State
    {
        get { lock (sync) return state; }
    }

    internal bool NeedsPolling
    {
        get
        {
            lock (sync)
            {
                if (state != GameDisplayState.Idle) return true;
                if (suppressedRuleIds.Count > 0) return true;
                return config.WatchEnabled && config.HasEnabledRules;
            }
        }
    }

    internal void UpdateConfig(GameDisplayConfig nextConfig, bool saveToDisk, bool applyPowerIfChanged = false)
    {
        bool displayChanged = false;
        lock (sync)
        {
            bool wasPowerOn = config.PowerRefresh.Enabled;
            int oldAc = config.PowerRefresh.AcRefreshRate;
            int oldBat = config.PowerRefresh.BatteryRefreshRate;

            config = (nextConfig ?? new GameDisplayConfig()).Clone();
            if (saveToDisk && !string.IsNullOrEmpty(configPath))
                config.SaveAtomic(configPath);

            bool powerConfigChanged =
                config.PowerRefresh.Enabled != wasPowerOn ||
                config.PowerRefresh.AcRefreshRate != oldAc ||
                config.PowerRefresh.BatteryRefreshRate != oldBat;

            if (applyPowerIfChanged && config.PowerRefresh.Enabled && powerConfigChanged)
            {
                bool isAc = display.IsOnAcPower();
                lastObservedAc = isAc;
                if (state == GameDisplayState.Idle)
                {
                    var outcome = ApplyPowerRefreshLocked(isAc, force: false);
                    displayChanged = outcome.Success && !string.IsNullOrEmpty(outcome.Message);
                    if (!string.IsNullOrEmpty(outcome.Message)) lastStatusMessage = outcome.Message;
                }
                else
                {
                    pendingPowerRefreshRecheck = true;
                }
            }
        }
        if (displayChanged) RaiseDisplayApplied();
        RaiseStateChanged();
    }

    internal void Initialize(DateTime nowUtc)
    {
        bool changed = false;
        bool displayChanged = false;
        lock (sync)
        {
            var recovery = LoadRecoveryStateLocked();
            if (recovery != null && recovery.Active && recovery.Baseline != null)
            {
                var procs = processes.GetRunningProcesses();
                var watchNames = new GameDisplayRule { ProcessName = recovery.WatchProcessNames ?? "" }.GetNormalizedProcessNames();
                bool stillRunning = watchNames.Count > 0 && procs.Any(p => watchNames.Contains(p.NormalizedName, StringComparer.OrdinalIgnoreCase));
                if (stillRunning)
                {
                    var existing = config.Rules.FirstOrDefault(r => string.Equals(r.Id, recovery.RuleId, StringComparison.OrdinalIgnoreCase));
                    activeRule = existing != null
                        ? existing.Clone()
                        : new GameDisplayRule
                        {
                            Id = GameDisplayConfig.IsValidRuleId(recovery.RuleId) ? recovery.RuleId : "recovered",
                            Name = string.IsNullOrWhiteSpace(recovery.RuleName) ? Lang.T("已接管游戏", "Recovered Game") : recovery.RuleName,
                            ProcessName = recovery.WatchProcessNames ?? "",
                        };
                    savedBaseline = recovery.Baseline.Clone();
                    stretchWasModified = recovery.StretchWasModified;
                    acStateAtGameStart = display.IsOnAcPower();
                    state = GameDisplayState.GameActive;
                    lastStatusMessage = Lang.T("已接管运行中游戏的退出还原: ", "Resumed tracking for ") + activeRule.Name;
                    changed = true;
                }
                else
                {
                    var res = display.RestoreSnapshot(recovery.Baseline, recovery.StretchWasModified, temporary: true);
                    ClearRecoveryStateLocked();
                    displayChanged = res.Success;
                    lastStatusMessage = res.Success
                        ? Lang.T("检测到上次异常退出，已还原桌面至 ", "Recovered display after unexpected exit: ") + res.Message
                        : Lang.T("自动恢复桌面失败: ", "Recovery restore failed: ") + res.Message;
                    changed = true;
                }
            }

            bool isAc = display.IsOnAcPower();
            lastObservedAc = isAc;
            if (state == GameDisplayState.Idle && config.PowerRefresh.Enabled)
            {
                var outcome = ApplyPowerRefreshLocked(isAc, force: false);
                if (outcome.Success && !string.IsNullOrEmpty(outcome.Message))
                {
                    displayChanged = true;
                    lastStatusMessage = outcome.Message;
                    changed = true;
                }
            }
        }
        if (displayChanged) RaiseDisplayApplied();
        if (changed) RaiseStateChanged();
    }

    internal void Tick(DateTime nowUtc)
    {
        bool changed = false;
        bool displayChanged = false;
        lock (sync)
        {
            if (state == GameDisplayState.Idle && suppressedRuleIds.Count == 0 &&
                (!config.WatchEnabled || !config.HasEnabledRules))
            {
                return;
            }

            var procs = processes.GetRunningProcesses();
            if (state == GameDisplayState.PreLaunchWaiting)
            {
                if (IsActiveRuleRunningLocked(procs))
                {
                    state = GameDisplayState.GameActive;
                    preLaunchDeadlineUtc = null;
                    pendingRestoreSinceUtc = null;
                    changed = true;
                }
                else if (preLaunchDeadlineUtc.HasValue && nowUtc >= preLaunchDeadlineUtc.Value)
                {
                    string name = activeRule?.Name ?? "";
                    var res = RestoreDesktopLocked(applyPendingPowerHz: true);
                    displayChanged = res.Success;
                    lastStatusMessage = Lang.T($"等待 {name} 超时，已还原桌面 ({res.Message})",
                        $"Timed out waiting for {name}, restored desktop ({res.Message})");
                    changed = true;
                }
            }
            else if (state == GameDisplayState.GameActive)
            {
                if (IsActiveRuleRunningLocked(procs))
                {
                    pendingRestoreSinceUtc = null;
                }
                else
                {
                    pendingRestoreSinceUtc ??= nowUtc;
                    if ((nowUtc - pendingRestoreSinceUtc.Value).TotalMilliseconds >= config.RestoreDelayMs)
                    {
                        string name = activeRule?.Name ?? "";
                        var res = RestoreDesktopLocked(applyPendingPowerHz: true);
                        displayChanged = res.Success;
                        lastStatusMessage = res.Success
                            ? Lang.T($"{name} 已退出，桌面已还原至 {res.Message}", $"{name} exited, restored {res.Message}")
                            : res.Message;
                        changed = true;
                    }
                }
            }
            else
            {
                if (suppressedRuleIds.Count > 0)
                {
                    var expired = new List<string>();
                    foreach (string supId in suppressedRuleIds)
                    {
                        var r = config.Rules.FirstOrDefault(x => string.Equals(x.Id, supId, StringComparison.OrdinalIgnoreCase));
                        if (r == null || !IsRuleRunning(r, procs, 0))
                            expired.Add(supId);
                    }
                    foreach (string id in expired) suppressedRuleIds.Remove(id);
                }

                if (config.WatchEnabled && config.HasEnabledRules)
                {
                    var matched = FindMatchingRuleLocked(procs);
                    if (matched != null)
                    {
                        var outcome = ActivateRuleLocked(matched, launchedPid: 0, preLaunch: false, nowUtc: nowUtc);
                        changed = true;
                        if (outcome.Success)
                        {
                            displayChanged = true;
                            lastStatusMessage = Lang.T($"已为 {matched.Name} 切换至 {outcome.Message}",
                                $"Switched for {matched.Name}: {outcome.Message}");
                        }
                        else
                        {
                            lastStatusMessage = Lang.T($"自动切换失败 ({matched.Name}): {outcome.Message}",
                                $"Auto-switch failed ({matched.Name}): {outcome.Message}");
                            suppressedRuleIds.Add(matched.Id);
                        }
                    }
                }
            }
        }
        if (displayChanged) RaiseDisplayApplied();
        if (changed) RaiseStateChanged();
    }

    internal GameDisplayOutcome LaunchRulePreSwitch(string ruleId, DateTime nowUtc)
    {
        if (!GameDisplayConfig.IsValidRuleId(ruleId))
            return GameDisplayOutcome.Fail(Lang.T("无效的预设 ID", "Invalid preset ID"));

        GameDisplayRule rule;
        lock (sync)
        {
            var found = config.Rules.FirstOrDefault(r => string.Equals(r.Id, ruleId, StringComparison.OrdinalIgnoreCase));
            if (found == null)
                return GameDisplayOutcome.Fail(Lang.T("找不到对应的游戏显示预设", "Game display preset not found"));
            rule = found.Clone();
        }

        if (!Win32GameProcessProvider.IsSafeLaunchTarget(rule.LaunchTarget, out bool isUri, out string trimmed, out string err))
            return GameDisplayOutcome.Fail(err);

        if (string.IsNullOrWhiteSpace(rule.ProcessName))
        {
            if (isUri)
                return GameDisplayOutcome.Fail(Lang.T("Steam 链接启动必须填写监听进程名",
                    "Steam URI launch requires a watched process name"));
            try { rule.ProcessName = Path.GetFileName(trimmed); } catch { }
        }

        GameDisplayOutcome switchOutcome;
        int delayMs;
        lock (sync)
        {
            if (state != GameDisplayState.Idle)
                RestoreDesktopLocked(applyPendingPowerHz: false);
            suppressedRuleIds.Remove(rule.Id);
            switchOutcome = ActivateRuleLocked(rule, launchedPid: 0, preLaunch: true, nowUtc: nowUtc);
            delayMs = rule.DelayBeforeLaunchMs;
        }

        if (!switchOutcome.Success)
        {
            RaiseStateChanged();
            return switchOutcome;
        }

        RaiseDisplayApplied();
        if (delayMs > 0) sleepMs(delayMs);

        if (!processes.StartLaunchTarget(rule.LaunchTarget, rule.LaunchArgs, rule.WorkingDirectory, out int pid, out string launchErr))
        {
            lock (sync)
            {
                RestoreDesktopLocked(applyPendingPowerHz: true);
                lastStatusMessage = launchErr;
            }
            RaiseDisplayApplied();
            RaiseStateChanged();
            return GameDisplayOutcome.Fail(launchErr);
        }

        lock (sync)
        {
            launchedPid = pid;
            preLaunchDeadlineUtc = nowUtc.AddSeconds(Math.Max(10, rule.WaitForProcessTimeoutSec));
            lastStatusMessage = Lang.T($"已切至 {switchOutcome.Message} 并启动 {rule.Name}",
                $"Switched to {switchOutcome.Message} and launched {rule.Name}");
        }
        RaiseStateChanged();
        return GameDisplayOutcome.Ok(lastStatusMessage);
    }

    internal GameDisplayOutcome OnPowerStateChanged(bool isOnAc, DateTime nowUtc, bool force = false)
    {
        GameDisplayOutcome outcome;
        bool changed = false;
        bool displayChanged = false;
        lock (sync)
        {
            bool powerTransition = !lastObservedAc.HasValue || lastObservedAc.Value != isOnAc;
            lastObservedAc = isOnAc;

            if (!config.PowerRefresh.Enabled)
                return GameDisplayOutcome.Ok();

            if (!force && !powerTransition)
                return GameDisplayOutcome.Ok();

            if (state != GameDisplayState.Idle)
            {
                pendingPowerRefreshRecheck = true;
                return GameDisplayOutcome.Ok(Lang.T("游戏运行中，已延后电源刷新率切换",
                    "Deferred power refresh change while game is active"));
            }

            outcome = ApplyPowerRefreshLocked(isOnAc, force: force);
            if (outcome.Success && !string.IsNullOrEmpty(outcome.Message))
            {
                lastStatusMessage = outcome.Message;
                changed = true;
                displayChanged = true;
            }
            else if (!outcome.Success)
            {
                lastStatusMessage = outcome.Message;
                changed = true;
            }
        }
        if (displayChanged) RaiseDisplayApplied();
        if (changed) RaiseStateChanged();
        return outcome;
    }

    internal GameDisplayOutcome ManualRestoreDesktop(bool suppressRunningRules = true)
    {
        GameDisplayOutcome outcome;
        bool displayChanged = false;
        lock (sync)
        {
            if (suppressRunningRules)
            {
                if (activeRule != null) suppressedRuleIds.Add(activeRule.Id);
                var procs = processes.GetRunningProcesses();
                foreach (var r in config.Rules)
                    if (r.Enabled && IsRuleRunning(r, procs, 0))
                        suppressedRuleIds.Add(r.Id);
            }

            if (savedBaseline != null)
            {
                outcome = RestoreDesktopLocked(applyPendingPowerHz: true);
                displayChanged = outcome.Success;
            }
            else
            {
                var modes = display.EnumSupportedModes();
                if (modes.Count == 0)
                    return GameDisplayOutcome.Fail(Lang.T("无法枚举支持的显示模式", "Failed to enumerate display modes"));

                var native = modes[0];
                int targetHz = native.RefreshRate;
                if (config.PowerRefresh.Enabled)
                {
                    bool isAc = display.IsOnAcPower();
                    lastObservedAc = isAc;
                    targetHz = isAc ? config.PowerRefresh.AcRefreshRate : config.PowerRefresh.BatteryRefreshRate;
                }
                var res = display.ApplyDisplay(native.Width, native.Height, targetHz, DisplayStretchPreset.KeepAspect, temporary: true);
                ClearRecoveryStateLocked();
                state = GameDisplayState.Idle;
                activeRule = null;
                stretchWasModified = false;
                outcome = res.Success ? GameDisplayOutcome.Ok(res.Message) : GameDisplayOutcome.Fail(res.Message);
                displayChanged = res.Success;
            }
            lastStatusMessage = outcome.Success
                ? Lang.T("已还原桌面显示: ", "Restored desktop display: ") + outcome.Message
                : outcome.Message;
        }
        if (displayChanged) RaiseDisplayApplied();
        RaiseStateChanged();
        return outcome;
    }

    internal void Shutdown()
    {
        lock (sync)
        {
            if (state != GameDisplayState.Idle && savedBaseline != null)
                RestoreDesktopLocked(applyPendingPowerHz: false);
        }
    }

    internal GameDisplayStatus GetStatus()
    {
        lock (sync)
        {
            return new GameDisplayStatus
            {
                State = state,
                WatchEnabled = config.WatchEnabled,
                ActiveRuleId = activeRule?.Id,
                ActiveRuleName = activeRule?.Name,
                ActiveTargetSummary = activeRule?.FormatTargetSummary(),
                SavedBaseline = savedBaseline?.Clone(),
                CurrentDisplay = display.GetCurrentDisplay(),
                IsOnAcPower = display.IsOnAcPower(),
                LastStatusMessage = lastStatusMessage,
            };
        }
    }

    GameDisplayOutcome ActivateRuleLocked(GameDisplayRule rule, int launchedPid, bool preLaunch, DateTime nowUtc)
    {
        var baseline = display.GetCurrentDisplay();
        if (baseline.Width <= 0 || baseline.Height <= 0)
            return GameDisplayOutcome.Fail(Lang.T("无法读取当前桌面显示状态", "Failed to read current display state"));

        bool willTouchStretch = rule.StretchMode != DisplayStretchPreset.Unchanged;
        SaveRecoveryStateLocked(new DisplayRecoveryState
        {
            Active = true,
            RuleId = rule.Id,
            RuleName = rule.Name,
            WatchProcessNames = rule.ProcessName,
            Baseline = baseline,
            StretchWasModified = willTouchStretch,
            StartedAtUtc = nowUtc.ToString("o"),
        });

        var res = display.ApplyDisplay(rule.Width, rule.Height, rule.RefreshRate, rule.StretchMode, temporary: true);
        if (!res.Success)
        {
            ClearRecoveryStateLocked();
            return GameDisplayOutcome.Fail(res.Message);
        }

        savedBaseline = baseline;
        activeRule = rule.Clone();
        stretchWasModified = res.StretchChanged || willTouchStretch;
        this.launchedPid = launchedPid;
        pendingRestoreSinceUtc = null;
        acStateAtGameStart = display.IsOnAcPower();
        pendingPowerRefreshRecheck = false;
        state = preLaunch ? GameDisplayState.PreLaunchWaiting : GameDisplayState.GameActive;
        return GameDisplayOutcome.Ok(res.Message);
    }

    GameDisplayOutcome RestoreDesktopLocked(bool applyPendingPowerHz)
    {
        var baseline = savedBaseline;
        bool restoreStretch = stretchWasModified;
        bool? acAtStart = acStateAtGameStart;
        bool recheckPower = pendingPowerRefreshRecheck;

        state = GameDisplayState.Idle;
        activeRule = null;
        savedBaseline = null;
        stretchWasModified = false;
        launchedPid = 0;
        preLaunchDeadlineUtc = null;
        pendingRestoreSinceUtc = null;
        acStateAtGameStart = null;
        pendingPowerRefreshRecheck = false;
        ClearRecoveryStateLocked();

        if (baseline == null) return GameDisplayOutcome.Ok();

        var target = baseline.Clone();
        if (applyPendingPowerHz && config.PowerRefresh.Enabled)
        {
            bool currentAc = display.IsOnAcPower();
            lastObservedAc = currentAc;
            bool powerChangedDuringGame = recheckPower || (acAtStart.HasValue && acAtStart.Value != currentAc);
            if (powerChangedDuringGame)
                target.RefreshRate = currentAc ? config.PowerRefresh.AcRefreshRate : config.PowerRefresh.BatteryRefreshRate;
        }

        var res = display.RestoreSnapshot(target, restoreStretch, temporary: true);
        return res.Success ? GameDisplayOutcome.Ok(res.Message) : GameDisplayOutcome.Fail(res.Message);
    }

    GameDisplayOutcome ApplyPowerRefreshLocked(bool isOnAc, bool force)
    {
        int targetHz = isOnAc ? config.PowerRefresh.AcRefreshRate : config.PowerRefresh.BatteryRefreshRate;
        if (targetHz <= 0) return GameDisplayOutcome.Ok();

        var cur = display.GetCurrentDisplay();
        if (cur.Width <= 0 || cur.Height <= 0)
            return GameDisplayOutcome.Fail(Lang.T("无法读取当前显示模式", "Failed to read current display mode"));
        if (!force && cur.RefreshRate == targetHz)
            return GameDisplayOutcome.Ok();

        var res = display.ApplyDisplay(cur.Width, cur.Height, targetHz, DisplayStretchPreset.Unchanged, temporary: true);
        if (!res.Success) return GameDisplayOutcome.Fail(res.Message);
        if (res.AppliedRefreshRate == cur.RefreshRate && !force) return GameDisplayOutcome.Ok();
        return GameDisplayOutcome.Ok(Lang.T(
            $"{(isOnAc ? "插电" : "电池")}模式，刷新率已切至 {res.AppliedRefreshRate} Hz",
            $"{(isOnAc ? "AC" : "Battery")} mode: switched refresh rate to {res.AppliedRefreshRate} Hz"));
    }

    GameDisplayRule FindMatchingRuleLocked(List<GameRunningProcess> procs)
    {
        int fgPid = processes.GetForegroundProcessId();
        if (fgPid > 0)
        {
            var fg = procs.FirstOrDefault(p => p.Pid == fgPid);
            if (fg != null)
            {
                foreach (var rule in config.Rules)
                {
                    if (!rule.Enabled || suppressedRuleIds.Contains(rule.Id)) continue;
                    if (rule.GetNormalizedProcessNames().Contains(fg.NormalizedName, StringComparer.OrdinalIgnoreCase))
                        return rule;
                }
            }
        }

        var running = new HashSet<string>(procs.Select(p => p.NormalizedName), StringComparer.OrdinalIgnoreCase);
        foreach (var rule in config.Rules)
        {
            if (!rule.Enabled || suppressedRuleIds.Contains(rule.Id)) continue;
            foreach (string name in rule.GetNormalizedProcessNames())
                if (running.Contains(name)) return rule;
        }
        return null;
    }

    bool IsActiveRuleRunningLocked(List<GameRunningProcess> procs) =>
        activeRule != null && IsRuleRunning(activeRule, procs, launchedPid);

    static bool IsRuleRunning(GameDisplayRule rule, List<GameRunningProcess> procs, int launchedPid)
    {
        if (launchedPid > 0 && procs.Any(p => p.Pid == launchedPid)) return true;
        var names = rule.GetNormalizedProcessNames();
        if (names.Count == 0) return false;
        foreach (var p in procs)
            if (names.Contains(p.NormalizedName, StringComparer.OrdinalIgnoreCase)) return true;
        return false;
    }

    DisplayRecoveryState LoadRecoveryStateLocked() =>
        string.IsNullOrEmpty(recoveryPath) ? null : DisplayRecoveryState.Load(recoveryPath);

    void SaveRecoveryStateLocked(DisplayRecoveryState rec)
    {
        if (string.IsNullOrEmpty(recoveryPath)) return;
        try { GameDisplayConfig.WriteJsonAtomic(recoveryPath, rec); } catch { }
    }

    void ClearRecoveryStateLocked()
    {
        if (string.IsNullOrEmpty(recoveryPath)) return;
        try { if (File.Exists(recoveryPath)) File.Delete(recoveryPath); } catch { }
    }

    void RaiseStateChanged()
    {
        try { StateChanged?.Invoke(); } catch { }
    }

    void RaiseDisplayApplied()
    {
        try { DisplayApplied?.Invoke(); } catch { }
    }
}
