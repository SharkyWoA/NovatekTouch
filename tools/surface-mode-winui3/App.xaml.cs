using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using ShengFpsHud;
using ShengGraphicsCompat;

namespace ShengControlCenter;

public partial class App : Application
{
    internal static App Instance => (App)Current;
    internal readonly FpsHudConfig Config = FpsHudConfig.Load();
    internal readonly KeyMappingConfig KeyMapping = new();
    internal readonly TorchService Torch = new(HardwareBackend.OpenTorchDevice);
    KeyChordListener keyRemap;
    readonly HardwareBackend hardware = new();
    readonly SemaphoreSlim queue = new(1);
    readonly TelemetryBackend telemetry = new();
    readonly string settings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "WinSheng", "ui_settings.ini");
    readonly int initialRequest;
    readonly string initialPresetId;
    internal GameDisplayService GameDisplay { get; private set; }
    internal EdgeGestureService EdgeGestures { get; private set; }
    TrayIconService tray;
    TrayFlyoutWindow flyout;
    FpsHudWindow overlay;
    MainWindow main;
    DispatcherTimer sampling, syncing, reopenFlyout, torchTimer;
    bool samplingNow, reopenFlyoutPending;
    int bypassThreshold = 80;
    bool bypassAutoState;
    long retryBypass;
    internal bool BypassEnabled { get; private set; }
    internal event Action BypassChanged;
    internal bool BypassFailed => retryBypass != 0;
    internal bool BypassRequested => bypassAutoState;
    internal bool Exiting { get; private set; }
    internal HardwareBackend.State Device { get; private set; }
    internal TelemetryBackend.Reading Stats { get; private set; }
    internal event Action DeviceChanged, StatsChanged, SettingsChanged;
    internal string HardwareError { get; private set; }
    internal bool OglBusy { get; private set; }
    internal bool MainVisible => main.AppWindow.IsVisible;
    internal nint MainHandle => Native.Handle(main);
    internal ElementTheme Theme => Config.IsDark ? ElementTheme.Dark : ElementTheme.Light;
    internal int BypassThreshold => bypassThreshold;

    internal App(int request, string presetId = null)
    {
        initialRequest = request;
        initialPresetId = presetId;
        InitializeComponent();
        UnhandledException += (_, e) => LogCrash("WinUI", e.Exception, e.Message);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogCrash("AppDomain", e.ExceptionObject as Exception, e.ExceptionObject?.ToString());
        TaskScheduler.UnobservedTaskException += (_, e) => LogCrash("TaskScheduler", e.Exception, e.Exception?.Message);
        Config.IsDark = false;
        Lang.SetZh(Lang.DetectSystemZh());
        try
        {
            foreach (string raw in File.ReadAllLines(settings))
            {
                string line = raw.Trim();
                if (line.Equals("Theme=Dark", StringComparison.OrdinalIgnoreCase)) Config.IsDark = true;
                else if (line.Equals("Theme=Light", StringComparison.OrdinalIgnoreCase)) Config.IsDark = false;
                else if (line.Equals("Lang=zh", StringComparison.OrdinalIgnoreCase)) Lang.SetZh(true);
                else if (line.Equals("Lang=en", StringComparison.OrdinalIgnoreCase)) Lang.SetZh(false);
                else if (line.StartsWith("BypassEnabled=") && bool.TryParse(line.AsSpan(14), out bool enabled))
                    BypassEnabled = enabled;
                else if (line.StartsWith("BypassThreshold=", StringComparison.OrdinalIgnoreCase) &&
                         int.TryParse(line.AsSpan(16), out int bt)) bypassThreshold = Math.Clamp(bt, 50, 100);
                else if (line.StartsWith("KeyMapEnabled=", StringComparison.OrdinalIgnoreCase) &&
                         bool.TryParse(line.AsSpan(14), out bool km)) KeyMapping.Enabled = km;
                else if (line.StartsWith("VolumeDownKey=", StringComparison.OrdinalIgnoreCase) &&
                         int.TryParse(line.AsSpan(14), out int vdKey)) KeyMapping.VolumeDown.Vk = Math.Clamp(vdKey, 0, 254);
                else if (line.StartsWith("VolumeDownScan=", StringComparison.OrdinalIgnoreCase) &&
                         int.TryParse(line.AsSpan(15), out int vdSc)) KeyMapping.VolumeDown.ScanCode = Math.Clamp(vdSc, 0, 255);
                else if (line.StartsWith("VolumeDownUseScan=", StringComparison.OrdinalIgnoreCase) &&
                         bool.TryParse(line.AsSpan(18), out bool vdUs)) KeyMapping.VolumeDown.UseScanCode = vdUs;
                else if (line.StartsWith("VolumeDownExtended=", StringComparison.OrdinalIgnoreCase) &&
                         bool.TryParse(line.AsSpan(19), out bool vdEx)) KeyMapping.VolumeDown.Extended = vdEx;
                else if (line.StartsWith("VolumeDownModifiers=", StringComparison.OrdinalIgnoreCase) &&
                         uint.TryParse(line.AsSpan(20), out uint vdMod)) KeyMapping.VolumeDown.Modifiers = KeyMappingConfig.ClampModifiers(vdMod);
                else if (line.StartsWith("VolumeUpKey=", StringComparison.OrdinalIgnoreCase) &&
                         int.TryParse(line.AsSpan(12), out int vuKey)) KeyMapping.VolumeUp.Vk = Math.Clamp(vuKey, 0, 254);
                else if (line.StartsWith("VolumeUpScan=", StringComparison.OrdinalIgnoreCase) &&
                         int.TryParse(line.AsSpan(13), out int vuSc)) KeyMapping.VolumeUp.ScanCode = Math.Clamp(vuSc, 0, 255);
                else if (line.StartsWith("VolumeUpUseScan=", StringComparison.OrdinalIgnoreCase) &&
                         bool.TryParse(line.AsSpan(16), out bool vuUs)) KeyMapping.VolumeUp.UseScanCode = vuUs;
                else if (line.StartsWith("VolumeUpExtended=", StringComparison.OrdinalIgnoreCase) &&
                         bool.TryParse(line.AsSpan(17), out bool vuEx)) KeyMapping.VolumeUp.Extended = vuEx;
                else if (line.StartsWith("VolumeUpModifiers=", StringComparison.OrdinalIgnoreCase) &&
                         uint.TryParse(line.AsSpan(18), out uint vuMod)) KeyMapping.VolumeUp.Modifiers = KeyMappingConfig.ClampModifiers(vuMod);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        main = new MainWindow();
        GameDisplay = new GameDisplayService(Refresh);
        EdgeGestures = new EdgeGestureService(
            onOpenFlyout: () => ShowFlyout(anchorTopCenter: true),
            onDismissFlyout: () => flyout?.AppWindow.Hide(),
            isFlyoutVisible: () => flyout?.AppWindow.IsVisible == true,
            isDarkTheme: () => Config.IsDark,
            isGamePresetActive: () => GameDisplay?.IsPresetActive == true);
        GameDisplay.StateChanged += () => EdgeGestures?.NotifyGamePresetStateChanged();
        tray = new TrayIconService(Launch, ToggleFlyout, Refresh, OnDisplayChanged, ExitApp,
            powerChanged: () => GameDisplay?.OnPowerBroadcast(),
            launchPreset: id => _ = HandleLaunchPresetAsync(id));
        keyRemap = new KeyChordListener(() => KeyMapping, msg =>
        {
            main?.DispatcherQueue.TryEnqueue(() =>
            {
                if (Exiting) return;
                HardwareError = msg;
                DeviceChanged?.Invoke();
            });
        });
        sampling = Timer(500, Sample);
        syncing = Timer(3000, Refresh);
        torchTimer = Timer(2000, () =>
        {
            if (Exiting) return;
            if (Torch.Leased) _ = Torch.RefreshAsync(renew: true);
            else if (flyout?.AppWindow.IsVisible == true && Torch.Status is TorchStatus.On
                or TorchStatus.Starting or TorchStatus.Stopping or TorchStatus.Suspended or TorchStatus.IoError)
                _ = Torch.RefreshAsync();
        });
        reopenFlyout = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
        reopenFlyout.Tick += (_, _) =>
        {
            reopenFlyout.Stop();
            if (!reopenFlyoutPending || Exiting) return;
            reopenFlyoutPending = false;
            ShowFlyout();
        };
        Launch(initialRequest);
        Refresh();
        Sample();
        _ = InitGameDisplayAsync();
    }

    async Task InitGameDisplayAsync()
    {
        if (GameDisplay == null || Exiting) return;
        await GameDisplay.InitializeAsync();
        if (!Exiting && !string.IsNullOrEmpty(initialPresetId))
            await HandleLaunchPresetAsync(initialPresetId);
    }

    async Task HandleLaunchPresetAsync(string ruleId)
    {
        if (GameDisplay == null || Exiting) return;
        var res = await GameDisplay.LaunchPresetAsync(ruleId);
        if (!res.Success && !string.IsNullOrEmpty(res.Message) && !Exiting)
        {
            HardwareError = res.Message;
            DeviceChanged?.Invoke();
        }
    }

    internal static DispatcherTimer Timer(int ms, Action action)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => action();
        timer.Start();
        return timer;
    }

    void ToggleFlyout()
    {
        if (Exiting) return;
        reopenFlyoutPending = false;
        reopenFlyout?.Stop();
        if (flyout != null)
        {
            if (flyout.AppWindow.IsVisible)
            {
                flyout.AppWindow.Hide();
                return;
            }
            if (Environment.TickCount64 - flyout.LastDeactivatedTick < 220)
                return;
        }
        ShowFlyout();
    }

    void ShowFlyout(bool anchorTopCenter = false)
    {
        if (Exiting) return;
        var (_, scale) = Native.WorkArea();
        if (flyout != null && flyout.NeedsRecreate(scale))
        {
            flyout.DisposeWindow();
            flyout = null;
        }
        flyout ??= new TrayFlyoutWindow(scale);
        flyout.ShowPanel(anchorTopCenter);
        Sample();
        Refresh();
    }

    void OnDisplayChanged()
    {
        if (Exiting) return;
        Refresh();
        bool wasVisible = flyout != null && flyout.AppWindow.IsVisible;
        if (flyout != null)
        {
            flyout.DisposeWindow();
            flyout = null;
        }
        if (wasVisible || reopenFlyoutPending)
        {
            reopenFlyoutPending = true;
            reopenFlyout?.Stop();
            reopenFlyout?.Start();
        }
        if (overlay != null)
        {
            var scale = Native.WorkArea(Config.PosX == -1 && Config.PosY == -1
                ? new Windows.Graphics.PointInt32(0, 0)
                : new Windows.Graphics.PointInt32(Config.PosX, Config.PosY)).Scale;
            if (overlay.NeedsRecreate(scale))
            {
                overlay.DisposeWindow();
                overlay = null;
                if (Config.Enabled) EnsureOverlay();
            }
            else if (Config.Enabled)
            {
                overlay.UpdateHud();
            }
        }
        if (main != null && main.AppWindow.IsVisible)
            main.EnsureInWorkArea();
        EdgeGestures?.OnDisplayOrThemeChanged();
    }

    void EnsureOverlay()
    {
        if (overlay != null)
        {
            uint winDpi = Native.GetDpiForWindow(Native.Handle(overlay));
            double curScale = winDpi > 0 ? winDpi / 96d : Native.WorkArea(Config.PosX == -1 && Config.PosY == -1
                ? new Windows.Graphics.PointInt32(0, 0)
                : new Windows.Graphics.PointInt32(Config.PosX, Config.PosY)).Scale;
            if (!overlay.NeedsRecreate(curScale))
            {
                overlay.UpdateHud();
                return;
            }
            overlay.DisposeWindow();
            overlay = null;
        }
        var scale = Native.WorkArea(Config.PosX == -1 && Config.PosY == -1
            ? new Windows.Graphics.PointInt32(0, 0)
            : new Windows.Graphics.PointInt32(Config.PosX, Config.PosY)).Scale;
        overlay = new FpsHudWindow(scale);
        overlay.UpdateHud();
    }

    void Launch(int flags)
    {
        if (Exiting) return;
        if ((flags & Program.Hud) != 0) Config.Enabled = true;
        bool theme = (flags & (Program.Light | Program.Dark)) != 0;
        if (theme) Config.IsDark = (flags & Program.Dark) != 0;
        bool lang = (flags & (Program.LangZh | Program.LangEn)) != 0;
        if (lang) Lang.SetZh((flags & Program.LangZh) != 0);
        ApplySettings(theme || lang);
        if (lang)
        {
            tray?.UpdateTip();
            Refresh();
            Sample();
        }
        int page = flags & 7;
        if (page is >= 1 and <= 4) Open(page - 1);
        if ((flags & Program.Flyout) != 0)
        {
            reopenFlyoutPending = false;
            reopenFlyout?.Stop();
            ShowFlyout();
        }
    }

    internal void Open(int page)
    {
        reopenFlyoutPending = false;
        reopenFlyout?.Stop();
        flyout?.AppWindow.Hide();
        main.ShowPage(page);
        Sample();
    }

    internal void ToggleTheme()
    {
        Config.IsDark = !Config.IsDark;
        ApplySettings(true);
    }

    internal void ToggleLanguage()
    {
        Lang.SetZh(!Lang.IsZh);
        tray?.UpdateTip();
        ApplySettings(true);
        Refresh();
        Sample();
    }

    internal bool ChordDeviceConnected => keyRemap?.Connected == true;

    internal void UpdateKeyMapping(Action<KeyMappingConfig> update)
    {
        update(KeyMapping);
        SaveUiSettings();
        keyRemap?.RequestSync(force: true);
        DeviceChanged?.Invoke();
    }

    void LogCrash(string source, Exception ex, string message)
    {
        try
        {
            string dir = Path.GetDirectoryName(settings);
            Directory.CreateDirectory(dir);
            string line = $"[{DateTime.Now:O}] [{source}] hr=0x{(ex?.HResult ?? 0):X8} {ex?.GetType().FullName}: {message}\r\n{ex?.StackTrace}\r\n";
            File.AppendAllText(Path.Combine(dir, "crash.log"), line);
        }
        catch { }
    }

    void SaveUiSettings()
    {
        try
        {
            string dir = Path.GetDirectoryName(settings);
            Directory.CreateDirectory(dir);
            string tmp = settings + ".tmp";
            string body =
                $"Theme={Theme}\r\nLang={(Lang.IsZh ? "zh" : "en")}\r\n" +
                $"KeyMapEnabled={KeyMapping.Enabled}\r\n" +
                $"BypassEnabled={BypassEnabled}\r\nBypassThreshold={bypassThreshold}\r\n" +
                $"VolumeDownKey={KeyMapping.VolumeDown.Vk}\r\n" +
                $"VolumeDownScan={KeyMapping.VolumeDown.ScanCode}\r\n" +
                $"VolumeDownUseScan={KeyMapping.VolumeDown.UseScanCode}\r\n" +
                $"VolumeDownExtended={KeyMapping.VolumeDown.Extended}\r\n" +
                $"VolumeDownModifiers={KeyMapping.VolumeDown.Modifiers}\r\n" +
                $"VolumeUpKey={KeyMapping.VolumeUp.Vk}\r\n" +
                $"VolumeUpScan={KeyMapping.VolumeUp.ScanCode}\r\n" +
                $"VolumeUpUseScan={KeyMapping.VolumeUp.UseScanCode}\r\n" +
                $"VolumeUpExtended={KeyMapping.VolumeUp.Extended}\r\n" +
                $"VolumeUpModifiers={KeyMapping.VolumeUp.Modifiers}\r\n";
            File.WriteAllText(tmp, body);
            File.Move(tmp, settings, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            HardwareError = Lang.T("无法保存设置 ", "Failed to save settings ") + ex.Message;
            DeviceChanged?.Invoke();
        }
    }

    internal void SetBypassThreshold(int threshold)
    {
        bypassThreshold = Math.Clamp(threshold, 50, 100);
        SaveUiSettings();
    }

    internal void SetBypassEnabled(bool enabled)
    {
        BypassEnabled = enabled;
        retryBypass = 0;
        SaveUiSettings();
        BypassChanged?.Invoke();
        Sample();
    }

    async Task ApplyAutomaticBypass()
    {
        if (!BypassEnabled && !bypassAutoState) return;
        bool want = BypassEnabled && Win32GameDisplayController.CanBypass(bypassThreshold);
        if (want == bypassAutoState)
        {
            if (BypassFailed) { retryBypass = 0; BypassChanged?.Invoke(); }
            return;
        }
        if (Environment.TickCount64 < retryBypass) return;
        bool sent = await Task.Run(() => BatteryRateReader.RequestChargeMode(want));
        if (sent) bypassAutoState = want;
        retryBypass = sent ? 0 : Environment.TickCount64 + 15000;
        BypassChanged?.Invoke();
    }
    internal void ApplySettings(bool saveUi = false)
    {
        if (saveUi) SaveUiSettings();
        Config.Save();
        SettingsChanged?.Invoke();
        EdgeGestures?.OnDisplayOrThemeChanged();
        if (Config.Enabled) EnsureOverlay();
        else overlay?.AppWindow.Hide();
    }

    async void Sample()
    {
        if (samplingNow || Exiting) return;
        samplingNow = true;
        try
        {
            bool capture = Config.Enabled || (main.AppWindow.IsVisible && main.CurrentPage == 3);
            bool powerVisible = flyout?.AppWindow.IsVisible == true ||
                (main.AppWindow.IsVisible && main.CurrentPage == 0) || (capture && Config.ShowPower);
            var prev = Stats;
            var next = await Task.Run(() => telemetry.Sample(capture, powerVisible));
            Stats = next;
            if (!Exiting) await ApplyAutomaticBypass();
            if (Exiting) return;
            if (prev == null || prev.Cpu != next.Cpu || prev.Ram != next.Ram || prev.Battery != next.Battery ||
                capture || Config.Enabled)
                StatsChanged?.Invoke();
            if (Config.Enabled) EnsureOverlay();
        }
        finally { samplingNow = false; }
    }

    internal void Refresh()
    {
        if (Exiting) return;
        keyRemap?.RequestSync();
        Change(null);
    }

    internal async void Change(Func<HardwareBackend, string> action)
    {
        if (Exiting || (action == null && queue.CurrentCount == 0)) return;
        await queue.WaitAsync();
        bool changed = action != null;
        try
        {
            if (Exiting) return;
            var prevDevice = Device;
            string prevErr = HardwareError;
            var result = await Task.Run(() => (Error: action?.Invoke(hardware), Device: hardware.Sync()));
            Device = result.Device;
            if (action != null) HardwareError = result.Error;
            if (action == null)
                changed = !Equals(prevDevice, result.Device) || prevErr != HardwareError;
        }
        catch (Exception ex) { HardwareError = ex.Message; changed = true; }
        finally { queue.Release(); }
        if (!Exiting && changed) DeviceChanged?.Invoke();
    }

    internal async Task<string> SwitchOpenGlEngine(bool native)
    {
        if (Exiting || OglBusy) return null;
        if (Device?.Graphics is { } cur && !string.IsNullOrEmpty(cur.AdapterKeyPath) && cur.IsNativeFreedrenoActive == native)
            return null;
        OglBusy = true;
        HardwareError = null;
        DeviceChanged?.Invoke();
        string error = null;
        try
        {
            error = await Task.Run(() => CompatManager.TrySetOpenGlEngine(native, out string err) ? null : err);
            if (error == "NEED_ADMIN")
            {
                using var process = Process.Start(new ProcessStartInfo {
                    FileName = Environment.ProcessPath, UseShellExecute = true, Verb = "runas",
                    Arguments = "--gfx-set-ogl " + (native ? "freedreno" : "zink")
                });
                if (process == null) throw new InvalidOperationException(Lang.T("无法启动管理员进程", "Elevation failed"));
                await process.WaitForExitAsync();
                error = process.ExitCode == 0 ? null : Lang.T($"切换失败 ({process.ExitCode})", $"Switch failed ({process.ExitCode})");
            }
        }
        catch (Exception ex) { error = ex.Message; }
        finally
        {
            OglBusy = false;
            HardwareError = error;
            Refresh();
        }
        return error;
    }

    internal async void ExitApp()
    {
        if (Exiting) return;
        Exiting = true;
        reopenFlyout?.Stop();
        sampling.Stop();
        syncing.Stop();
        torchTimer.Stop();
        // Give an in-flight feature request a chance to finish and turn the LED
        // off. If HID is unresponsive the driver still expires its own lease.
        await Task.WhenAny(Torch.StopAsync(), Task.Delay(2000));
        telemetry.Stop();
        EdgeGestures?.Dispose();
        GameDisplay?.Dispose();
        keyRemap?.Dispose();
        tray.Dispose();
        main.Flush();
        overlay?.DisposeWindow();
        flyout?.DisposeWindow();
        main.Close();
        Exit();
    }
}
