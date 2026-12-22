using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace ShengControlCenter;

internal static class Program
{
    [DllImport("kernel32.dll")]
    static extern bool AttachConsole(uint processId);

    internal static readonly string[] Pages = { "home", "audio", "graphics", "fps" };
    // A bounded message payload, never a command line from another process.
    internal const int Flyout = 8, Hud = 16, Light = 32, Dark = 64, LangZh = 128, LangEn = 256;

    static int ParseLaunch(string[] args, out string launchPresetId)
    {
        launchPresetId = null;
        int flags = 0;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--eq": flags = (flags & ~7) | 2; break;
                case "--gfx": flags = (flags & ~7) | 3; break;
                case "--show-page" when ++i < args.Length:
                    int index = Array.IndexOf(Pages, args[i].ToLowerInvariant());
                    if (index < 0) return -1;
                    flags = (flags & ~7) | (index + 1);
                    break;
                case "--show-flyout": flags |= Flyout; break;
                case "--show-hud": flags |= Hud; break;
                case "--theme" when ++i < args.Length:
                    int theme = args[i].ToLowerInvariant() switch { "light" => Light, "dark" => Dark, _ => 0 };
                    if (theme == 0) return -1;
                    flags = (flags & ~(Dark | Light)) | theme;
                    break;
                case "--lang" when ++i < args.Length:
                    int lang = args[i].ToLowerInvariant() switch { "zh" => LangZh, "en" => LangEn, _ => 0 };
                    if (lang == 0) return -1;
                    flags = (flags & ~(LangZh | LangEn)) | lang;
                    break;
                case "--launch-preset" when ++i < args.Length:
                    if (!GameDisplayConfig.IsValidRuleId(args[i])) return -1;
                    launchPresetId = args[i];
                    break;
                default: return -1;
            }
        }
        return flags;
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length > 0) AttachConsole(uint.MaxValue);
        if (HardwareBackend.RunCli(args) is int result) return result;
        if (args.Length == 1 && args[0] == "--scroll-bench")
        {
            System.IO.File.WriteAllText(@"C:\Users\Public\scroll_bench.txt", "START\r\n");
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start(param =>
            {
                _ = param;
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                var app = new App(0);
                (string name, int w, int h)[] modes =
                {
                    ("real-sv-1100", 1100, 820),
                    ("real-sv-2200", 2200, 1640),
                    ("real-sv-full", 3048, 2032),
                    ("real-sview-2200", 2200, 1640),
                    ("main-nonav-2200", 2200, 1640),
                    ("main-sv-2200", 2200, 1640),
                    ("main-sview-2200", 2200, 1640),
                    ("main-sv-full", 3048, 2032),
                };
                int idx = 0;
                void Next()
                {
                    if (idx >= modes.Length)
                    {
                        System.IO.File.AppendAllText(@"C:\Users\Public\scroll_bench.txt", "DONE\r\n");
                        Environment.Exit(0);
                        return;
                    }
                    var m = modes[idx++];
                    ScrollBenchRunner w = new(m.name, m.w, m.h, Next);
                    GC.KeepAlive(w);
                }
                DispatcherQueue.GetForCurrentThread().TryEnqueue(Next);
                GC.KeepAlive(app);
            });
            return 0;
        }
        int request = ParseLaunch(args, out string presetId);
        if (request < 0)
        {
            Console.Error.WriteLine("Invalid arguments. Use --show-page home|audio|graphics|fps, --show-flyout, --show-hud, --theme light|dark, --lang zh|en or --launch-preset <id>.");
            return 2;
        }

        using var mutex = new Mutex(true, HardwareBackend.MutexName, out bool created);
        if (!created)
        {
            HardwareBackend.NotifyLegacy();
            bool ok = true;
            if (request != 0) ok &= TrayIconService.Forward(request);
            if (!string.IsNullOrEmpty(presetId)) ok &= TrayIconService.ForwardLaunchPreset(presetId);
            return ok ? 0 : 1;
        }
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            new App(request, presetId);
        });
        return 0;
    }
}
