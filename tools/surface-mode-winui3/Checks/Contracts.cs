using System;
using System.IO;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using ShengAudioEq;
using ShengFpsHud;
using ShengGraphicsCompat;

[assembly: SupportedOSPlatform("windows10.0.19041")]

static void Check(bool value, string message)
{
    if (!value) throw new InvalidDataException(message);
}

static void Size(Type owner, string name, int bytes)
{
    var type = owner.GetNestedType(name, BindingFlags.NonPublic);
    Check(type != null && Marshal.SizeOf(type) == bytes, name);
}

Size(typeof(HardwareBackend), "SP_DEVICE_INTERFACE_DATA", 32);
Size(typeof(HardwareBackend), "HIDD_ATTRIBUTES", 12);
Size(typeof(HardwareBackend), "HIDP_CAPS", 64);
Size(typeof(HardwareBackend), "LOGFONTW", 92);
Size(typeof(HardwareBackend), "ICONMETRICSW", 108);
Size(typeof(HardwareBackend), "DEVMODE", 220);
Size(typeof(HardwareBackend), "D3DKMT_OPENADAPTERFROMHDC", 24);
Size(typeof(HardwareBackend), "D3DKMT_ESCAPE", 32);
Size(typeof(TelemetryBackend), "FILETIME", 8);
Size(typeof(TelemetryBackend), "MEMORYSTATUSEX", 64);
Size(typeof(TelemetryBackend), "SYSTEM_BATTERY_STATE", 32);
Size(typeof(TelemetryBackend), "MODULEENTRY32W", 1080);
Size(typeof(ShengControlCenter.Win32GameDisplayController), "DEVMODEW", 220);
Size(typeof(ShengControlCenter.Win32GameDisplayController), "SYSTEM_POWER_STATUS", 12);
Size(typeof(ShengControlCenter.Win32GameProcessProvider), "PROCESSENTRY32W", 568);
Size(typeof(ShengControlCenter.EdgeHardwareController), "NativeVariant", 24);

// BATTERY_STATUS has a signed milliwatt rate even on AC. Reject truncated
// and unavailable samples so callers can use the system battery state.
{
    byte[] status = new byte[16];
    status[0] = 3; // online and discharging
    BitConverter.GetBytes(-2012).CopyTo(status, 12);
    Check(BatteryRateReader.Decode(status) == (-2012, false), "battery drain on AC");
    status[0] = 5; // online and charging
    BitConverter.GetBytes(1050).CopyTo(status, 12);
    Check(BatteryRateReader.Decode(status) == (1050, true), "battery charge");
    Check(BatteryRateReader.Decode(new byte[16]) == (0, false), "zero battery current");
    Check(BatteryRateReader.Decode(status.AsSpan(0, 15)) == null, "short battery status");
    foreach (int invalid in new[] { int.MinValue, 150001, -150001 }) {
        BitConverter.GetBytes(invalid).CopyTo(status, 12);
        Check(BatteryRateReader.Decode(status) == null, "invalid battery rate");
    }
}

// Verify official default EQ preset (QcomAudio v2.4.3+ dax-default.xml 7-stage, 0 dB tweeter trim, DSP effects OFF)
// and custom readback round-trip across the 312-byte kernel ABI in both ZH and EN modes.
{
    Lang.SetZh(true);
    var def = EqEngine.BuildPreset(0);
    Check(def.PresetId == 0 && def.Name == "默认" && def.Active, "default preset identity (zh)");
    Check(def.TweeterTrimDb == 0 && def.SoftLimiter, "default hardware trim & soft limiter");
    Check(!def.LoudnessEnabled && !def.VbassEnabled && !def.WideEnabled, "default fabricated DSP effects OFF");
    byte[] blob = EqEngine.SerializeBlob(def, true);
    Check(blob.Length == 312, "blob size 312");
    var decoded = EqEngine.DeserializeBlob(blob);
    Check(decoded != null && decoded.PresetId == 0 && decoded.Active && decoded.Bands.Length == 10, "default EQ readback");
    Check(decoded.TweeterTrimDb == 0 && !decoded.LoudnessEnabled && !decoded.VbassEnabled && !decoded.WideEnabled, "default flags readback");
    blob[8] &= 0xfe;
    Check(blob.AsSpan().SequenceEqual(EqEngine.SerializeBlob(def, false)), "non-persistent preview");

    var custom = EqEngine.BuildPreset(255);
    Check(custom.PresetId == 255 && custom.Name == "自定义", "custom preset identity (zh)");
    byte[] cblob = EqEngine.SerializeBlob(custom, true);
    var cdec = EqEngine.DeserializeBlob(cblob);
    Check(cdec != null && cdec.PresetId == 255 && cdec.Name == "自定义", "custom EQ readback (zh)");

    Lang.SetZh(false);
    var defEn = EqEngine.BuildPreset(0);
    var customEn = EqEngine.BuildPreset(255);
    Check(defEn.Name == "Default" && customEn.Name == "Custom", "bilingual preset names (en)");
    Lang.SetZh(true);
}
Check(EqEngine.DeserializeBlob(new byte[312]) == null, "bad magic");
Check(EqEngine.DeserializeBlob(new byte[311]) == null, "short payload");
Check((int)CompatMode.DxvkDx9 == 0 && (int)CompatMode.DxvkDx8 == 1 &&
    (int)CompatMode.CncDdraw == 2 && (int)CompatMode.Auto == 3, "game TSV values");

// Feed a deterministic one-second frame window without launching an ETW session.
// Seed the PID cache so the test does not need to open any real process.
var metrics = new TelemetryBackend();
const BindingFlags instance = BindingFlags.NonPublic | BindingFlags.Instance;
FieldInfo Field(string name) => typeof(TelemetryBackend).GetField(name, instance);
var ring = (Array)Field("sampleRing").GetValue(metrics);
var sampleType = ring.GetType().GetElementType();
long now = Environment.TickCount64;
Field("cachedApiPid").SetValue(metrics, 12345);
Field("cachedApiTick").SetValue(metrics, now);
Field("cachedApiName").SetValue(metrics, "DX12");
for (int i = 0; i < 100; i++)
{
    object sample = Activator.CreateInstance(sampleType);
    sampleType.GetField("Pid").SetValue(sample, 12345);
    sampleType.GetField("App").SetValue(sample, "fixture.exe");
    sampleType.GetField("TickMs").SetValue(sample, now - (99 - i) * 10);
    sampleType.GetField("MsBetween").SetValue(sample, i == 99 ? 40d : 10d);
    sampleType.GetField("MsGpu").SetValue(sample, 5d);
    sampleType.GetField("MsCpu").SetValue(sample, 2d);
    ring.SetValue(sample, i);
}
Field("ringHead").SetValue(metrics, 0);
Field("ringCount").SetValue(metrics, 100);
typeof(TelemetryBackend).GetMethod("ComputeMetrics", instance).Invoke(metrics, null);
double Metric(string name) => (double)Field(name).GetValue(metrics);
Check(Math.Abs(Metric("snapFps") - 1000 / 10.3) < 1e-6 && Metric("snapLow1") == 25, "frame percentiles");
Check(Metric("snapGpuMs") == 5 && Metric("snapCpuMs") == 2, "frame processing times");
Check(((Queue<double>)Field("graphHistory").GetValue(metrics)).Count == 48, "frame history size");

// Verify KeySender INPUT layout (40 bytes on 64-bit Windows) and shortcut config defaults/parsing.
Size(typeof(ShengControlCenter.KeySender), "INPUT", 40);
var km = new ShengControlCenter.KeyMappingConfig();
Check(km.EnabledMask == 3 && km.VolumeDown.Vk == 0x2C && km.VolumeUp.Vk == 0x73, "default chord bindings");
Check(ShengControlCenter.KeyCatalog.TryParseCode("0xB3", out int parsedHex) && parsedHex == 0xB3, "hex VK parse");
Check(ShengControlCenter.KeyCatalog.TryParseCode("179", out int parsedDec) && parsedDec == 179, "dec VK parse");
km.VolumeDown.Vk = 0xB3;
km.VolumeDown.Modifiers = (uint)(ShengControlCenter.ChordMods.RCtrl | ShengControlCenter.ChordMods.RShift);
Check(km.VolumeDown.FormatLabel() == "RCtrl + RShift + Media Play/Pause", "custom chord label");
km.VolumeUp.UseScanCode = true;
km.VolumeUp.ScanCode = 0x1F;
km.VolumeUp.Extended = false;
Check(km.VolumeUp.IsActive && km.VolumeUp.FormatLabel().Contains("SC 0x1F"), "scancode binding");
km.VolumeUp.ScanCode = 0;
Check(km.EnabledMask == 2, "disabled scancode mask");
await TorchChecks.Run(Check);
GameDisplayChecks.Run(Check);
EdgeGestureChecks.Run(Check);

string dir = Directory.CreateTempSubdirectory("sheng-check").FullName;
try
{
    string file = Path.Combine(dir, "sample.exe");
    File.Copy(Assembly.GetExecutingAssembly().Location, file);
    Directory.CreateDirectory(Path.Combine(dir, "EasyAntiCheat"));
    var result = PeAnalyzer.Analyze(file);
    Check(result.Arch != PeArch.Unknown && result.HasAntiCheat && result.RecommendedMode() == CompatMode.Auto, "PE inspection");
    string target = Path.Combine(dir, "d3d9.dll");
    File.WriteAllText(target, "replacement");
    File.WriteAllText(target + CompatManager.OrigSuffix, "original");
    File.WriteAllText(Path.Combine(dir, CompatManager.TagFileName), "file=d3d9.dll\n");
    var entry = new GameCompatEntry { ExePath = file };
    CompatManager.SyncEntryDeployState(entry);
    Check(entry.Enabled && CompatManager.Restore(entry, out _) && !entry.Enabled &&
        File.ReadAllText(target) == "original", "game file restoration");
    File.WriteAllText(Path.Combine(dir, CompatManager.TagFileName), "file=sample.exe\n");
    Check(!CompatManager.Restore(entry, out _) && File.Exists(file), "reject unrelated files in deployment tags");
}
finally { Directory.Delete(dir, true); }

Console.WriteLine("Interop layouts, simulated torch reports, game display presets, seven QcomAudio payloads, frame metrics, PE guard and restore checks passed.");
