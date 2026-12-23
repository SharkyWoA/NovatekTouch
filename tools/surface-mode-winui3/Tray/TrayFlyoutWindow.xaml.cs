using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;

namespace ShengControlCenter;

public sealed partial class TrayFlyoutWindow : Window
{
    readonly App app = App.Instance;
    readonly QuickSettings quick;
    readonly HudOptions hud;
    readonly double createdScale;
    bool allowClose, disposed, updatingTorch;
    internal long LastDeactivatedTick { get; private set; }

    public TrayFlyoutWindow(double scale = 0)
    {
        createdScale = scale > 0 ? scale : Native.WorkArea().Scale;
        InitializeComponent();
        Native.Floating(this, false);
        quick = new QuickSettings(null, null, null, null, Surface, Performance, Thermal, true, rotation: RotationPills);
        hud = new HudOptions(Master, Metrics, true);
        app.BypassChanged += ReadBypass;
        BypassSwitch.Toggled += (_, _) =>
        {
            if (!updatingBypass && !disposed && !app.Exiting) app.SetBypassEnabled(BypassSwitch.IsOn);
        };
        BypassSlider.ValueChanged += (_, args) =>
        {
            if (updatingBypass || disposed || app.Exiting) return;
            app.SetBypassThreshold((int)Math.Round(args.NewValue));
            ReadBypass();
        };
        app.SettingsChanged += ApplyTheme;
        app.StatsChanged += ReadBattery;
        app.DeviceChanged += ReadError;
        app.Torch.Changed += ReadTorch;
        TorchSwitch.Toggled += (_, _) =>
        {
            if (!updatingTorch && !disposed && !app.Exiting)
            {
                bool wantOn = TorchSwitch.IsOn;
                bool isOn = app.Torch.Status == TorchStatus.On;
                if (wantOn != isOn) _ = app.Torch.ToggleAsync();
            }
        };
        TorchSlider.ValueChanged += (_, args) =>
        {
            if (!updatingTorch && !disposed && !app.Exiting)
                _ = app.Torch.SetLevelAsync((int)Math.Round(args.NewValue));
        };
        Activated += (_, args) =>
        {
            if (!app.Exiting && !disposed && args.WindowActivationState == WindowActivationState.Deactivated)
            {
                LastDeactivatedTick = Environment.TickCount64;
                AppWindow.Hide();
            }
        };
        AppWindow.Closing += (_, args) =>
        {
            if (app.Exiting || allowClose) return;
            args.Cancel = true;
            AppWindow.Hide();
        };
        ApplyTheme();
        ReadBattery();
        ReadError();
    }

    internal bool NeedsRecreate(double currentScale)
    {
        if (disposed) return true;
        if (Math.Abs(createdScale - currentScale) > 0.01) return true;
        uint winDpi = Native.GetDpiForWindow(Native.Handle(this));
        if (winDpi > 0 && Math.Abs(winDpi / 96d - currentScale) > 0.01) return true;
        if (Root.XamlRoot is { } xr && Math.Abs(xr.RasterizationScale - currentScale) > 0.01) return true;
        return false;
    }

    internal void DisposeWindow()
    {
        if (disposed) return;
        disposed = true;
        allowClose = true;
        app.BypassChanged -= ReadBypass;
        app.SettingsChanged -= ApplyTheme;
        app.StatsChanged -= ReadBattery;
        app.DeviceChanged -= ReadError;
        app.Torch.Changed -= ReadTorch;
        quick.Dispose();
        hud.Dispose();
        Close();
    }

    void ReadBattery() => Battery.Text = app.Stats?.Battery ?? "--";

    bool updatingBypass;

    void ReadBypass()
    {
        updatingBypass = true;
        BypassSwitch.IsOn = app.BypassEnabled;
        BypassOnBadge.Opacity = BypassIconOn.Opacity = app.BypassEnabled ? 1 : 0;
        BypassIconOff.Opacity = app.BypassEnabled ? 0 : 1;
        BypassSlider.Value = app.BypassThreshold;
        BypassPercent.Text = $"{app.BypassThreshold}%";
        BypassResult.Text = app.BypassFailed ? Lang.T("请求失败，将重试", "Request failed, retrying")
            : app.BypassRequested ? Lang.T("已请求直供电", "Bypass requested")
            : Lang.T($"接电且低于 {app.BypassThreshold}% 自动开启", $"Enable below {app.BypassThreshold}% on AC power");
        updatingBypass = false;
    }
    void ReadTorch()
    {
        var torch = app.Torch;
        bool isOn = torch.Status == TorchStatus.On;
        string hint = torch.Status switch
        {
            TorchStatus.Missing => Lang.T("需更新 ShengKeys 驱动", "Requires ShengKeys 2.3.1.1+"),
            TorchStatus.Unsupported => Lang.T("未检测到闪光灯", "Flashlight unavailable"),
            TorchStatus.Fault => Lang.T("保护异常，请稍后重试", "Thermal/hardware fault"),
            TorchStatus.Busy => Lang.T("闪光灯正忙", "Flashlight busy"),
            TorchStatus.Suspended => Lang.T("息屏或休眠时不可用", "Unavailable while screen off"),
            TorchStatus.TimedOut => Lang.T("已超时自动关闭", "Auto-off timeout"),
            TorchStatus.IoError => Lang.T("通信失败", "Communication error"),
            TorchStatus.On when !torch.Leased => Lang.T("正由其他程序控制", "Controlled by another app"),
            _ => ""
        };
        updatingTorch = true;
        TorchSwitch.IsOn = isOn;
        TorchSwitch.IsEnabled = torch.CanToggle;
        TorchSlider.IsEnabled = torch.CanAdjust;
        TorchSlider.Value = torch.Level;
        TorchPercent.Text = $"{(int)Math.Round(torch.Level * 100d / 16)}%";
        TorchOnBadge.Opacity = isOn ? 1 : 0;
        TorchIconOn.Opacity = isOn ? 1 : 0;
        TorchIconOff.Opacity = isOn ? 0 : 1;
        TorchHint.Text = hint;
        TorchHint.Visibility = hint.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetHelpText(TorchSwitch, hint);
        AutomationProperties.SetHelpText(TorchSlider, TorchPercent.Text);
        updatingTorch = false;
    }

    void ReadError()
    {
        ErrorText.Text = app.HardwareError ?? "";
        ErrorText.Visibility = ErrorText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void ShowPanel(bool anchorTopCenter = false)
    {
        var (area, monitor, scale) = Native.WorkAreaWithMonitor();
        int edge = Native.TaskbarEdge(monitor, area);
        int margin = Math.Max(8, (int)Math.Round(12 * scale));
        int w = Math.Min((int)Math.Round(456 * scale), area.Right - area.Left - 2 * margin);
        int h = Math.Min((int)Math.Round(680 * scale), area.Bottom - area.Top - 2 * margin);
        int x = anchorTopCenter
            ? area.Left + Math.Max(margin, (area.Right - area.Left - w) / 2)
            : (edge == 0 ? area.Left + margin : area.Right - w - margin);
        int y = anchorTopCenter
            ? area.Top + margin
            : (edge == 1 ? area.Top + margin : area.Bottom - h - margin);
        Scroller.ChangeView(null, 0, null, true);
        AppWindow.MoveAndResize(new RectInt32(x, y, w, h));
        Native.ApplyWindowChrome(this, app.Config.IsDark);
        Activate();
        Native.SetForegroundWindow(Native.Handle(this));
        _ = app.Torch.RefreshAsync();
    }

    void ApplyTheme()
    {
        BypassLabel.Text = Lang.T("自动直供电", "Auto bypass");
        AutomationProperties.SetName(BypassSwitch, BypassLabel.Text);
        AutomationProperties.SetName(BypassSlider, Lang.T("开启电量", "Battery threshold"));
        ReadBypass();
        Root.RequestedTheme = app.Theme;
        ThemeIcon.Glyph = app.Config.IsDark ? "\uE706" : "\uE708";
        TitleText.Text = Lang.T("控制中心", "Control Center");
        LangBtn.Content = Lang.IsZh ? "EN" : "中";
        string langTip = Lang.T("Switch to English", "切换为中文");
        AutomationProperties.SetName(LangBtn, langTip);
        ToolTipService.SetToolTip(LangBtn, langTip);
        string themeTip = Lang.T("切换主题", "Toggle Theme");
        AutomationProperties.SetName(ThemeBtn, themeTip);
        ToolTipService.SetToolTip(ThemeBtn, themeTip);
        OpenBtn.Content = Lang.T("主窗口", "Open");
        TorchLabel.Text = Lang.T("手电筒", "Flashlight");
        AutomationProperties.SetName(TorchSwitch, TorchLabel.Text);
        AutomationProperties.SetName(TorchSlider, Lang.T("手电筒亮度", "Flashlight brightness"));
        ReadTorch();
        RotationHeader.Text = Lang.T("旋转方向", "Rotation");
        SurfaceHeader.Text = Lang.T("触控模式", "Touch Mode");
        PerfHeader.Text = Lang.T("性能", "Performance");
        ThermalHeader.Text = Lang.T("温控", "Thermal");
        HudHeader.Text = Lang.T("性能浮窗", "FPS HUD");
        AutomationProperties.SetName(Master, HudHeader.Text);
        AudioBtn.Content = Lang.T("音频", "Audio");
        GraphicsBtn.Content = Lang.T("图形", "Graphics");
        QuitBtn.Content = Lang.T("退出", "Quit");
        Native.ApplyWindowChrome(this, app.Config.IsDark);
    }

    void ChangeTheme(object sender, RoutedEventArgs e) => app.ToggleTheme();
    void ChangeLang(object sender, RoutedEventArgs e) => app.ToggleLanguage();
    void Open(object sender, RoutedEventArgs e) => app.Open(0);
    void Audio(object sender, RoutedEventArgs e) => app.Open(1);
    void Graphics(object sender, RoutedEventArgs e) => app.Open(2);
    void Quit(object sender, RoutedEventArgs e) => app.ExitApp();
}
