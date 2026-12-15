using System;
using System.Runtime.InteropServices;

namespace ShengControlCenter;

internal sealed class KeyMappingConfig
{
    internal bool Enabled = true;
    internal int VolumeDownKey = 0x2c;
    internal int VolumeDownModifiers = 0;
    internal int VolumeUpKey = 0x73;
    internal int VolumeUpModifiers = KeyRemapService.ModAlt;
}

internal sealed class KeyRemapService : IDisposable
{
    internal const int ModAlt = 1, ModControl = 2, ModShift = 4, ModWindows = 8;
    const int WhKeyboardLl = 13;
    const int WmKeyDown = 0x100, WmKeyUp = 0x101, WmSysKeyDown = 0x104, WmSysKeyUp = 0x105;
    const int VkPower = 0x5e, VkVolumeDown = 0xae, VkVolumeUp = 0xaf;
    const uint LlkhfInjected = 0x10, KeyeventfKeyup = 0x2;
    readonly KeyMappingConfig config;
    readonly HookProc callback;
    nint hook;
    int down, consumed, replayed;

    [StructLayout(LayoutKind.Sequential)]
    struct LowLevelKeyboardData
    {
        public uint Vk, Scan, Flags, Time;
        public nint ExtraInfo;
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

    delegate nint HookProc(int code, nint message, nint data);

    [DllImport("user32.dll", SetLastError = true)]
    static extern nint SetWindowsHookEx(int id, HookProc callback, nint module, uint threadId);
    [DllImport("user32.dll", SetLastError = true)] static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint GetModuleHandle(string name);
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint count, Input[] inputs, int size);

    internal KeyRemapService(KeyMappingConfig config)
    {
        this.config = config;
        callback = KeyboardHook;
        if (config.Enabled)
        {
            hook = SetWindowsHookEx(WhKeyboardLl, callback, GetModuleHandle(null), 0);
            if (hook == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    internal void Apply()
    {
        if (config.Enabled && hook == 0)
        {
            hook = SetWindowsHookEx(WhKeyboardLl, callback, GetModuleHandle(null), 0);
            if (hook == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
        else if (!config.Enabled && hook != 0)
        {
            ReplayPendingKeys();
            UnhookWindowsHookEx(hook);
            hook = 0;
            down = consumed = replayed = 0;
        }
    }

    nint KeyboardHook(int code, nint message, nint data)
    {
        if (code < 0 || hook == 0) return CallNextHookEx(hook, code, message, data);
        var key = Marshal.PtrToStructure<LowLevelKeyboardData>(data);
        if ((key.Flags & LlkhfInjected) != 0) return CallNextHookEx(hook, code, message, data);
        int vk = (int)key.Vk;
        int bit = Bit(vk);
        if (bit == 0) return CallNextHookEx(hook, code, message, data);
        int msg = unchecked((int)message);
        bool isDown = msg == WmKeyDown || msg == WmSysKeyDown;
        bool isUp = msg == WmKeyUp || msg == WmSysKeyUp;
        if (!isDown && !isUp) return CallNextHookEx(hook, code, message, data);

        if (isDown)
        {
            if ((down & bit) != 0) return 1;
            if (replayed != 0) return CallNextHookEx(hook, code, message, data);
            int partner = Partner(bit);
            if ((down & partner) != 0)
            {
                int volumeBit = bit == 1 ? partner : bit;
                int target = volumeBit == 2 ? config.VolumeDownKey : config.VolumeUpKey;
                int modifiers = volumeBit == 2 ? config.VolumeDownModifiers : config.VolumeUpModifiers;
                if (target != 0)
                {
                    down |= bit;
                    consumed = down;
                    SendOutput(target, modifiers);
                    return 1;
                }

                int held = (down & partner) != 0 ? partner : bit;
                int heldVk = VirtualKey(held);
                SendKey(heldVk, true);
                replayed |= held;
                down = 0;
                return CallNextHookEx(hook, code, message, data);
            }
            down |= bit;
            return 1;
        }

        if ((replayed & bit) != 0)
        {
            SendKey(vk, false);
            replayed &= ~bit;
            return 1;
        }
        if ((down & bit) == 0) return CallNextHookEx(hook, code, message, data);
        if (consumed != 0)
        {
            down &= ~bit;
            if (down == 0) consumed = 0;
            return 1;
        }

        down &= ~bit;
        SendKey(vk, true);
        SendKey(vk, false);
        return 1;
    }

    static int Bit(int vk) => vk switch { VkPower => 1, VkVolumeDown => 2, VkVolumeUp => 4, _ => 0 };
    static int Partner(int bit) => bit == 1 ? 6 : 1;
    static int VirtualKey(int bit) => bit switch { 1 => VkPower, 2 => VkVolumeDown, _ => VkVolumeUp };

    static void SendOutput(int key, int modifiers)
    {
        int[] keys = new int[4];
        int count = 0;
        if ((modifiers & ModControl) != 0) keys[count++] = 0x11;
        if ((modifiers & ModAlt) != 0) keys[count++] = 0x12;
        if ((modifiers & ModShift) != 0) keys[count++] = 0x10;
        if ((modifiers & ModWindows) != 0) keys[count++] = 0x5b;
        for (int i = 0; i < count; i++) SendKey(keys[i], true);
        SendKey(key, true);
        SendKey(key, false);
        for (int i = count - 1; i >= 0; i--) SendKey(keys[i], false);
    }

    static void SendKey(int vk, bool down)
    {
        var input = new Input
        {
            Type = 1,
            Data = new InputUnion
            {
                Keyboard = new KeyboardInputData { Vk = (ushort)vk, Flags = down ? 0 : KeyeventfKeyup }
            }
        };
        SendInput(1, new[] { input }, Marshal.SizeOf<Input>());
    }

    void ReplayPendingKeys()
    {
        if (consumed != 0) return;
        foreach (int bit in new[] { 1, 2, 4 })
        {
            if ((down & bit) != 0) SendKey(VirtualKey(bit), true);
        }
    }

    public void Dispose()
    {
        if (hook == 0) return;
        ReplayPendingKeys();
        UnhookWindowsHookEx(hook);
        hook = 0;
        GC.KeepAlive(callback);
    }
}
