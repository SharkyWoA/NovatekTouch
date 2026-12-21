using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace ShengControlCenter;

[Flags]
internal enum ChordMods : uint
{
    None   = 0,
    LCtrl  = 1 << 0,
    LAlt   = 1 << 1,
    LShift = 1 << 2,
    LWin   = 1 << 3,
    RCtrl  = 1 << 4,
    RAlt   = 1 << 5,
    RShift = 1 << 6,
    RWin   = 1 << 7,
}

internal sealed class ChordBinding
{
    // 0 = disabled
    public int Vk { get; set; }
    public int ScanCode { get; set; }
    public bool UseScanCode { get; set; }
    public bool Extended { get; set; }
    public uint Modifiers { get; set; }

    public bool IsActive => UseScanCode ? ScanCode > 0 && ScanCode <= 0xFF : Vk > 0 && Vk <= 0xFE;

    public ChordBinding Clone() => new()
    {
        Vk = Vk,
        ScanCode = ScanCode,
        UseScanCode = UseScanCode,
        Extended = Extended,
        Modifiers = Modifiers,
    };

    public string FormatLabel()
    {
        if (!IsActive) return Lang.T("已禁用", "Disabled");
        var parts = new List<string>(5);
        uint m = Modifiers;
        if ((m & (uint)ChordMods.LCtrl) != 0 && (m & (uint)ChordMods.RCtrl) != 0) parts.Add("LCtrl+RCtrl");
        else if ((m & (uint)ChordMods.LCtrl) != 0) parts.Add("Ctrl");
        else if ((m & (uint)ChordMods.RCtrl) != 0) parts.Add("RCtrl");

        if ((m & (uint)ChordMods.LAlt) != 0 && (m & (uint)ChordMods.RAlt) != 0) parts.Add("LAlt+RAlt");
        else if ((m & (uint)ChordMods.LAlt) != 0) parts.Add("Alt");
        else if ((m & (uint)ChordMods.RAlt) != 0) parts.Add("RAlt");

        if ((m & (uint)ChordMods.LShift) != 0 && (m & (uint)ChordMods.RShift) != 0) parts.Add("LShift+RShift");
        else if ((m & (uint)ChordMods.LShift) != 0) parts.Add("Shift");
        else if ((m & (uint)ChordMods.RShift) != 0) parts.Add("RShift");

        if ((m & (uint)ChordMods.LWin) != 0 && (m & (uint)ChordMods.RWin) != 0) parts.Add("LWin+RWin");
        else if ((m & (uint)ChordMods.LWin) != 0) parts.Add("Win");
        else if ((m & (uint)ChordMods.RWin) != 0) parts.Add("RWin");

        if (UseScanCode)
            parts.Add($"SC 0x{ScanCode:X2}{(Extended ? " E0" : "")}");
        else
            parts.Add(KeyCatalog.FormatVk(Vk));
        return string.Join(" + ", parts);
    }
}

internal sealed class KeyMappingConfig
{
    public bool Enabled { get; set; } = true;
    public ChordBinding VolumeDown { get; set; } = DefaultVolumeDown();
    public ChordBinding VolumeUp { get; set; } = DefaultVolumeUp();

    internal static ChordBinding DefaultVolumeDown() => new() { Vk = 0x2C, Extended = true }; // Print Screen
    internal static ChordBinding DefaultVolumeUp() => new() { Vk = 0x73, Modifiers = (uint)ChordMods.LAlt }; // Alt + F4

    internal byte EnabledMask
    {
        get
        {
            if (!Enabled) return 0;
            byte mask = 0;
            if (VolumeUp.IsActive) mask |= 1;
            if (VolumeDown.IsActive) mask |= 2;
            return mask;
        }
    }

    internal static uint ClampModifiers(uint raw) => raw & 0xFFu;
}

internal static class KeyCatalog
{
    internal readonly record struct KeyOption(int Vk, string Label);

    internal static readonly KeyOption[] Presets = BuildPresets();

    static KeyOption[] BuildPresets()
    {
        var list = new List<KeyOption>(128)
        {
            new(0x2C, "Print Screen"),
            new(0x1B, "Esc"),
            new(0x0D, "Enter"),
            new(0x20, "Space"),
            new(0x09, "Tab"),
            new(0x08, "Backspace"),
            new(0x2D, "Insert"),
            new(0x2E, "Delete"),
            new(0x24, "Home"),
            new(0x23, "End"),
            new(0x21, "Page Up"),
            new(0x22, "Page Down"),
            new(0x25, "Left"),
            new(0x26, "Up"),
            new(0x27, "Right"),
            new(0x28, "Down"),
            new(0x13, "Pause"),
            new(0x14, "Caps Lock"),
            new(0x90, "Num Lock"),
            new(0x91, "Scroll Lock"),
            new(0x5D, "Menu / Apps"),
            new(0x5F, "Sleep"),
            // Media & volume
            new(0xAD, "Volume Mute"),
            new(0xAE, "Volume Down"),
            new(0xAF, "Volume Up"),
            new(0xB3, "Media Play/Pause"),
            new(0xB2, "Media Stop"),
            new(0xB1, "Media Prev"),
            new(0xB0, "Media Next"),
            // Browser
            new(0xA6, "Browser Back"),
            new(0xA7, "Browser Forward"),
            new(0xA8, "Browser Refresh"),
            new(0xAC, "Browser Home"),
            // OEM punctuation
            new(0xC0, "` / ~"),
            new(0xBD, "- / _"),
            new(0xBB, "= / +"),
            new(0xDB, "[ / {"),
            new(0xDD, "] / }"),
            new(0xDC, "\\ / |"),
            new(0xBA, "; / :"),
            new(0xDE, "' / \""),
            new(0xBC, ", / <"),
            new(0xBE, ". / >"),
            new(0xBF, "/ / ?"),
            // Launchers
            new(0xB4, "Mail"),
            new(0xB5, "Media Select"),
            new(0xB6, "App 1"),
            new(0xB7, "App 2"),
        };
        for (int i = 0; i <= 9; i++) list.Add(new(0x30 + i, i.ToString()));
        for (int i = 0; i < 26; i++) list.Add(new(0x41 + i, ((char)('A' + i)).ToString()));
        for (int i = 1; i <= 24; i++) list.Add(new(0x6F + i, "F" + i));
        for (int i = 0; i <= 9; i++) list.Add(new(0x60 + i, "Num " + i));
        list.Add(new(0x6A, "Num *"));
        list.Add(new(0x6B, "Num +"));
        list.Add(new(0x6D, "Num -"));
        list.Add(new(0x6E, "Num ."));
        list.Add(new(0x6F, "Num /"));
        return list.ToArray();
    }

    internal static string FormatVk(int vk)
    {
        for (int i = 0; i < Presets.Length; i++)
            if (Presets[i].Vk == vk) return Presets[i].Label;
        return vk switch
        {
            0xA2 => "LCtrl",
            0xA3 => "RCtrl",
            0xA4 => "LAlt",
            0xA5 => "RAlt",
            0xA0 => "LShift",
            0xA1 => "RShift",
            0x5B => "LWin",
            0x5C => "RWin",
            _ => $"VK 0x{vk:X2}",
        };
    }

    internal static bool IsKnownExtendedVk(int vk) => vk is
        0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or
        0x2C or 0x2D or 0x2E or 0x5B or 0x5C or 0x5D or 0x5F or 0x6F or
        0x90 or 0xA3 or 0xA5 or 0xA6 or 0xA7 or 0xA8 or 0xA9 or 0xAA or
        0xAB or 0xAC or 0xAD or 0xAE or 0xAF or 0xB0 or 0xB1 or 0xB2 or
        0xB3 or 0xB4 or 0xB5 or 0xB6 or 0xB7;

    internal static bool TryParseCode(string raw, out int code)
    {
        code = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string s = raw.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return int.TryParse(s.AsSpan(2), System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out code);
        return int.TryParse(s, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out code);
    }
}

internal static class KeySender
{
    const uint INPUT_KEYBOARD = 1;
    const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    const uint KEYEVENTF_KEYUP = 0x0002;
    const uint KEYEVENTF_SCANCODE = 0x0008;
    const uint MAPVK_VK_TO_VSC_EX = 4;

    [StructLayout(LayoutKind.Sequential)]
    struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    struct INPUTUNION
    {
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public long pad0;
        [FieldOffset(8)] public long pad1;
        [FieldOffset(16)] public long pad2;
        [FieldOffset(24)] public long pad3;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct INPUT
    {
        public uint type;
        public INPUTUNION u;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

    static readonly (ChordMods Flag, ushort Vk, bool Extended)[] ModifierOrder =
    [
        (ChordMods.LCtrl,  0xA2, false),
        (ChordMods.RCtrl,  0xA3, true),
        (ChordMods.LAlt,   0xA4, false),
        (ChordMods.RAlt,   0xA5, true),
        (ChordMods.LShift, 0xA0, false),
        (ChordMods.RShift, 0xA1, false),
        (ChordMods.LWin,   0x5B, true),
        (ChordMods.RWin,   0x5C, true),
    ];

    static INPUT MakeVk(ushort vk, bool up, bool extended)
    {
        uint vsc = MapVirtualKeyW(vk, MAPVK_VK_TO_VSC_EX);
        uint flags = (up ? KEYEVENTF_KEYUP : 0u) | (extended || (vsc >> 8) == 0xE0 ? KEYEVENTF_EXTENDEDKEY : 0u);
        return new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new INPUTUNION { ki = new KEYBDINPUT { wVk = vk, wScan = (ushort)(vsc & 0xFF), dwFlags = flags } },
        };
    }

    static INPUT MakeScan(ushort scan, bool up, bool extended)
    {
        uint flags = KEYEVENTF_SCANCODE | (up ? KEYEVENTF_KEYUP : 0u) | (extended ? KEYEVENTF_EXTENDEDKEY : 0u);
        return new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new INPUTUNION { ki = new KEYBDINPUT { wVk = 0, wScan = scan, dwFlags = flags } },
        };
    }

    internal static bool Send(ChordBinding binding, out string error)
    {
        error = null;
        if (binding == null || !binding.IsActive) return false;

        // Only press modifiers that are not already physically held, and only release what we pressed.
        var pressedMods = new List<INPUT>(4);
        var releaseMods = new List<INPUT>(4);
        uint mask = KeyMappingConfig.ClampModifiers(binding.Modifiers);
        foreach (var (flag, vk, ext) in ModifierOrder)
        {
            if ((mask & (uint)flag) == 0) continue;
            bool alreadyDown = (GetAsyncKeyState(vk) & 0x8000) != 0;
            if (!alreadyDown)
            {
                pressedMods.Add(MakeVk(vk, false, ext));
                releaseMods.Add(MakeVk(vk, true, ext));
            }
        }

        INPUT keyDown, keyUp;
        if (binding.UseScanCode)
        {
            keyDown = MakeScan((ushort)binding.ScanCode, false, binding.Extended);
            keyUp = MakeScan((ushort)binding.ScanCode, true, binding.Extended);
        }
        else
        {
            bool ext = binding.Extended || KeyCatalog.IsKnownExtendedVk(binding.Vk);
            keyDown = MakeVk((ushort)binding.Vk, false, ext);
            keyUp = MakeVk((ushort)binding.Vk, true, ext);
        }

        int size = Marshal.SizeOf<INPUT>();
        int sentMods = 0;
        if (pressedMods.Count > 0)
        {
            var downArr = pressedMods.ToArray();
            sentMods = (int)SendInput((uint)downArr.Length, downArr, size);
        }

        uint sentKey = 0;
        if (sentMods == pressedMods.Count)
        {
            sentKey = SendInput(2, new[] { keyDown, keyUp }, size);
        }

        // Release only the modifiers that were actually injected (reverse order).
        uint released = 0;
        if (sentMods > 0)
        {
            var upArr = new INPUT[sentMods];
            for (int i = 0; i < sentMods; i++)
                upArr[i] = releaseMods[sentMods - 1 - i];
            released = SendInput((uint)upArr.Length, upArr, size);
        }

        if (sentMods != pressedMods.Count || sentKey != 2 || released != (uint)sentMods)
        {
            int err = Marshal.GetLastWin32Error();
            error = $"SendInput incomplete (mods={sentMods}/{pressedMods.Count}, key={sentKey}/2, rel={released}/{sentMods}, err={err})";
            return false;
        }
        return true;
    }
}

internal sealed class KeyChordListener : IDisposable
{
    const byte ChordReportId = 3;
    const byte ChordVolUp = 1;
    const byte ChordVolDown = 2;

    readonly Func<KeyMappingConfig> getConfig;
    readonly Action<string> onError;
    readonly CancellationTokenSource cts = new();
    readonly SemaphoreSlim wake = new(0, 1);
    readonly object stateLock = new();
    volatile bool connected;
    volatile bool forcePush;
    volatile bool disposed;
    int lastSentMask = -1;
    long lastRenewTick;
    int consecutiveSendFailures;
    readonly Task worker;

    internal bool Connected => connected;

    internal KeyChordListener(Func<KeyMappingConfig> getConfig, Action<string> onError)
    {
        this.getConfig = getConfig;
        this.onError = onError;
        worker = Task.Run(RunLoop);
    }

    internal void RequestSync(bool force = false)
    {
        if (disposed) return;
        if (force) forcePush = true;
        try { if (wake.CurrentCount == 0) wake.Release(); } catch (ObjectDisposedException) { }
    }

    async Task RunLoop()
    {
        SafeFileHandle handle = null;
        FileStream stream = null;
        byte[] buf = new byte[4];
        int backoffMs = 2000;

        try
        {
            while (!cts.IsCancellationRequested && !disposed)
            {
                if (handle == null || handle.IsInvalid || handle.IsClosed)
                {
                    stream?.Dispose();
                    stream = null;
                    handle?.Dispose();
                    handle = HardwareBackend.OpenChordDevice();
                    if (handle == null || handle.IsInvalid)
                    {
                        connected = false;
                        lastSentMask = -1;
                        try { await wake.WaitAsync(backoffMs, cts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
                        backoffMs = Math.Min(backoffMs + 2000, 10000);
                        continue;
                    }
                    backoffMs = 2000;
                    stream = new FileStream(handle, FileAccess.ReadWrite, 4, isAsync: true);
                    connected = true;
                    lastSentMask = -1;
                    lastRenewTick = 0;
                    consecutiveSendFailures = 0;
                }

                // Renew HID feature mask when changed, forced, or approaching lease expiry (3s cadence vs 12s driver lease).
                byte wantMask = getConfig().EnabledMask;
                long now = Environment.TickCount64;
                if (forcePush || wantMask != lastSentMask || unchecked(now - lastRenewTick) >= 2800)
                {
                    forcePush = false;
                    byte[] feat = new byte[] { ChordReportId, wantMask };
                    if (HardwareBackend.SetChordFeature(handle, feat))
                    {
                        lastSentMask = wantMask;
                        lastRenewTick = now;
                    }
                    else
                    {
                        connected = false;
                        stream?.Dispose();
                        stream = null;
                        handle?.Dispose();
                        handle = null;
                        continue;
                    }
                }

                // Wait for either an input report or the next 2.8s renewal deadline.
                try
                {
                    var readTask = stream.ReadAsync(buf, 0, buf.Length, cts.Token);
                    var delayTask = wake.WaitAsync(2800, cts.Token);
                    var finished = await Task.WhenAny(readTask, delayTask).ConfigureAwait(false);
                    if (finished == readTask)
                    {
                        int n = await readTask.ConfigureAwait(false);
                        if (n >= 2 && buf[0] == ChordReportId)
                        {
                            HandleChord(buf[1]);
                        }
                        else if (n == 0)
                        {
                            throw new IOException("HID stream closed");
                        }
                    }
                    else
                    {
                        // Renewal/config wake fired; abandon read safely by letting loop reuse stream?
                        // Wait: never start overlapping ReadAsync on FileStream! Cancel/reopen only on error.
                        while (!readTask.IsCompleted && !cts.IsCancellationRequested && !disposed)
                        {
                            byte m = getConfig().EnabledMask;
                            if (forcePush || m != lastSentMask || unchecked(Environment.TickCount64 - lastRenewTick) >= 2800)
                            {
                                forcePush = false;
                                if (!HardwareBackend.SetChordFeature(handle, new byte[] { ChordReportId, m }))
                                    throw new IOException("HidD_SetFeature failed");
                                lastSentMask = m;
                                lastRenewTick = Environment.TickCount64;
                            }
                            await wake.WaitAsync(2800, cts.Token).ConfigureAwait(false);
                        }
                        if (readTask.IsCompleted && !cts.IsCancellationRequested && !disposed)
                        {
                            int n = await readTask.ConfigureAwait(false);
                            if (n >= 2 && buf[0] == ChordReportId) HandleChord(buf[1]);
                            else if (n == 0) throw new IOException("HID stream closed");
                        }
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (Exception)
                {
                    connected = false;
                    lastSentMask = -1;
                    stream?.Dispose();
                    stream = null;
                    handle?.Dispose();
                    handle = null;
                    try { await Task.Delay(1000, cts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
                }
            }
        }
        finally
        {
            if (handle != null && !handle.IsInvalid && !handle.IsClosed)
            {
                try { HardwareBackend.SetChordFeature(handle, new byte[] { ChordReportId, 0 }); } catch { }
            }
            connected = false;
            stream?.Dispose();
            handle?.Dispose();
        }
    }

    void HandleChord(byte code)
    {
        var cfg = getConfig();
        if (!cfg.Enabled) return;
        ChordBinding binding = code switch
        {
            ChordVolUp => cfg.VolumeUp,
            ChordVolDown => cfg.VolumeDown,
            _ => null,
        };
        if (binding == null || !binding.IsActive) return;
        if (KeySender.Send(binding, out string err))
        {
            Interlocked.Exchange(ref consecutiveSendFailures, 0);
        }
        else
        {
            int fails = Interlocked.Increment(ref consecutiveSendFailures);
            onError?.Invoke(err ?? "SendInput failed");
            if (fails >= 3)
            {
                // Release lease if injection keeps failing (e.g. UIPI / locked desktop issue)
                lastSentMask = -1;
                forcePush = true;
            }
        }
    }

    public void Dispose()
    {
        lock (stateLock)
        {
            if (disposed) return;
            disposed = true;
        }
        cts.Cancel();
        try { if (wake.CurrentCount == 0) wake.Release(); } catch (ObjectDisposedException) { }
        try { worker.Wait(1500); } catch { }
        wake.Dispose();
        cts.Dispose();
    }
}
