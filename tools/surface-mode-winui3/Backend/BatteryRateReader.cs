// SPDX-License-Identifier: Apache-2.0
using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ShengFpsHud;

// SystemBatteryState can retain the same rate for tens of seconds. Ask the
// built-in battery for its latest snapshot without waiting for a transition.
internal sealed class BatteryRateReader
{
    const uint QueryTag = 0x294040, QueryStatus = 0x29404c; // batclass.h
    const string BatteryInstance = @"ACPI\SHNG0003\0"; // PWR0 in SSDT_Sheng
    static readonly Guid BatteryInterface = new("72631e54-78a4-11d0-bcf7-00aa00b7b32a");
    string path;
    long retryAfter;

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern uint CM_Get_Device_Interface_ListW(in Guid type, string device,
        [Out] char[] buffer, uint length, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share,
        IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll")]
    static extern bool DeviceIoControl(SafeFileHandle file, uint code, byte[] input, int inputSize,
        [Out] byte[] output, int outputSize, out int returned, IntPtr overlapped);

    static string FindPath()
    {
        var names = new char[1024];
        if (CM_Get_Device_Interface_ListW(BatteryInterface, BatteryInstance, names, (uint)names.Length, 0) != 0)
            return null;
        int end = Array.IndexOf(names, '\0');
        return end > 0 ? new string(names, 0, end) : null;
    }

    internal static bool RequestChargeMode(bool bypass)
    {
        const uint SetChargeMode = 0x0029a400;
        string device = FindPath();
        if (device == null) return false;
        using var file = CreateFileW(device, 0x40000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        byte[] mode = BitConverter.GetBytes(bypass ? 1u : 0u);
        return !file.IsInvalid && DeviceIoControl(file, SetChargeMode, mode, mode.Length,
            Array.Empty<byte>(), 0, out _, IntPtr.Zero);
    }

    internal static (int Rate, bool Charging)? Decode(ReadOnlySpan<byte> status)
    {
        if (status.Length != 16) return null;
        int rate = BitConverter.ToInt32(status[12..]); // signed BATTERY_STATUS.Rate in mW
        if (rate is < -150000 or > 150000) return null; // includes BATTERY_UNKNOWN_RATE
        return (rate, (status[0] & 4) != 0);
    }

    internal (int Rate, bool Charging)? Read()
    {
        long now = Environment.TickCount64;
        if (now < retryAfter) return null;
        path ??= FindPath();
        if (path != null)
        {
            // Close after each sample so a driver update can remove the device.
            using var file = CreateFileW(path, 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            byte[] wait = new byte[20], status = new byte[16];
            // Query a fresh tag, then use it as the first field of BATTERY_WAIT_STATUS.
            // Both timeouts are zero. No custom IOCTL or driver-side poll is needed.
            if (!file.IsInvalid && DeviceIoControl(file, QueryTag, new byte[4], 4, wait, 4, out int size, IntPtr.Zero)
                && size == 4 && BitConverter.ToUInt32(wait, 0) != 0
                && DeviceIoControl(file, QueryStatus, wait, wait.Length, status, status.Length, out size, IntPtr.Zero)
                && size == status.Length)
                return Decode(status);
        }
        path = null;
        retryAfter = now + 10000;
        return null;
    }
}
