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
        quick = new QuickSettings(Resolution, RefreshRate, Scaling, Output, Surface, Performance, Thermal, true, OutputHint);
        hud = new HudOptions(Master, Metrics, true);
        app.SettingsChanged += ApplyTheme;
        app.StatsChanged += ReadBattery;
        app.DeviceChanged += ReadError;
        app.Torch.Changed += ReadTorch;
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
        app.SettingsChanged -= ApplyTheme;
        app.StatsChanged -= ReadBattery;
        app.DeviceChanged -= ReadError;
        app.Torch.Changed -= ReadTorch;
        quick.Dispose();
        hud.Dispose();
        Close();
    }

    void ReadBattery() => Battery.Text = app.Stats?.Battery ?? "--";

    void ToggleTorch(object sender, RoutedEventArgs e) => _ = app.Torch.ToggleAsync();

    void ReadTorch()
    {
        var torch = app.Torch;
        string hint = torch.Status switch
        {
            TorchStatus.Missing => Lang.T("请更新 ShengKeys 驱动以使用手电筒。", "Update ShengKeys to use the flashlight."),
            TorchStatus.Unsupported => Lang.T("未找到支持的闪光灯。", "No supported flashlight found."),
            TorchStatus.Fault => Lang.T("灯光控制或温度保护异常，请稍后重试。", "Flashlight or thermal protection fault. Retry later."),
            TorchStatus.Busy => Lang.T("闪光灯正忙，请稍后重试。", "Flashlight is busy. Retry later."),
            TorchStatus.Suspended => Lang.T("休眠或熄屏时不可用。", "Unavailable during sleep or while the screen is off."),
            TorchStatus.TimedOut => Lang.T("手电筒已超时关闭。", "Flashlight timed out and turned off."),
            TorchStatus.Checking => Lang.T("正在检查手电筒…", "Checking flashlight…"),
            TorchStatus.Starting => Lang.T("正在开启…", "Turning on…"),
            TorchStatus.Stopping => Lang.T("正在关闭…", "Turning off…"),
            TorchStatus.IoError => Lang.T("无法确认灯光状态，请检查 ShengKeys。", "Could not confirm flashlight state. Check ShengKeys."),
            TorchStatus.On when !torch.Leased => Lang.T("手电筒已由其他程序开启。", "Another app turned on the flashlight."),
            TorchStatus.On => Lang.T("5 秒后转为持续亮度，5 分钟后自动关闭。", "Sustained brightness after 5 seconds. Auto-off after 5 minutes."),
            _ => ""
        };
        updatingTorch = true;
        TorchButton.IsChecked = torch.Status == TorchStatus.On;
        TorchButton.IsEnabled = torch.CanToggle;
        TorchSlider.IsEnabled = torch.CanAdjust;
        TorchSlider.Value = torch.Level;
        TorchPercent.Text = $"{(int)Math.Round(torch.Level * 100d / 16)}%";
        TorchHint.Text = hint;
        TorchHint.Visibility = hint.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetHelpText(TorchButton, hint);
        AutomationProperties.SetHelpText(TorchSlider, TorchPercent.Text);
        updatingTorch = false;
    }

    void ReadError()
    {
        ErrorText.Text = app.HardwareError ?? "";
        ErrorText.Visibility = ErrorText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void ShowPanel()
    {
        var (area, monitor, scale) = Native.WorkAreaWithMonitor();
        int edge = Native.TaskbarEdge(monitor, area);
        int margin = Math.Max(8, (int)Math.Round(12 * scale));
        int w = Math.Min((int)Math.Round(456 * scale), area.Right - area.Left - 2 * margin);
        int h = Math.Min((int)Math.Round(886 * scale), area.Bottom - area.Top - 2 * margin);
        int x = edge == 0 ? area.Left + margin : area.Right - w - margin;
        int y = edge == 1 ? area.Top + margin : area.Bottom - h - margin;
        Scroller.ChangeView(null, 0, null, true);
        AppWindow.MoveAndResize(new RectInt32(x, y, w, h));
        Native.ApplyWindowChrome(this, app.Config.IsDark);
        Activate();
        Native.SetForegroundWindow(Native.Handle(this));
        _ = app.Torch.RefreshAsync();
    }

    void ApplyTheme()
    {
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
        AutomationProperties.SetName(TorchButton, TorchLabel.Text);
        AutomationProperties.SetName(TorchSlider, Lang.T("手电筒亮度", "Flashlight brightness"));
        ReadTorch();
        DisplayHeader.Text = Lang.T("显示", "Display");
        OutputHeader.Text = Lang.T("外接显示器", "External Display");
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
