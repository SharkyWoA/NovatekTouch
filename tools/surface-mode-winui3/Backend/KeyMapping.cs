using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;

namespace ShengControlCenter;

internal sealed class KeyMappingConfig
{
    internal bool Enabled = true;
    internal int VolumeDownKey = 0x2c;
    internal int VolumeDownModifiers = 0;
    internal int VolumeUpKey = 0x73;
    internal int VolumeUpModifiers = KeyRemapService.ModAlt;

    internal byte Mask => !Enabled ? (byte)0 :
        (byte)((VolumeUpKey == 0 ? 0 : 1) | (VolumeDownKey == 0 ? 0 : 2));

    internal (int Key, int Modifiers) Resolve(byte report, byte chord) =>
        report != 3 || (Mask & chord) == 0 ? default : chord switch
        {
            1 => (VolumeUpKey, VolumeUpModifiers),
            2 => (VolumeDownKey, VolumeDownModifiers),
            _ => default
        };
}

internal sealed class KeyRemapService : IDisposable
{
    internal const int ModAlt = 1, ModControl = 2, ModShift = 4, ModWindows = 8;
    readonly KeyMappingConfig config;
    FileStream input;
    CancellationTokenSource cancellation;
    long retryAt;

    internal bool Connected => input != null;
    internal KeyRemapService(KeyMappingConfig config) => this.config = config;

    // Called on the UI thread by the existing 3-second device refresh.
    // ShengKeys automatically restores native behavior after 12 seconds without a listener.
    internal void Apply(bool retry = false)
    {
        if (config.Mask == 0) { Dispose(); return; }
        if (input == null)
        {
            if (!retry && Environment.TickCount64 < retryAt) return;
            retryAt = Environment.TickCount64 + 30000;
            var handle = HardwareBackend.OpenChordDevice();
            if (handle == null) return;
            try { input = new FileStream(handle, FileAccess.Read, 1, true); }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                handle.Dispose();
                return;
            }
            cancellation = new CancellationTokenSource();
            _ = Listen(input, cancellation.Token);
        }
        if (input != null && !HardwareBackend.SetChordMask(input.SafeFileHandle, config.Mask)) Dispose();
    }

    async Task Listen(FileStream stream, CancellationToken token)
    {
        byte[] report = new byte[2];
        try
        {
            while (await stream.ReadAsync(report.AsMemory(), token) == report.Length)
            {
                if (token.IsCancellationRequested) return;
                var (key, modifiers) = config.Resolve(report[0], report[1]);
                if (key != 0) SendOutput(key, modifiers);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
        finally
        {
            if (input == stream) Dispose();
        }
    }

    public void Dispose()
    {
        var stream = input;
        if (stream == null) return;
        input = null;
        HardwareBackend.SetChordMask(stream.SafeFileHandle, 0);
        cancellation.Cancel();
        stream.Dispose();
        cancellation.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct KeyboardInputData
    {
        public ushort Vk, Scan;
        public uint Flags, Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Input
    {
        public uint Type;
        public InputUnion Data;
    }

    [StructLayout(LayoutKind.Explicit, Size = 32)]
    struct InputUnion
    {
        [FieldOffset(0)] public KeyboardInputData Keyboard;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint count, Input[] inputs, int size);

    static void SendOutput(int key, int modifiers)
    {
        // Submit both edges and all modifiers in a single ordered batch.
        var events = new Input[10];
        int count = 0;
        void Add(int vk, bool release = false)
        {
            uint extended = vk is 0x2c or 0x5b or 0x2d or 0x2e or (>= 0x21 and <= 0x28) ? 1U : 0U;
            events[count].Type = 1;
            events[count].Data.Keyboard = new KeyboardInputData
            {
                Vk = (ushort)vk, Flags = extended | (release ? 2U : 0U)
            };
            count++;
        }
        if ((modifiers & ModControl) != 0) Add(0x11);
        if ((modifiers & ModAlt) != 0) Add(0x12);
        if ((modifiers & ModShift) != 0) Add(0x10);
        if ((modifiers & ModWindows) != 0) Add(0x5b);
        Add(key);
        for (int i = count - 1; i >= 0; i--) Add(events[i].Data.Keyboard.Vk, true);
        SendInput((uint)count, events, Marshal.SizeOf<Input>());
    }
}
