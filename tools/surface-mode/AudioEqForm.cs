// AudioEqForm.cs - Pro 10-Band Parametric EQ & 6-Speaker Acoustic Control Center
// for Xiaomi Pad 6S Pro (sheng, QcomAudio v2.3.9.0+ \\.\WinShengAudioEq IOCTL).
// Compatible with .NET Framework 4.x C# 5.0 (csc.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll).

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ShengAudioEq {

public enum EqFilterType : byte {
    Bypass = 0,
    Peaking = 1,
    LowShelf = 2,
    HighShelf = 3,
    HighPass = 4,
    LowPass = 5
}

public class EqBand {
    public EqFilterType Type;
    public bool Enabled;
    public double FreqHz;
    public double GainDb;
    public double Q;

    public EqBand(EqFilterType type, bool enabled, double freqHz, double gainDb, double q) {
        Type = type;
        Enabled = enabled;
        FreqHz = freqHz;
        GainDb = gainDb;
        Q = q;
    }

    public EqBand Clone() {
        return new EqBand(Type, Enabled, FreqHz, GainDb, Q);
    }
}

public class EqProfile {
    public string Name;
    public uint PresetId;
    public bool Active;
    public int TweeterTrimDb;
    public bool AutoPreGain;
    public double ManualPreGainDb;
    public bool SoftLimiter;
    public EqBand[] Bands;

    public EqProfile() {
        Name = "PixelOS 原厂";
        PresetId = 0;
        Active = true;
        TweeterTrimDb = 6;
        AutoPreGain = true;
        ManualPreGainDb = -1.25;
        SoftLimiter = true;
        Bands = new EqBand[10];
    }

    public EqProfile Clone() {
        var p = new EqProfile();
        p.Name = Name;
        p.PresetId = PresetId;
        p.Active = Active;
        p.TweeterTrimDb = TweeterTrimDb;
        p.AutoPreGain = AutoPreGain;
        p.ManualPreGainDb = ManualPreGainDb;
        p.SoftLimiter = SoftLimiter;
        for (int i = 0; i < 10; i++) {
            p.Bands[i] = Bands[i] != null ? Bands[i].Clone() : new EqBand(EqFilterType.Peaking, false, 1000, 0, 1.0);
        }
        return p;
    }
}

public static class EqEngine {
    public const double SampleRate = 48000.0;
    public const double QScale = 134217728.0; // 1 << 27 (Q5.27)
    public const uint Magic = 0x31514551U;    // 'QEQ1'
    public const uint Version = 1U;
    public const uint FlagPersist = 0x00000001U;
    public const uint FlagSoftClip = 0x00000002U;
    public const uint IoctlGetEq = 0x00222004U;
    public const uint IoctlSetEq = 0x00222008U;
    public const uint IoctlResetEq = 0x0022200CU;
    public const int BlobSize = 312;

    const uint GenericRead = 0x80000000U;
    const uint GenericWrite = 0x40000000U;
    const uint FileShareReadWrite = 0x00000003U;
    const uint OpenExisting = 3U;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateFile(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition,
        uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(
        IntPtr hDevice, uint dwIoControlCode,
        byte[] lpInBuffer, int nInBufferSize,
        byte[] lpOutBuffer, int nOutBufferSize,
        out int lpBytesReturned, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr hObject);

    public struct BiquadD {
        public double b0, b1, b2, a1, a2; // normalized (a0 = 1)
    }

    public static BiquadD ComputeBiquad(EqBand b) {
        if (b == null || !b.Enabled || b.Type == EqFilterType.Bypass) {
            return new BiquadD { b0 = 1.0, b1 = 0.0, b2 = 0.0, a1 = 0.0, a2 = 0.0 };
        }
        double fc = Math.Max(20.0, Math.Min(20000.0, b.FreqHz));
        double q = Math.Max(0.25, Math.Min(10.0, b.Q));
        double g = Math.Max(-15.0, Math.Min(15.0, b.GainDb));
        if ((b.Type == EqFilterType.Peaking || b.Type == EqFilterType.LowShelf || b.Type == EqFilterType.HighShelf) && Math.Abs(g) < 0.01) {
            return new BiquadD { b0 = 1.0, b1 = 0.0, b2 = 0.0, a1 = 0.0, a2 = 0.0 };
        }

        double w0 = 2.0 * Math.PI * fc / SampleRate;
        double cw = Math.Cos(w0);
        double sw = Math.Sin(w0);
        double alpha = sw / (2.0 * q);
        double b0 = 1.0, b1 = 0.0, b2 = 0.0, a0 = 1.0, a1 = 0.0, a2 = 0.0;

        switch (b.Type) {
            case EqFilterType.HighPass:
                b0 = (1.0 + cw) * 0.5;
                b1 = -(1.0 + cw);
                b2 = (1.0 + cw) * 0.5;
                a0 = 1.0 + alpha;
                a1 = -2.0 * cw;
                a2 = 1.0 - alpha;
                break;
            case EqFilterType.LowPass:
                b0 = (1.0 - cw) * 0.5;
                b1 = 1.0 - cw;
                b2 = (1.0 - cw) * 0.5;
                a0 = 1.0 + alpha;
                a1 = -2.0 * cw;
                a2 = 1.0 - alpha;
                break;
            case EqFilterType.Peaking: {
                double A = Math.Pow(10.0, g / 40.0);
                b0 = 1.0 + alpha * A;
                b1 = -2.0 * cw;
                b2 = 1.0 - alpha * A;
                a0 = 1.0 + alpha / A;
                a1 = -2.0 * cw;
                a2 = 1.0 - alpha / A;
                break;
            }
            case EqFilterType.LowShelf: {
                double A = Math.Pow(10.0, g / 40.0);
                double sq = 2.0 * Math.Sqrt(A) * alpha;
                b0 = A * ((A + 1.0) - (A - 1.0) * cw + sq);
                b1 = 2.0 * A * ((A - 1.0) - (A + 1.0) * cw);
                b2 = A * ((A + 1.0) - (A - 1.0) * cw - sq);
                a0 = (A + 1.0) + (A - 1.0) * cw + sq;
                a1 = -2.0 * ((A - 1.0) + (A + 1.0) * cw);
                a2 = (A + 1.0) + (A - 1.0) * cw - sq;
                break;
            }
            case EqFilterType.HighShelf: {
                double A = Math.Pow(10.0, g / 40.0);
                double sq = 2.0 * Math.Sqrt(A) * alpha;
                b0 = A * ((A + 1.0) + (A - 1.0) * cw + sq);
                b1 = -2.0 * A * ((A - 1.0) + (A + 1.0) * cw);
                b2 = A * ((A + 1.0) + (A - 1.0) * cw - sq);
                a0 = (A + 1.0) - (A - 1.0) * cw + sq;
                a1 = 2.0 * ((A - 1.0) - (A + 1.0) * cw);
                a2 = (A + 1.0) - (A - 1.0) * cw - sq;
                break;
            }
        }
        return new BiquadD { b0 = b0 / a0, b1 = b1 / a0, b2 = b2 / a0, a1 = a1 / a0, a2 = a2 / a0 };
    }

    public static double EvalBiquadDb(BiquadD c, double freqHz) {
        double w = 2.0 * Math.PI * freqHz / SampleRate;
        double cw = Math.Cos(w);
        double sw = Math.Sin(w);
        double c2w = Math.Cos(2.0 * w);
        double s2w = Math.Sin(2.0 * w);
        double nr = c.b0 + c.b1 * cw + c.b2 * c2w;
        double ni = -(c.b1 * sw + c.b2 * s2w);
        double dr = 1.0 + c.a1 * cw + c.a2 * c2w;
        double di = -(c.a1 * sw + c.a2 * s2w);
        double mag2 = (nr * nr + ni * ni) / Math.Max(1e-24, dr * dr + di * di);
        return 10.0 * Math.Log10(Math.Max(1e-12, mag2));
    }

    public static double EvalProfileDb(EqProfile p, double freqHz, bool includePreGain) {
        if (p == null || !p.Active) return 0.0;
        double db = includePreGain ? ComputeEffectivePreGainDb(p) : 0.0;
        for (int i = 0; i < 10; i++) {
            if (p.Bands[i] != null && p.Bands[i].Enabled && p.Bands[i].Type != EqFilterType.Bypass) {
                db += EvalBiquadDb(ComputeBiquad(p.Bands[i]), freqHz);
            }
        }
        return db;
    }

    public static double ComputePeakRawDb(EqProfile p) {
        if (p == null || !p.Active) return 0.0;
        BiquadD[] cs = new BiquadD[10];
        int n = 0;
        for (int i = 0; i < 10; i++) {
            if (p.Bands[i] != null && p.Bands[i].Enabled && p.Bands[i].Type != EqFilterType.Bypass) {
                cs[n++] = ComputeBiquad(p.Bands[i]);
            }
        }
        if (n == 0) return 0.0;
        double peak = -100.0;
        const int steps = 200;
        double logMin = Math.Log10(20.0);
        double logMax = Math.Log10(22000.0);
        for (int s = 0; s <= steps; s++) {
            double f = Math.Pow(10.0, logMin + (logMax - logMin) * s / steps);
            double db = 0.0;
            for (int k = 0; k < n; k++) db += EvalBiquadDb(cs[k], f);
            if (db > peak) peak = db;
        }
        return peak;
    }

    public static double ComputeEffectivePreGainDb(EqProfile p) {
        if (p == null || !p.Active) return 0.0;
        if (p.AutoPreGain) {
            double peak = ComputePeakRawDb(p);
            return peak > 0.0 ? -(peak + 0.15) : 0.0;
        }
        return Math.Max(-15.0, Math.Min(6.0, p.ManualPreGainDb));
    }

    public static byte[] SerializeBlob(EqProfile p, bool persist) {
        byte[] buf = new byte[BlobSize];
        using (var ms = new MemoryStream(buf))
        using (var bw = new BinaryWriter(ms)) {
            uint flags = (p.SoftLimiter ? FlagSoftClip : 0U) | (persist ? FlagPersist : 0U);
            double preDb = ComputeEffectivePreGainDb(p);
            uint preQ15 = (uint)Math.Max(0, Math.Min(65536, (int)Math.Round(Math.Pow(10.0, preDb / 20.0) * 32768.0)));
            uint trim = (uint)Math.Max(0, Math.Min(18, p.TweeterTrimDb));

            // Pack active stages first for DSP speed, keep full 10-slot metadata in original band slots
            var activeCoeffs = new List<BiquadD>();
            for (int i = 0; i < 10; i++) {
                if (p.Bands[i] != null && p.Bands[i].Enabled && p.Bands[i].Type != EqFilterType.Bypass) {
                    activeCoeffs.Add(ComputeBiquad(p.Bands[i]));
                }
            }

            bw.Write(Magic);
            bw.Write(Version);
            bw.Write(flags);
            bw.Write(p.Active ? 1U : 0U);
            bw.Write(trim);
            bw.Write(preQ15);
            bw.Write((uint)activeCoeffs.Count);
            bw.Write(p.PresetId);

            for (int i = 0; i < 10; i++) {
                if (i < activeCoeffs.Count) {
                    BiquadD c = activeCoeffs[i];
                    bw.Write((int)Math.Round(c.b0 * QScale));
                    bw.Write((int)Math.Round(c.b1 * QScale));
                    bw.Write((int)Math.Round(c.b2 * QScale));
                    bw.Write((int)Math.Round(-c.a1 * QScale));
                    bw.Write((int)Math.Round(-c.a2 * QScale));
                } else {
                    bw.Write((int)QScale);
                    bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0);
                }
            }

            for (int i = 0; i < 10; i++) {
                EqBand b = p.Bands[i] ?? new EqBand(EqFilterType.Peaking, false, 1000, 0, 1.0);
                bw.Write((byte)b.Type);
                bw.Write((byte)(b.Enabled ? 1 : 0));
                bw.Write((ushort)Math.Max(20, Math.Min(22000, (int)Math.Round(b.FreqHz))));
                bw.Write((short)Math.Max(-180, Math.Min(180, (int)Math.Round(b.GainDb * 10.0))));
                bw.Write((ushort)Math.Max(20, Math.Min(1200, (int)Math.Round(b.Q * 100.0))));
            }
        }
        return buf;
    }

    public static EqProfile DeserializeBlob(byte[] buf) {
        if (buf == null || buf.Length < BlobSize) return null;
        using (var ms = new MemoryStream(buf))
        using (var br = new BinaryReader(ms)) {
            uint magic = br.ReadUInt32();
            uint ver = br.ReadUInt32();
            if (magic != Magic || ver != Version) return null;
            uint flags = br.ReadUInt32();
            uint mode = br.ReadUInt32();
            uint trim = br.ReadUInt32();
            uint preQ15 = br.ReadUInt32();
            br.ReadUInt32(); // num_stages
            uint presetId = br.ReadUInt32();

            // Skip 10 * 20 bytes of Q5.27 coefficients
            ms.Seek(32 + 200, SeekOrigin.Begin);

            var p = new EqProfile();
            p.PresetId = presetId;
            p.Active = (mode != 0U);
            p.TweeterTrimDb = (int)Math.Min(18U, trim);
            p.SoftLimiter = ((flags & FlagSoftClip) != 0U);
            double preDb = (preQ15 > 0U) ? 20.0 * Math.Log10(preQ15 / 32768.0) : -30.0;
            p.ManualPreGainDb = Math.Round(preDb, 2);
            for (int i = 0; i < 10; i++) {
                byte ft = br.ReadByte();
                byte en = br.ReadByte();
                ushort freq = br.ReadUInt16();
                short gain10 = br.ReadInt16();
                ushort q100 = br.ReadUInt16();
                if (freq < 20) freq = 1000;
                if (q100 < 25) q100 = 100;
                p.Bands[i] = new EqBand((EqFilterType)ft, en != 0, freq, gain10 / 10.0, q100 / 100.0);
            }
            double autoDb = Math.Round(ComputeEffectivePreGainDb(p), 1);
            p.AutoPreGain = Math.Abs(autoDb - Math.Round(preDb, 1)) <= 0.35;
            p.Name = GetPresetNameById(presetId);
            return p;
        }
    }

    public static bool TryGetFromDriver(out EqProfile profile, out string err) {
        profile = null;
        err = null;
        IntPtr h = CreateFile(@"\\.\WinShengAudioEq", GenericRead | GenericWrite, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0U, IntPtr.Zero);
        if (h == IntPtr.Zero || h == new IntPtr(-1)) {
            err = "未检测到 QcomAudio v2.3.9.0+ 实时调音接口（code=" + Marshal.GetLastWin32Error() + "）";
            return false;
        }
        try {
            byte[] outBuf = new byte[BlobSize];
            int ret = 0;
            if (!DeviceIoControl(h, IoctlGetEq, null, 0, outBuf, outBuf.Length, out ret, IntPtr.Zero) || ret < BlobSize) {
                err = "读取驱动 EQ 配置失败（code=" + Marshal.GetLastWin32Error() + "）";
                return false;
            }
            profile = DeserializeBlob(outBuf);
            return profile != null;
        } finally {
            CloseHandle(h);
        }
    }

    public static bool TrySetToDriver(EqProfile profile, bool persist, out string err) {
        err = null;
        byte[] inBuf = SerializeBlob(profile, persist);
        IntPtr h = CreateFile(@"\\.\WinShengAudioEq", GenericRead | GenericWrite, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0U, IntPtr.Zero);
        if (h == IntPtr.Zero || h == new IntPtr(-1)) {
            err = "未检测到 QcomAudio v2.3.9.0+ 实时调音接口（请先升级驱动）";
            return false;
        }
        try {
            byte[] outBuf = new byte[BlobSize];
            int ret = 0;
            if (!DeviceIoControl(h, IoctlSetEq, inBuf, inBuf.Length, outBuf, outBuf.Length, out ret, IntPtr.Zero)) {
                err = "应用 EQ 失败（code=" + Marshal.GetLastWin32Error() + "）";
                return false;
            }
            return true;
        } finally {
            CloseHandle(h);
        }
    }

    public static string GetPresetNameById(uint id) {
        switch (id) {
            case 0: return "PixelOS 原厂均衡";
            case 1: return "流行人声";
            case 2: return "音游清脆";
            case 3: return "影院低音";
            case 4: return "柔和护耳";
            case 5: return "原始直出 (Bypass)";
            default: return "自定义";
        }
    }

    public static EqProfile BuildPreset(uint id) {
        var p = new EqProfile();
        p.PresetId = id;
        p.Name = GetPresetNameById(id);
        p.Active = (id != 5U);
        p.AutoPreGain = true;
        p.SoftLimiter = true;

        switch (id) {
            case 0: // PixelOS sheng speaker_landscape exact
                p.TweeterTrimDb = 6;
                p.Bands = new EqBand[] {
                    new EqBand(EqFilterType.HighPass,  true,    70,  0.0, 0.71),
                    new EqBand(EqFilterType.Peaking,   true,   190,  2.0, 0.90),
                    new EqBand(EqFilterType.Peaking,   true,   520, -6.0, 1.10),
                    new EqBand(EqFilterType.Peaking,   true,  4600, -2.5, 1.40),
                    new EqBand(EqFilterType.Peaking,   true,  9000, -5.0, 1.50),
                    new EqBand(EqFilterType.HighShelf, true,  7800, -6.0, 0.75),
                    new EqBand(EqFilterType.Peaking,   false,  120,  0.0, 1.00),
                    new EqBand(EqFilterType.Peaking,   false, 1000,  0.0, 1.00),
                    new EqBand(EqFilterType.Peaking,   false, 2500,  0.0, 1.00),
                    new EqBand(EqFilterType.Peaking,   false,14000,  0.0, 1.00)
                };
                break;
            case 1: // 流行人声
                p.TweeterTrimDb = 5;
                p.Bands = new EqBand[] {
                    new EqBand(EqFilterType.HighPass,  true,    75,  0.0, 0.71),
                    new EqBand(EqFilterType.Peaking,   true,   180,  1.5, 0.90),
                    new EqBand(EqFilterType.Peaking,   true,   520, -6.5, 1.10),
                    new EqBand(EqFilterType.Peaking,   true,  1800,  2.2, 1.10),
                    new EqBand(EqFilterType.Peaking,   true,  3200,  1.5, 1.30),
                    new EqBand(EqFilterType.Peaking,   true,  5200, -3.0, 1.50),
                    new EqBand(EqFilterType.Peaking,   true,  9000, -5.5, 1.50),
                    new EqBand(EqFilterType.HighShelf, true,  8000, -5.5, 0.75),
                    new EqBand(EqFilterType.Peaking,   false,  120,  0.0, 1.00),
                    new EqBand(EqFilterType.Peaking,   false,14000,  0.0, 1.00)
                };
                break;
            case 2: // 音游清脆
                p.TweeterTrimDb = 4;
                p.Bands = new EqBand[] {
                    new EqBand(EqFilterType.HighPass,  true,    80,  0.0, 0.71),
                    new EqBand(EqFilterType.Peaking,   true,   150,  2.5, 1.00),
                    new EqBand(EqFilterType.Peaking,   true,   520, -6.0, 1.15),
                    new EqBand(EqFilterType.Peaking,   true,  2600,  1.8, 1.20),
                    new EqBand(EqFilterType.Peaking,   true,  5500, -2.0, 1.50),
                    new EqBand(EqFilterType.Peaking,   true,  9000, -4.5, 1.50),
                    new EqBand(EqFilterType.HighShelf, true,  9500, -4.0, 0.75),
                    new EqBand(EqFilterType.Peaking,   false, 1000,  0.0, 1.00),
                    new EqBand(EqFilterType.Peaking,   false, 4000,  0.0, 1.00),
                    new EqBand(EqFilterType.Peaking,   false,14000,  0.0, 1.00)
                };
                break;
            case 3: // 影院低音
                p.TweeterTrimDb = 7;
                p.Bands = new EqBand[] {
                    new EqBand(EqFilterType.HighPass,  true,    55,  0.0, 0.71),
                    new EqBand(EqFilterType.LowShelf,  true,   160,  4.0, 0.75),
                    new EqBand(EqFilterType.Peaking,   true,   500, -6.5, 1.10),
                    new EqBand(EqFilterType.Peaking,   true,  2000,  1.5, 1.00),
                    new EqBand(EqFilterType.Peaking,   true,  4800, -3.0, 1.40),
                    new EqBand(EqFilterType.Peaking,   true,  9000, -5.5, 1.50),
                    new EqBand(EqFilterType.HighShelf, true,  7500, -6.5, 0.75),
                    new EqBand(EqFilterType.Peaking,   false,  100,  0.0, 1.00),
                    new EqBand(EqFilterType.Peaking,   false, 1000,  0.0, 1.00),
                    new EqBand(EqFilterType.Peaking,   false,14000,  0.0, 1.00)
                };
                break;
            case 4: // 柔和护耳
                p.TweeterTrimDb = 8;
                p.Bands = new EqBand[] {
                    new EqBand(EqFilterType.HighPass,  true,    70,  0.0, 0.71),
                    new EqBand(EqFilterType.Peaking,   true,   200,  2.0, 0.90),
                    new EqBand(EqFilterType.Peaking,   true,   520, -6.0, 1.10),
                    new EqBand(EqFilterType.Peaking,   true,  3500, -2.5, 1.20),
                    new EqBand(EqFilterType.Peaking,   true,  6500, -4.0, 1.30),
                    new EqBand(EqFilterType.Peaking,   true,  9000, -6.0, 1.50),
                    new EqBand(EqFilterType.HighShelf, true,  7000, -7.5, 0.70),
                    new EqBand(EqFilterType.Peaking,   false, 1000,  0.0, 1.00),
                    new EqBand(EqFilterType.Peaking,   false, 2200,  0.0, 1.00),
                    new EqBand(EqFilterType.Peaking,   false,14000,  0.0, 1.00)
                };
                break;
            default: // 5: 原始直出 (Bypass)
                p = BuildPreset(0);
                p.PresetId = 5;
                p.Name = GetPresetNameById(5);
                p.Active = false;
                p.TweeterTrimDb = 0;
                break;
        }
        return p;
    }

    // EqualizerAPO / AutoEQ .txt import
    public static EqProfile ImportEqualizerApo(string text, string name) {
        var p = BuildPreset(0);
        p.PresetId = 255;
        p.Name = string.IsNullOrEmpty(name) ? "导入配置" : name;
        p.Active = true;
        for (int i = 0; i < 10; i++) {
            p.Bands[i] = new EqBand(EqFilterType.Peaking, false, 1000, 0, 1.0);
        }
        int slot = 0;
        string[] lines = text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var rxPre = new Regex(@"^\s*Preamp:\s*([+-]?\d+(?:\.\d+)?)\s*dB", RegexOptions.IgnoreCase);
        var rxFlt = new Regex(@"^\s*Filter\s+\d+:\s*(ON|OFF)\s+(PK|PEQ|LS|LSC|HS|HSC|HP|HPQ|LP|LPQ)\s+Fc\s+(\d+(?:\.\d+)?)\s*Hz(?:\s+Gain\s+([+-]?\d+(?:\.\d+)?)\s*dB)?(?:\s+Q\s+(\d+(?:\.\d+)?))?", RegexOptions.IgnoreCase);
        foreach (string line in lines) {
            Match mp = rxPre.Match(line);
            if (mp.Success) {
                double v;
                if (double.TryParse(mp.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) {
                    p.AutoPreGain = false;
                    p.ManualPreGainDb = Math.Max(-15.0, Math.Min(6.0, v));
                }
                continue;
            }
            Match mf = rxFlt.Match(line);
            if (mf.Success && slot < 10) {
                bool on = mf.Groups[1].Value.Equals("ON", StringComparison.OrdinalIgnoreCase);
                string t = mf.Groups[2].Value.ToUpperInvariant();
                EqFilterType ft = EqFilterType.Peaking;
                if (t == "LS" || t == "LSC") ft = EqFilterType.LowShelf;
                else if (t == "HS" || t == "HSC") ft = EqFilterType.HighShelf;
                else if (t == "HP" || t == "HPQ") ft = EqFilterType.HighPass;
                else if (t == "LP" || t == "LPQ") ft = EqFilterType.LowPass;
                double fc = 1000.0, g = 0.0, q = 0.71;
                double.TryParse(mf.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out fc);
                if (mf.Groups[4].Success) double.TryParse(mf.Groups[4].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out g);
                if (mf.Groups[5].Success) double.TryParse(mf.Groups[5].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out q);
                p.Bands[slot++] = new EqBand(ft, on, Math.Max(20.0, Math.Min(20000.0, fc)), Math.Max(-15.0, Math.Min(15.0, g)), Math.Max(0.25, Math.Min(8.0, q)));
            }
        }
        return p;
    }

    public static string ExportEqualizerApo(EqProfile p) {
        var sb = new StringBuilder();
        sb.AppendLine("# Xiaomi Pad 6S Pro (sheng) QcomAudio Pro EQ Export");
        sb.AppendLine("# TweeterTrimDb: " + p.TweeterTrimDb.ToString(CultureInfo.InvariantCulture));
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "Preamp: {0:0.00} dB", ComputeEffectivePreGainDb(p)));
        for (int i = 0; i < 10; i++) {
            EqBand b = p.Bands[i];
            string tok = "PK";
            if (b.Type == EqFilterType.LowShelf) tok = "LSC";
            else if (b.Type == EqFilterType.HighShelf) tok = "HSC";
            else if (b.Type == EqFilterType.HighPass) tok = "HPQ";
            else if (b.Type == EqFilterType.LowPass) tok = "LPQ";
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "Filter {0}: {1} {2} Fc {3:0} Hz Gain {4:0.0} dB Q {5:0.00}",
                i + 1, b.Enabled ? "ON" : "OFF", tok, b.FreqHz, b.GainDb, b.Q));
        }
        return sb.ToString();
    }

    // Custom user presets storage (%AppData%\WinSheng\audio_eq_presets.ini)
    static string GetCustomPresetFile() {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinSheng");
        try { Directory.CreateDirectory(dir); } catch {}
        return Path.Combine(dir, "audio_eq_presets.ini");
    }

    public static List<EqProfile> LoadCustomPresets() {
        var list = new List<EqProfile>();
        string path = GetCustomPresetFile();
        if (!File.Exists(path)) return list;
        try {
            string[] lines = File.ReadAllLines(path, Encoding.UTF8);
            foreach (string raw in lines) {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                string[] parts = line.Split('|');
                if (parts.Length < 16) continue;
                var p = new EqProfile();
                p.PresetId = 255;
                p.Name = parts[0];
                p.Active = (parts[1] == "1");
                int.TryParse(parts[2], out p.TweeterTrimDb);
                p.AutoPreGain = (parts[3] == "1");
                double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out p.ManualPreGainDb);
                p.SoftLimiter = (parts[5] == "1");
                for (int i = 0; i < 10; i++) {
                    string[] bp = parts[6 + i].Split(',');
                    if (bp.Length < 5) {
                        p.Bands[i] = new EqBand(EqFilterType.Peaking, false, 1000, 0, 1.0);
                    } else {
                        int ft = 1; int.TryParse(bp[0], out ft);
                        bool en = (bp[1] == "1");
                        double fc = 1000, g = 0, q = 1;
                        double.TryParse(bp[2], NumberStyles.Float, CultureInfo.InvariantCulture, out fc);
                        double.TryParse(bp[3], NumberStyles.Float, CultureInfo.InvariantCulture, out g);
                        double.TryParse(bp[4], NumberStyles.Float, CultureInfo.InvariantCulture, out q);
                        p.Bands[i] = new EqBand((EqFilterType)ft, en, fc, g, q);
                    }
                }
                list.Add(p);
            }
        } catch {}
        return list;
    }

    public static void SaveCustomPresets(List<EqProfile> list) {
        string path = GetCustomPresetFile();
        var sb = new StringBuilder();
        sb.AppendLine("# WinSheng Custom Speaker EQ Presets");
        foreach (EqProfile p in list) {
            string safeName = (p.Name ?? "自定义").Replace("|", "-").Replace("\r", "").Replace("\n", "");
            sb.Append(safeName).Append('|')
              .Append(p.Active ? "1" : "0").Append('|')
              .Append(p.TweeterTrimDb.ToString(CultureInfo.InvariantCulture)).Append('|')
              .Append(p.AutoPreGain ? "1" : "0").Append('|')
              .Append(p.ManualPreGainDb.ToString("0.00", CultureInfo.InvariantCulture)).Append('|')
              .Append(p.SoftLimiter ? "1" : "0");
            for (int i = 0; i < 10; i++) {
                EqBand b = p.Bands[i] ?? new EqBand(EqFilterType.Peaking, false, 1000, 0, 1.0);
                sb.Append('|')
                  .Append(((int)b.Type).ToString(CultureInfo.InvariantCulture)).Append(',')
                  .Append(b.Enabled ? "1" : "0").Append(',')
                  .Append(b.FreqHz.ToString("0", CultureInfo.InvariantCulture)).Append(',')
                  .Append(b.GainDb.ToString("0.0", CultureInfo.InvariantCulture)).Append(',')
                  .Append(b.Q.ToString("0.00", CultureInfo.InvariantCulture));
            }
            sb.AppendLine();
        }
        try { File.WriteAllText(path, sb.ToString(), Encoding.UTF8); } catch {}
    }
}

public class EqGraphControl : Control {
    public EqProfile Profile;
    public EqProfile ReferenceProfile;
    public bool ShowReference = true;
    public int SelectedBand = 0;
    public event Action<int> BandSelected;
    public event Action<int, bool> BandChanged; // (bandIdx, isCommit)

    int dragBand = -1;
    int hoverBand = -1;
    readonly float dpiScale;

    static readonly double[] FreqGrid = new double[] { 20, 30, 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000 };
    static readonly string[] FreqLabels = new string[] { "20", "30", "50", "100", "200", "500", "1k", "2k", "5k", "10k", "20k" };
    static readonly double[] DbGrid = new double[] { -15, -10, -5, 0, 5, 10, 15 };
    const double MinFreq = 20.0;
    const double MaxFreq = 20000.0;
    const double MinDb = -16.0;
    const double MaxDb = 16.0;

    static readonly Color[] BandColors = new Color[] {
        Color.FromArgb(248, 113, 113), Color.FromArgb(251, 146, 60),
        Color.FromArgb(250, 204, 21),  Color.FromArgb(74, 222, 128),
        Color.FromArgb(45, 212, 191),  Color.FromArgb(56, 189, 248),
        Color.FromArgb(129, 140, 248), Color.FromArgb(192, 132, 252),
        Color.FromArgb(244, 114, 182), Color.FromArgb(148, 163, 184)
    };

    public EqGraphControl(float scale) {
        dpiScale = scale;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.FromArgb(18, 22, 30);
    }

    RectangleF PlotRect() {
        float ml = 42f * dpiScale;
        float mr = 16f * dpiScale;
        float mt = 14f * dpiScale;
        float mb = 26f * dpiScale;
        return new RectangleF(ml, mt, Math.Max(40f, Width - ml - mr), Math.Max(40f, Height - mt - mb));
    }

    float FreqToX(double f, RectangleF r) {
        double lf = Math.Log10(Math.Max(MinFreq, Math.Min(MaxFreq, f)));
        double t = (lf - Math.Log10(MinFreq)) / (Math.Log10(MaxFreq) - Math.Log10(MinFreq));
        return r.Left + (float)(t * r.Width);
    }

    double XToFreq(float x, RectangleF r) {
        double t = Math.Max(0.0, Math.Min(1.0, (x - r.Left) / r.Width));
        return Math.Pow(10.0, Math.Log10(MinFreq) + t * (Math.Log10(MaxFreq) - Math.Log10(MinFreq)));
    }

    float DbToY(double db, RectangleF r) {
        double t = (MaxDb - Math.Max(MinDb, Math.Min(MaxDb, db))) / (MaxDb - MinDb);
        return r.Top + (float)(t * r.Height);
    }

    double YToDb(float y, RectangleF r) {
        double t = Math.Max(0.0, Math.Min(1.0, (y - r.Top) / r.Height));
        return Math.Max(-15.0, Math.Min(15.0, MaxDb - t * (MaxDb - MinDb)));
    }

    PointF BandNodePos(int idx, RectangleF r) {
        EqBand b = Profile.Bands[idx];
        double yDb = (b.Type == EqFilterType.HighPass || b.Type == EqFilterType.LowPass) ? -3.0 : b.GainDb;
        return new PointF(FreqToX(b.FreqHz, r), DbToY(yDb, r));
    }

    int HitTestBand(Point pt) {
        if (Profile == null) return -1;
        RectangleF r = PlotRect();
        float hitR = 14f * dpiScale;
        int best = -1;
        float bestD = hitR * hitR;
        for (int i = 0; i < 10; i++) {
            EqBand b = Profile.Bands[i];
            if (b == null) continue;
            if (!b.Enabled && i != SelectedBand) continue;
            PointF p = BandNodePos(i, r);
            float dx = pt.X - p.X, dy = pt.Y - p.Y;
            float d2 = dx * dx + dy * dy;
            if (d2 <= bestD) { bestD = d2; best = i; }
        }
        return best;
    }

    protected override void OnMouseDown(MouseEventArgs e) {
        base.OnMouseDown(e);
        if (Profile == null || e.Button != MouseButtons.Left) return;
        int hit = HitTestBand(e.Location);
        if (hit >= 0) {
            SelectedBand = hit;
            dragBand = hit;
            Capture = true;
            if (BandSelected != null) BandSelected(hit);
            Invalidate();
        }
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e) {
        base.OnMouseDoubleClick(e);
        if (Profile == null) return;
        int hit = HitTestBand(e.Location);
        if (hit >= 0) {
            Profile.Bands[hit].Enabled = !Profile.Bands[hit].Enabled;
            Profile.PresetId = 255;
            if (BandChanged != null) BandChanged(hit, true);
            Invalidate();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e) {
        base.OnMouseMove(e);
        if (Profile == null) return;
        RectangleF r = PlotRect();
        if (dragBand >= 0 && Capture) {
            EqBand b = Profile.Bands[dragBand];
            b.FreqHz = Math.Round(XToFreq(e.X, r));
            if (b.Type != EqFilterType.HighPass && b.Type != EqFilterType.LowPass) {
                b.GainDb = Math.Round(YToDb(e.Y, r) * 10.0) / 10.0;
            }
            if (!b.Enabled) b.Enabled = true;
            Profile.Active = true;
            Profile.PresetId = 255;
            if (BandChanged != null) BandChanged(dragBand, false);
            Invalidate();
        } else {
            int h = HitTestBand(e.Location);
            if (h != hoverBand) {
                hoverBand = h;
                Cursor = (h >= 0) ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }
    }

    protected override void OnMouseUp(MouseEventArgs e) {
        base.OnMouseUp(e);
        if (dragBand >= 0) {
            int b = dragBand;
            dragBand = -1;
            Capture = false;
            if (BandChanged != null) BandChanged(b, true);
            Invalidate();
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e) {
        base.OnMouseWheel(e);
        if (Profile == null) return;
        int target = (hoverBand >= 0) ? hoverBand : SelectedBand;
        if (target < 0 || target >= 10) return;
        EqBand b = Profile.Bands[target];
        double factor = (e.Delta > 0) ? 1.12 : (1.0 / 1.12);
        b.Q = Math.Round(Math.Max(0.25, Math.Min(8.0, b.Q * factor)), 2);
        Profile.PresetId = 255;
        if (BandChanged != null) BandChanged(target, true);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e) {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        RectangleF r = PlotRect();
        using (var bg = new LinearGradientBrush(ClientRectangle, Color.FromArgb(20, 25, 35), Color.FromArgb(13, 17, 24), 90f)) {
            g.FillRectangle(bg, ClientRectangle);
        }

        using (var gridPen = new Pen(Color.FromArgb(36, 44, 58), 1f))
        using (var zeroPen = new Pen(Color.FromArgb(80, 96, 122), 1.2f))
        using (var labelFont = new Font("Segoe UI", 8.5f * dpiScale, FontStyle.Regular, GraphicsUnit.Pixel))
        using (var labelBrush = new SolidBrush(Color.FromArgb(140, 154, 176))) {
            // dB gridlines
            foreach (double db in DbGrid) {
                float y = DbToY(db, r);
                g.DrawLine(Math.Abs(db) < 0.01 ? zeroPen : gridPen, r.Left, y, r.Right, y);
                string s = (db > 0 ? "+" : "") + ((int)db).ToString();
                SizeF sz = g.MeasureString(s, labelFont);
                g.DrawString(s, labelFont, labelBrush, r.Left - sz.Width - 5f * dpiScale, y - sz.Height * 0.5f);
            }
            // Frequency gridlines
            for (int i = 0; i < FreqGrid.Length; i++) {
                float x = FreqToX(FreqGrid[i], r);
                g.DrawLine(gridPen, x, r.Top, x, r.Bottom);
                SizeF sz = g.MeasureString(FreqLabels[i], labelFont);
                g.DrawString(FreqLabels[i], labelFont, labelBrush, x - sz.Width * 0.5f, r.Bottom + 4f * dpiScale);
            }
            using (var borderPen = new Pen(Color.FromArgb(52, 63, 82), 1f)) {
                g.DrawRectangle(borderPen, r.Left, r.Top, r.Width, r.Height);
            }
        }

        if (Profile == null) return;

        g.SetClip(r);
        int samples = Math.Max(120, (int)(r.Width / 2));

        // 1. PixelOS Reference dashed curve
        if (ShowReference && ReferenceProfile != null) {
            PointF[] refPts = new PointF[samples + 1];
            for (int i = 0; i <= samples; i++) {
                float x = r.Left + r.Width * i / samples;
                double db = EqEngine.EvalProfileDb(ReferenceProfile, XToFreq(x, r), false);
                refPts[i] = new PointF(x, DbToY(db, r));
            }
            using (var refPen = new Pen(Color.FromArgb(135, 251, 146, 60), 1.4f * dpiScale)) {
                refPen.DashStyle = DashStyle.Dash;
                g.DrawLines(refPen, refPts);
            }
        }

        // 2. Selected band shaded curve
        if (SelectedBand >= 0 && SelectedBand < 10 && Profile.Bands[SelectedBand] != null && Profile.Bands[SelectedBand].Enabled) {
            EqEngine.BiquadD sbq = EqEngine.ComputeBiquad(Profile.Bands[SelectedBand]);
            PointF[] bPts = new PointF[samples + 3];
            float y0 = DbToY(0, r);
            bPts[0] = new PointF(r.Left, y0);
            for (int i = 0; i <= samples; i++) {
                float x = r.Left + r.Width * i / samples;
                double db = EqEngine.EvalBiquadDb(sbq, XToFreq(x, r));
                bPts[i + 1] = new PointF(x, DbToY(db, r));
            }
            bPts[samples + 2] = new PointF(r.Right, y0);
            Color bc = BandColors[SelectedBand % BandColors.Length];
            using (var br = new SolidBrush(Color.FromArgb(42, bc))) g.FillPolygon(br, bPts);
            using (var bp = new Pen(Color.FromArgb(170, bc), 1.3f * dpiScale)) {
                PointF[] linePts = new PointF[samples + 1];
                Array.Copy(bPts, 1, linePts, 0, samples + 1);
                g.DrawLines(bp, linePts);
            }
        }

        // 3. Combined EQ response curve
        PointF[] totPts = new PointF[samples + 1];
        PointF[] fillPts = new PointF[samples + 3];
        float zeroY = DbToY(0, r);
        fillPts[0] = new PointF(r.Left, zeroY);
        for (int i = 0; i <= samples; i++) {
            float x = r.Left + r.Width * i / samples;
            double db = EqEngine.EvalProfileDb(Profile, XToFreq(x, r), false);
            PointF pt = new PointF(x, DbToY(db, r));
            totPts[i] = pt;
            fillPts[i + 1] = pt;
        }
        fillPts[samples + 2] = new PointF(r.Right, zeroY);
        Color mainCol = Profile.Active ? Color.FromArgb(56, 189, 248) : Color.FromArgb(120, 130, 148);
        using (var fb = new SolidBrush(Color.FromArgb(32, mainCol))) g.FillPolygon(fb, fillPts);
        using (var glow = new Pen(Color.FromArgb(75, mainCol), 4.5f * dpiScale)) g.DrawLines(glow, totPts);
        using (var mp = new Pen(mainCol, 2.2f * dpiScale)) g.DrawLines(mp, totPts);

        // 4. Band control nodes
        using (var numFont = new Font("Segoe UI", 8.5f * dpiScale, FontStyle.Bold, GraphicsUnit.Pixel)) {
            for (int i = 0; i < 10; i++) {
                EqBand b = Profile.Bands[i];
                if (b == null) continue;
                if (!b.Enabled && i != SelectedBand) continue;
                PointF pt = BandNodePos(i, r);
                bool sel = (i == SelectedBand);
                bool hov = (i == hoverBand);
                float rad = (sel || hov ? 10.5f : 8.5f) * dpiScale;
                Color c = b.Enabled ? BandColors[i % BandColors.Length] : Color.FromArgb(100, 116, 139);
                if (sel) {
                    using (var ring = new Pen(Color.White, 2.0f * dpiScale)) {
                        g.DrawEllipse(ring, pt.X - rad - 2f, pt.Y - rad - 2f, (rad + 2f) * 2f, (rad + 2f) * 2f);
                    }
                }
                using (var nb = new SolidBrush(c)) {
                    g.FillEllipse(nb, pt.X - rad, pt.Y - rad, rad * 2f, rad * 2f);
                }
                string txt = (i + 1).ToString();
                SizeF sz = g.MeasureString(txt, numFont);
                using (var tb = new SolidBrush(Color.FromArgb(15, 20, 28))) {
                    g.DrawString(txt, numFont, tb, pt.X - sz.Width * 0.5f, pt.Y - sz.Height * 0.5f);
                }
            }
        }
        g.ResetClip();

        // 5. Top-right HUD badge
        double peak = EqEngine.ComputePeakRawDb(Profile);
        double pre = EqEngine.ComputeEffectivePreGainDb(Profile);
        string hud = Profile.Active
            ? string.Format(CultureInfo.InvariantCulture, "峰值 {0:+0.0;-0.0;0.0} dB  |  前级 {1:+0.0;-0.0;0.0} dB  |  高音 -{2} dB  (滚轮调 Q / 双击开关)", peak, pre, Profile.TweeterTrimDb)
            : "当前：原始直出 Bypass（已关闭全部 EQ 与高音衰减）";
        using (var hf = new Font("Segoe UI", 9f * dpiScale, FontStyle.Regular, GraphicsUnit.Pixel))
        using (var hb = new SolidBrush(Color.FromArgb(185, 200, 220))) {
            SizeF sz = g.MeasureString(hud, hf);
            g.DrawString(hud, hf, hb, r.Right - sz.Width - 6f * dpiScale, r.Top + 4f * dpiScale);
        }
    }
}

public class AudioEqForm : Form {
    EqProfile profile;
    readonly EqProfile refPixelOs;
    List<EqProfile> customPresets;
    EqProfile abBackup;
    bool abBypassActive;
    bool suppressEvents;
    int selectedBand;
    int lastPushTick;

    readonly float dpiScale;
    readonly ComboBox cbPreset;
    readonly Button btnSavePreset, btnDelPreset, btnImportApo, btnExportApo, btnReset, btnAb;
    readonly EqGraphControl graph;
    readonly Button[] bandButtons = new Button[10];

    readonly CheckBox chkBandEn;
    readonly ComboBox cbFilterType;
    readonly TrackBar tbFreq, tbGain, tbQ;
    readonly NumericUpDown nudFreq, nudGain, nudQ;

    readonly TrackBar tbTweeter, tbPreGain;
    readonly Label lblTweeterVal, lblPreGainVal, lblStatus;
    readonly CheckBox chkAutoPre, chkSoftClip, chkShowRef;

    public event Action<EqProfile> ProfileApplied;

    static int S(int v, float s) { return (int)Math.Round(v * s); }

    public AudioEqForm(uint liveDpi) {
        dpiScale = Math.Max(1.0f, liveDpi / 96.0f);
        refPixelOs = EqEngine.BuildPreset(0);
        customPresets = EqEngine.LoadCustomPresets();

        string initErr;
        if (!EqEngine.TryGetFromDriver(out profile, out initErr) || profile == null) {
            profile = EqEngine.BuildPreset(0);
        }

        Text = "小米平板 6S Pro · 外放专业参量调音台 (10 段 PEQ + 6 扬声器硬件控制)";
        BackColor = Color.FromArgb(24, 29, 39);
        ForeColor = Color.FromArgb(230, 236, 245);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(S(860, dpiScale), S(620, dpiScale));
        ClientSize = new Size(S(940, dpiScale), S(660, dpiScale));
        Font = new Font("Microsoft YaHei UI", 9.5f * dpiScale, FontStyle.Regular, GraphicsUnit.Pixel);

        // Top toolbar
        var topPanel = new Panel { Dock = DockStyle.Top, Height = S(46, dpiScale), BackColor = Color.FromArgb(30, 36, 48), Padding = new Padding(S(10, dpiScale), S(8, dpiScale), S(10, dpiScale), S(6, dpiScale)) };
        var lblPreset = new Label { Text = "预设:", AutoSize = true, Left = S(10, dpiScale), Top = S(13, dpiScale), ForeColor = Color.FromArgb(180, 194, 214) };
        cbPreset = new ComboBox { Left = S(52, dpiScale), Top = S(9, dpiScale), Width = S(185, dpiScale), DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Color.FromArgb(40, 48, 64), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
        btnSavePreset = MakeBtn("保存预设", S(245, dpiScale), S(8, dpiScale), S(82, dpiScale));
        btnDelPreset = MakeBtn("删除", S(333, dpiScale), S(8, dpiScale), S(56, dpiScale));
        btnImportApo = MakeBtn("导入 APO", S(398, dpiScale), S(8, dpiScale), S(84, dpiScale));
        btnExportApo = MakeBtn("导出 APO", S(488, dpiScale), S(8, dpiScale), S(84, dpiScale));
        btnReset = MakeBtn("恢复原厂", S(580, dpiScale), S(8, dpiScale), S(84, dpiScale));
        btnAb = MakeBtn("A/B 对比: 调音中", S(676, dpiScale), S(8, dpiScale), S(148, dpiScale));
        btnAb.BackColor = Color.FromArgb(14, 116, 144);

        topPanel.Controls.AddRange(new Control[] { lblPreset, cbPreset, btnSavePreset, btnDelPreset, btnImportApo, btnExportApo, btnReset, btnAb });

        // Bottom hardware & status bar
        var statusPanel = new Panel { Dock = DockStyle.Bottom, Height = S(28, dpiScale), BackColor = Color.FromArgb(18, 22, 30) };
        lblStatus = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(S(12, dpiScale), 0, 0, 0), ForeColor = Color.FromArgb(148, 163, 184) };
        statusPanel.Controls.Add(lblStatus);

        var hwPanel = new Panel { Dock = DockStyle.Bottom, Height = S(82, dpiScale), BackColor = Color.FromArgb(28, 34, 46), Padding = new Padding(S(12, dpiScale), S(6, dpiScale), S(12, dpiScale), S(6, dpiScale)) };
        var lblHwTitle = new Label { Text = "6S Pro 硬件高音衰减 (TLH/BLH):", AutoSize = true, Left = S(12, dpiScale), Top = S(12, dpiScale), ForeColor = Color.FromArgb(180, 194, 214) };
        tbTweeter = new TrackBar { Left = S(222, dpiScale), Top = S(6, dpiScale), Width = S(170, dpiScale), Minimum = 0, Maximum = 18, TickFrequency = 3, Height = S(32, dpiScale) };
        lblTweeterVal = new Label { Left = S(396, dpiScale), Top = S(12, dpiScale), Width = S(125, dpiScale), ForeColor = Color.FromArgb(56, 189, 248) };

        chkAutoPre = new CheckBox { Text = "自动防削波前级", Left = S(12, dpiScale), Top = S(46, dpiScale), AutoSize = true, ForeColor = Color.White };
        tbPreGain = new TrackBar { Left = S(150, dpiScale), Top = S(40, dpiScale), Width = S(170, dpiScale), Minimum = -120, Maximum = 60, TickFrequency = 20, Height = S(32, dpiScale) };
        lblPreGainVal = new Label { Left = S(326, dpiScale), Top = S(46, dpiScale), Width = S(90, dpiScale), ForeColor = Color.FromArgb(56, 189, 248) };

        chkSoftClip = new CheckBox { Text = "透明软限幅 (防大动态破音)", Left = S(540, dpiScale), Top = S(12, dpiScale), AutoSize = true, ForeColor = Color.White };
        chkShowRef = new CheckBox { Text = "显示 PixelOS 原厂参考曲线 (橙色虚线)", Left = S(540, dpiScale), Top = S(46, dpiScale), AutoSize = true, Checked = true, ForeColor = Color.FromArgb(251, 146, 60) };
        hwPanel.Controls.AddRange(new Control[] { lblHwTitle, tbTweeter, lblTweeterVal, chkAutoPre, tbPreGain, lblPreGainVal, chkSoftClip, chkShowRef });

        // Band inspector panel
        var inspPanel = new Panel { Dock = DockStyle.Bottom, Height = S(112, dpiScale), BackColor = Color.FromArgb(22, 27, 37) };
        chkBandEn = new CheckBox { Text = "启用本段", Left = S(14, dpiScale), Top = S(14, dpiScale), AutoSize = true, ForeColor = Color.White };
        var lblType = new Label { Text = "类型:", Left = S(110, dpiScale), Top = S(15, dpiScale), AutoSize = true, ForeColor = Color.FromArgb(180, 194, 214) };
        cbFilterType = new ComboBox { Left = S(152, dpiScale), Top = S(11, dpiScale), Width = S(145, dpiScale), DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Color.FromArgb(40, 48, 64), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
        cbFilterType.Items.AddRange(new object[] { "Bypass (直通)", "Peaking (峰值)", "Low-Shelf (低架)", "High-Shelf (高架)", "High-Pass (高通)", "Low-Pass (低通)" });

        int yRow2 = S(52, dpiScale);
        var lblF = new Label { Text = "频率 (Hz)", Left = S(14, dpiScale), Top = yRow2, AutoSize = true, ForeColor = Color.FromArgb(180, 194, 214) };
        tbFreq = new TrackBar { Left = S(82, dpiScale), Top = yRow2 - S(6, dpiScale), Width = S(140, dpiScale), Minimum = 0, Maximum = 1000, TickStyle = TickStyle.None };
        nudFreq = new NumericUpDown { Left = S(226, dpiScale), Top = yRow2 - S(2, dpiScale), Width = S(72, dpiScale), Minimum = 20, Maximum = 20000, Increment = 10, BackColor = Color.FromArgb(40, 48, 64), ForeColor = Color.White };

        var lblG = new Label { Text = "增益 (dB)", Left = S(314, dpiScale), Top = yRow2, AutoSize = true, ForeColor = Color.FromArgb(180, 194, 214) };
        tbGain = new TrackBar { Left = S(382, dpiScale), Top = yRow2 - S(6, dpiScale), Width = S(140, dpiScale), Minimum = -150, Maximum = 150, TickStyle = TickStyle.None };
        nudGain = new NumericUpDown { Left = S(526, dpiScale), Top = yRow2 - S(2, dpiScale), Width = S(68, dpiScale), Minimum = -15, Maximum = 15, DecimalPlaces = 1, Increment = 0.5m, BackColor = Color.FromArgb(40, 48, 64), ForeColor = Color.White };

        var lblQ = new Label { Text = "Q 值", Left = S(612, dpiScale), Top = yRow2, AutoSize = true, ForeColor = Color.FromArgb(180, 194, 214) };
        tbQ = new TrackBar { Left = S(652, dpiScale), Top = yRow2 - S(6, dpiScale), Width = S(130, dpiScale), Minimum = 0, Maximum = 1000, TickStyle = TickStyle.None };
        nudQ = new NumericUpDown { Left = S(788, dpiScale), Top = yRow2 - S(2, dpiScale), Width = S(66, dpiScale), Minimum = 0.25m, Maximum = 8.00m, DecimalPlaces = 2, Increment = 0.05m, BackColor = Color.FromArgb(40, 48, 64), ForeColor = Color.White };

        inspPanel.Controls.AddRange(new Control[] { chkBandEn, lblType, cbFilterType, lblF, tbFreq, nudFreq, lblG, tbGain, nudGain, lblQ, tbQ, nudQ });

        // Band selector strip (10 buttons)
        var bandStrip = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = S(46, dpiScale), ColumnCount = 10, RowCount = 1, BackColor = Color.FromArgb(18, 22, 30), Padding = new Padding(S(6, dpiScale), S(4, dpiScale), S(6, dpiScale), S(4, dpiScale)) };
        for (int i = 0; i < 10; i++) {
            bandStrip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 10f));
            int idx = i;
            var btn = new Button { Dock = DockStyle.Fill, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(34, 41, 56), ForeColor = Color.White, Margin = new Padding(S(3, dpiScale), 0, S(3, dpiScale), 0), Font = new Font("Segoe UI", 8.5f * dpiScale, FontStyle.Regular, GraphicsUnit.Pixel) };
            btn.FlatAppearance.BorderColor = Color.FromArgb(58, 70, 92);
            btn.Click += (s, e) => SelectBand(idx);
            bandButtons[i] = btn;
            bandStrip.Controls.Add(btn, i, 0);
        }

        // Main frequency graph
        graph = new EqGraphControl(dpiScale) { Dock = DockStyle.Fill, Profile = profile, ReferenceProfile = refPixelOs };

        Controls.Add(graph);
        Controls.Add(bandStrip);
        Controls.Add(inspPanel);
        Controls.Add(hwPanel);
        Controls.Add(statusPanel);
        Controls.Add(topPanel);

        // Wire events
        cbPreset.SelectedIndexChanged += OnPresetPicked;
        btnSavePreset.Click += OnSavePreset;
        btnDelPreset.Click += OnDeletePreset;
        btnImportApo.Click += OnImportApo;
        btnExportApo.Click += OnExportApo;
        btnReset.Click += OnReset;
        btnAb.Click += OnToggleAb;

        graph.BandSelected += idx => SelectBand(idx);
        graph.BandChanged += (idx, commit) => {
            selectedBand = idx;
            RefreshBandControls();
            RefreshBandButtons();
            PushToDriver(commit);
        };

        chkBandEn.CheckedChanged += (s, e) => { if (!suppressEvents) { profile.Bands[selectedBand].Enabled = chkBandEn.Checked; MarkCustomAndPush(true); } };
        cbFilterType.SelectedIndexChanged += (s, e) => { if (!suppressEvents && cbFilterType.SelectedIndex >= 0) { profile.Bands[selectedBand].Type = (EqFilterType)cbFilterType.SelectedIndex; MarkCustomAndPush(true); } };
        tbFreq.Scroll += (s, e) => { if (!suppressEvents) { profile.Bands[selectedBand].FreqHz = Math.Round(Math.Pow(10.0, Math.Log10(20.0) + (tbFreq.Value / 1000.0) * (Math.Log10(20000.0) - Math.Log10(20.0)))); MarkCustomAndPush(false); } };
        tbFreq.MouseUp += (s, e) => { if (!suppressEvents) PushToDriver(true); };
        nudFreq.ValueChanged += (s, e) => { if (!suppressEvents) { profile.Bands[selectedBand].FreqHz = (double)nudFreq.Value; MarkCustomAndPush(true); } };

        tbGain.Scroll += (s, e) => { if (!suppressEvents) { profile.Bands[selectedBand].GainDb = tbGain.Value / 10.0; MarkCustomAndPush(false); } };
        tbGain.MouseUp += (s, e) => { if (!suppressEvents) PushToDriver(true); };
        nudGain.ValueChanged += (s, e) => { if (!suppressEvents) { profile.Bands[selectedBand].GainDb = (double)nudGain.Value; MarkCustomAndPush(true); } };

        tbQ.Scroll += (s, e) => { if (!suppressEvents) { profile.Bands[selectedBand].Q = Math.Round(Math.Pow(10.0, Math.Log10(0.25) + (tbQ.Value / 1000.0) * (Math.Log10(8.0) - Math.Log10(0.25))), 2); MarkCustomAndPush(false); } };
        tbQ.MouseUp += (s, e) => { if (!suppressEvents) PushToDriver(true); };
        nudQ.ValueChanged += (s, e) => { if (!suppressEvents) { profile.Bands[selectedBand].Q = (double)nudQ.Value; MarkCustomAndPush(true); } };

        tbTweeter.Scroll += (s, e) => { if (!suppressEvents) { profile.TweeterTrimDb = tbTweeter.Value; MarkCustomAndPush(false); } };
        tbTweeter.MouseUp += (s, e) => { if (!suppressEvents) PushToDriver(true); };
        chkAutoPre.CheckedChanged += (s, e) => { if (!suppressEvents) { profile.AutoPreGain = chkAutoPre.Checked; MarkCustomAndPush(true); } };
        tbPreGain.Scroll += (s, e) => { if (!suppressEvents) { profile.AutoPreGain = false; profile.ManualPreGainDb = tbPreGain.Value / 10.0; MarkCustomAndPush(false); } };
        tbPreGain.MouseUp += (s, e) => { if (!suppressEvents) PushToDriver(true); };
        chkSoftClip.CheckedChanged += (s, e) => { if (!suppressEvents) { profile.SoftLimiter = chkSoftClip.Checked; MarkCustomAndPush(true); } };
        chkShowRef.CheckedChanged += (s, e) => { graph.ShowReference = chkShowRef.Checked; graph.Invalidate(); };

        RebuildPresetCombo();
        SelectBand(0);
        RefreshAllUi();
        lblStatus.Text = string.IsNullOrEmpty(initErr) ? @"已实时连接 QcomAudio 内核调音引擎 (\\.\WinShengAudioEq)" : ("离线预览: " + initErr);
    }

    Button MakeBtn(string text, int x, int y, int w) {
        var b = new Button { Text = text, Left = x, Top = y, Width = w, Height = S(28, dpiScale), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(46, 56, 74), ForeColor = Color.White };
        b.FlatAppearance.BorderColor = Color.FromArgb(72, 86, 112);
        return b;
    }

    public void LoadExternalProfile(EqProfile p) {
        if (p == null) return;
        abBypassActive = false;
        profile = p.Clone();
        graph.Profile = profile;
        RefreshAllUi();
    }

    void RebuildPresetCombo() {
        suppressEvents = true;
        cbPreset.Items.Clear();
        for (uint i = 0; i <= 5; i++) cbPreset.Items.Add(EqEngine.GetPresetNameById(i));
        foreach (EqProfile cp in customPresets) cbPreset.Items.Add("[自定义] " + cp.Name);
        if (profile.PresetId <= 5) cbPreset.SelectedIndex = (int)profile.PresetId;
        else cbPreset.SelectedIndex = -1;
        suppressEvents = false;
    }

    void SelectBand(int idx) {
        selectedBand = Math.Max(0, Math.Min(9, idx));
        graph.SelectedBand = selectedBand;
        RefreshBandControls();
        RefreshBandButtons();
        graph.Invalidate();
    }

    void RefreshAllUi() {
        RefreshBandControls();
        RefreshBandButtons();
        RefreshHwControls();
        graph.Profile = profile;
        graph.Invalidate();
    }

    void RefreshBandButtons() {
        for (int i = 0; i < 10; i++) {
            EqBand b = profile.Bands[i];
            string fStr = b.FreqHz >= 1000 ? string.Format(CultureInfo.InvariantCulture, "{0:0.#}k", b.FreqHz / 1000.0) : ((int)b.FreqHz).ToString();
            string gStr = (b.Type == EqFilterType.HighPass) ? "HP" : (b.Type == EqFilterType.LowPass ? "LP" : string.Format(CultureInfo.InvariantCulture, "{0:+0.#;-0.#;0}", b.GainDb));
            bandButtons[i].Text = string.Format("B{0} {1}\n{2}", i + 1, fStr, b.Enabled ? gStr : "OFF");
            if (i == selectedBand) {
                bandButtons[i].BackColor = Color.FromArgb(14, 116, 144);
                bandButtons[i].FlatAppearance.BorderColor = Color.FromArgb(56, 189, 248);
                bandButtons[i].ForeColor = Color.White;
            } else if (b.Enabled) {
                bandButtons[i].BackColor = Color.FromArgb(36, 45, 62);
                bandButtons[i].FlatAppearance.BorderColor = Color.FromArgb(62, 76, 102);
                bandButtons[i].ForeColor = Color.FromArgb(226, 232, 240);
            } else {
                bandButtons[i].BackColor = Color.FromArgb(24, 29, 39);
                bandButtons[i].FlatAppearance.BorderColor = Color.FromArgb(44, 52, 68);
                bandButtons[i].ForeColor = Color.FromArgb(110, 122, 142);
            }
        }
    }

    void RefreshBandControls() {
        suppressEvents = true;
        EqBand b = profile.Bands[selectedBand];
        chkBandEn.Checked = b.Enabled;
        cbFilterType.SelectedIndex = Math.Max(0, Math.Min(5, (int)b.Type));
        int fPos = (int)Math.Round(1000.0 * (Math.Log10(Math.Max(20.0, b.FreqHz)) - Math.Log10(20.0)) / (Math.Log10(20000.0) - Math.Log10(20.0)));
        tbFreq.Value = Math.Max(0, Math.Min(1000, fPos));
        nudFreq.Value = (decimal)Math.Max(20.0, Math.Min(20000.0, Math.Round(b.FreqHz)));

        bool hasGain = (b.Type != EqFilterType.HighPass && b.Type != EqFilterType.LowPass);
        tbGain.Enabled = hasGain;
        nudGain.Enabled = hasGain;
        tbGain.Value = Math.Max(-150, Math.Min(150, (int)Math.Round(b.GainDb * 10.0)));
        nudGain.Value = (decimal)Math.Max(-15.0, Math.Min(15.0, Math.Round(b.GainDb, 1)));

        int qPos = (int)Math.Round(1000.0 * (Math.Log10(Math.Max(0.25, b.Q)) - Math.Log10(0.25)) / (Math.Log10(8.0) - Math.Log10(0.25)));
        tbQ.Value = Math.Max(0, Math.Min(1000, qPos));
        nudQ.Value = (decimal)Math.Max(0.25, Math.Min(8.0, Math.Round(b.Q, 2)));
        suppressEvents = false;
    }

    void RefreshHwControls() {
        suppressEvents = true;
        tbTweeter.Value = Math.Max(0, Math.Min(18, profile.TweeterTrimDb));
        lblTweeterVal.Text = string.Format("-{0} dB (实得 +{1:0.0} dB)", profile.TweeterTrimDb, 18.5 - profile.TweeterTrimDb);
        chkAutoPre.Checked = profile.AutoPreGain;
        double effPre = EqEngine.ComputeEffectivePreGainDb(profile);
        tbPreGain.Enabled = !profile.AutoPreGain;
        tbPreGain.Value = Math.Max(-120, Math.Min(60, (int)Math.Round(effPre * 10.0)));
        lblPreGainVal.Text = string.Format(CultureInfo.InvariantCulture, "{0:+0.0;-0.0;0.0} dB", effPre);
        chkSoftClip.Checked = profile.SoftLimiter;
        btnAb.Text = profile.Active ? "A/B 对比: 调音生效" : "A/B 对比: 原始直出";
        btnAb.BackColor = profile.Active ? Color.FromArgb(14, 116, 144) : Color.FromArgb(127, 29, 29);
        suppressEvents = false;
    }

    void MarkCustomAndPush(bool persist) {
        abBypassActive = false;
        profile.Active = true;
        profile.PresetId = 255;
        suppressEvents = true;
        cbPreset.SelectedIndex = -1;
        suppressEvents = false;
        RefreshAllUi();
        PushToDriver(persist);
    }

    void PushToDriver(bool persist) {
        int now = Environment.TickCount;
        if (!persist && unchecked(now - lastPushTick) < 25) return;
        lastPushTick = now;
        string err;
        if (EqEngine.TrySetToDriver(profile, persist, out err)) {
            lblStatus.ForeColor = Color.FromArgb(74, 222, 128);
            lblStatus.Text = persist
                ? "已实时应用并保存（重启自动生效） | 高音 -" + profile.TweeterTrimDb + " dB"
                : "实时调节中...";
            if (ProfileApplied != null) ProfileApplied(profile.Clone());
        } else {
            lblStatus.ForeColor = Color.FromArgb(248, 113, 113);
            lblStatus.Text = err;
        }
    }

    void OnPresetPicked(object sender, EventArgs e) {
        if (suppressEvents || cbPreset.SelectedIndex < 0) return;
        abBypassActive = false;
        int idx = cbPreset.SelectedIndex;
        if (idx <= 5) {
            profile = EqEngine.BuildPreset((uint)idx);
        } else {
            int cidx = idx - 6;
            if (cidx >= 0 && cidx < customPresets.Count) profile = customPresets[cidx].Clone();
        }
        RefreshAllUi();
        PushToDriver(true);
    }

    void OnSavePreset(object sender, EventArgs e) {
        string name = PromptName("保存自定义调音预设", "请输入预设名称:", "我的调音 " + (customPresets.Count + 1));
        if (string.IsNullOrEmpty(name)) return;
        EqProfile copy = profile.Clone();
        copy.Name = name;
        copy.PresetId = 255;
        int existing = customPresets.FindIndex(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0) customPresets[existing] = copy;
        else customPresets.Add(copy);
        EqEngine.SaveCustomPresets(customPresets);
        RebuildPresetCombo();
        suppressEvents = true;
        cbPreset.SelectedIndex = 6 + (existing >= 0 ? existing : customPresets.Count - 1);
        suppressEvents = false;
        PushToDriver(true);
    }

    void OnDeletePreset(object sender, EventArgs e) {
        int idx = cbPreset.SelectedIndex;
        if (idx < 6) {
            MessageBox.Show(this, "内置预设不可删除，仅可删除自定义预设。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        int cidx = idx - 6;
        if (cidx >= 0 && cidx < customPresets.Count) {
            customPresets.RemoveAt(cidx);
            EqEngine.SaveCustomPresets(customPresets);
            RebuildPresetCombo();
        }
    }

    void OnImportApo(object sender, EventArgs e) {
        using (var ofd = new OpenFileDialog { Title = "导入 EqualizerAPO / AutoEQ 配置文件", Filter = "Text Files (*.txt)|*.txt|All Files (*.*)|*.*" }) {
            if (ofd.ShowDialog(this) != DialogResult.OK) return;
            try {
                string txt = File.ReadAllText(ofd.FileName, Encoding.UTF8);
                profile = EqEngine.ImportEqualizerApo(txt, Path.GetFileNameWithoutExtension(ofd.FileName));
                abBypassActive = false;
                RefreshAllUi();
                PushToDriver(true);
            } catch (Exception ex) {
                MessageBox.Show(this, "导入失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    void OnExportApo(object sender, EventArgs e) {
        using (var sfd = new SaveFileDialog { Title = "导出 EqualizerAPO / AutoEQ 配置", Filter = "Text Files (*.txt)|*.txt", FileName = "Sheng_Speaker_EQ.txt" }) {
            if (sfd.ShowDialog(this) != DialogResult.OK) return;
            try {
                File.WriteAllText(sfd.FileName, EqEngine.ExportEqualizerApo(profile), Encoding.UTF8);
                lblStatus.ForeColor = Color.FromArgb(74, 222, 128);
                lblStatus.Text = "已导出配置至 " + sfd.FileName;
            } catch (Exception ex) {
                MessageBox.Show(this, "导出失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    void OnReset(object sender, EventArgs e) {
        abBypassActive = false;
        profile = EqEngine.BuildPreset(0);
        RebuildPresetCombo();
        RefreshAllUi();
        PushToDriver(true);
    }

    void OnToggleAb(object sender, EventArgs e) {
        if (!abBypassActive && profile.Active) {
            abBackup = profile.Clone();
            profile.Active = false;
            abBypassActive = true;
        } else {
            if (abBackup != null) profile = abBackup.Clone();
            profile.Active = true;
            abBypassActive = false;
        }
        RefreshAllUi();
        PushToDriver(false);
    }

    string PromptName(string title, string prompt, string defVal) {
        using (var dlg = new Form { Text = title, Width = S(340, dpiScale), Height = S(150, dpiScale), FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MaximizeBox = false, MinimizeBox = false, BackColor = BackColor, ForeColor = ForeColor, Font = Font }) {
            var lbl = new Label { Text = prompt, Left = S(14, dpiScale), Top = S(14, dpiScale), AutoSize = true };
            var tb = new TextBox { Text = defVal, Left = S(14, dpiScale), Top = S(40, dpiScale), Width = S(296, dpiScale), BackColor = Color.FromArgb(40, 48, 64), ForeColor = Color.White };
            var ok = new Button { Text = "确定", DialogResult = DialogResult.OK, Left = S(150, dpiScale), Top = S(76, dpiScale), Width = S(74, dpiScale), Height = S(28, dpiScale), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(14, 116, 144), ForeColor = Color.White };
            var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Left = S(234, dpiScale), Top = S(76, dpiScale), Width = S(74, dpiScale), Height = S(28, dpiScale), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(46, 56, 74), ForeColor = Color.White };
            dlg.Controls.AddRange(new Control[] { lbl, tb, ok, cancel });
            dlg.AcceptButton = ok;
            dlg.CancelButton = cancel;
            return dlg.ShowDialog(this) == DialogResult.OK ? tb.Text.Trim() : null;
        }
    }
}

}
