using System;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace ShengControlCenter;

public sealed partial class HomePage : Page
{
    readonly App app = App.Instance;
    readonly Pills area, light, posture, ogl;
    bool updating, scrolling, dirtyDevice, dirtyStats;
    string[] lastPenLabels;

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")]
    static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

    static string[] PostureLabels => Lang.IsZh
        ? new[] { "跟随键盘", "锁定桌面", "锁定平板" }
        : new[] { "Auto", "Desktop", "Tablet" };

    public HomePage()
    {
        InitializeComponent();
        new QuickSettings(Resolution, RefreshRate, Scaling, Output, Surface, Performance, Thermal, false, OutputHint);
        area = new(Area, HardwareBackend.AreaPresets.Select(p => p + "%").ToArray(), i =>
            app.Change(_ => { HardwareBackend.SaveAreaPct(HardwareBackend.AreaPresets[i]); return null; }));
        light = new(Backlight, HardwareBackend.BacklightPresets.Select(p => p + "%").ToArray(),
            i => SetLight(HardwareBackend.BacklightPresets[i]));
        posture = new(Posture, PostureLabels, i => app.Change(h => h.SetPosture(i)));
        ogl = new(OglEngine, new[] { "Zink", "Freedreno" }, i => _ = app.SwitchOpenGlEngine(i == 1));
        foreach (var box in new[] { Middle, Lower })
        {
            box.SelectionChanged += (_, _) =>
            {
                if (!updating && box.SelectedIndex >= 0)
                {
                    bool isMid = box == Middle;
                    int idx = box.SelectedIndex;
                    app.Change(_ => { HardwareBackend.SetPen(isMid, idx); return null; });
                }
            };
        }
        HighResponse.Toggled += (_, _) =>
        {
            if (updating) return;
            bool on = HighResponse.IsOn;
            app.Change(_ => { HardwareBackend.SaveTouchHighResp(on); return null; });
        };
        TouchpadSmooth.Toggled += (_, _) =>
        {
            if (updating) return;
            bool on = TouchpadSmooth.IsOn;
            app.Change(h => h.SetTouchpadSmooth(on));
        };
        ShortcutEnabled.Toggled += (_, _) =>
        {
            if (updating) return;
            bool on = ShortcutEnabled.IsOn;
            app.UpdateKeyMapping(m => m.Enabled = on);
        };
        EdgeEnabledSwitch.Toggled += (_, _) =>
        {
            if (updating || app.EdgeGestures == null) return;
            var cfg = app.EdgeGestures.GetConfigSnapshot();
            cfg.Enabled = EdgeEnabledSwitch.IsOn;
            app.EdgeGestures.UpdateConfig(cfg, applyWindowsSwipes: false, out _);
            RefreshEdgeGestureControls();
        };
        foreach (var chk in new[] { EdgeLeftCheck, EdgeRightCheck, EdgeTopCheck, EdgeBackCheck, EdgeFsPauseCheck, EdgePenPauseCheck })
        {
            chk.Click += (_, _) =>
            {
                if (updating || app.EdgeGestures == null) return;
                var cfg = app.EdgeGestures.GetConfigSnapshot();
                cfg.LeftEnabled = EdgeLeftCheck.IsChecked == true;
                cfg.RightEnabled = EdgeRightCheck.IsChecked == true;
                cfg.TopEnabled = EdgeTopCheck.IsChecked == true;
                cfg.BackEnabled = EdgeBackCheck.IsChecked == true;
                cfg.PauseInFullscreen = EdgeFsPauseCheck.IsChecked == true;
                cfg.PauseOnPenProximity = EdgePenPauseCheck.IsChecked == true;
                app.EdgeGestures.UpdateConfig(cfg, applyWindowsSwipes: false, out _);
                RefreshEdgeGestureControls();
            };
        }
        if (app.EdgeGestures != null)
            app.EdgeGestures.StateChanged += OnEdgeGestureStateChanged;
        app.DeviceChanged += Update;
        app.StatsChanged += ReadStats;
        app.SettingsChanged += ApplyLang;
        MainScroll.StateChanged += (s, _) =>
        {
            if (s.State != ScrollingInteractionState.Idle)
            {
                scrolling = true;
                return;
            }
            scrolling = false;
            if (dirtyDevice) { dirtyDevice = false; Update(); }
            if (dirtyStats) { dirtyStats = false; ReadStats(); }
        };
        ApplyLang();
        Update();
        ReadStats();
    }

    void ApplyLang()
    {
        updating = true;
        PageTitle.Text = Lang.T("设备概览", "Overview");
        DisplaySection.Text = Lang.T("显示", "Display");
        ScalingHeader.Text = Lang.T("画面填充", "Scaling");
        OutputHeader.Text = Lang.T("外接显示器", "External Display");
        PerfSection.Text = Lang.T("性能", "Performance");
        ThermalHeader.Text = Lang.T("温控", "Thermal");
        TouchSection.Text = Lang.T("触控与手写笔", "Touch & Pen");
        HighResponse.OnContent = HighResponse.OffContent = Lang.T("触控高响应", "High-Response Touch");
        PenAreaHeader.Text = Lang.T("有效区域", "Active Area");
        Middle.Header = Lang.T("上侧键", "Upper Button");
        Lower.Header = Lang.T("下侧键", "Lower Button");
        int midIdx = app.Device?.Middle ?? Middle.SelectedIndex;
        int lowIdx = app.Device?.Lower ?? Lower.SelectedIndex;
        var penLabels = Enumerable.Range(0, 4).Select(HardwareBackend.PenActionLabel).ToArray();
        if (lastPenLabels == null || !lastPenLabels.SequenceEqual(penLabels))
        {
            lastPenLabels = penLabels;
            Middle.ItemsSource = penLabels;
            Lower.ItemsSource = penLabels;
        }
        if (midIdx >= 0 && Middle.SelectedIndex != midIdx) Middle.SelectedIndex = midIdx;
        if (lowIdx >= 0 && Lower.SelectedIndex != lowIdx) Lower.SelectedIndex = lowIdx;
        PairBtn.Content = Lang.T("配对触控笔", "Pair Pen");
        PenSettingsBtn.Content = Lang.T("笔设置", "Pen Settings");
        KeyboardSection.Text = Lang.T("键盘与形态", "Keyboard & Posture");
        DimBtn.Content = Lang.T("调暗 10%", "-10%");
        BrightenBtn.Content = Lang.T("调亮 10%", "+10%");
        PostureBtn.Content = Lang.T("切换形态", "Toggle Posture");
        RepairBtn.Content = Lang.T("修复图标间距", "Fix Icon Spacing");
        posture.UpdateNames(PostureLabels);
        TouchpadSmooth.OnContent = TouchpadSmooth.OffContent = Lang.T("触控板平滑增强", "Touchpad Smoothing");
        OglSection.Text = Lang.T("OpenGL 引擎", "OpenGL Engine");
        ShortcutSection.Text = Lang.T("快捷键", "Shortcuts");
        ShortcutEnabled.OnContent = ShortcutEnabled.OffContent = Lang.T("电源组合键", "Power Chords");
        VolDownLabel.Text = Lang.T("电源 + 音量减", "Power + Volume Down");
        VolUpLabel.Text = Lang.T("电源 + 音量加", "Power + Volume Up");
        EdgeSection.Text = Lang.T("边缘触控手势", "Edge Touch Gestures");
        EdgeHint.Text = Lang.T(
            "左滑调亮度，右滑调音量，顶部下拉唤出控制中心浮窗，双侧向内滑返回（默认关闭，支持全屏与手写笔自动避让）。",
            "Slide left for brightness, right for volume, pull down top for the Control Center flyout, swipe inward for Back (off by default, auto-pauses in fullscreen and near stylus).");
        EdgeEnabledSwitch.OnContent = EdgeEnabledSwitch.OffContent = Lang.T("启用边缘手势", "Enable Edge Gestures");
        EdgeConfigBtn.Content = Lang.T("手势设置", "Configure");
        EdgeLeftCheck.Content = Lang.T("左侧调亮度", "Left Brightness");
        EdgeRightCheck.Content = Lang.T("右侧调音量", "Right Volume");
        EdgeTopCheck.Content = Lang.T("顶部下拉浮窗", "Top Pull Flyout");
        EdgeBackCheck.Content = Lang.T("侧滑返回", "Inward Back");
        EdgeFsPauseCheck.Content = Lang.T("全屏应用自动暂停", "Auto-Pause Fullscreen");
        EdgePenPauseCheck.Content = Lang.T("手写笔靠近自动避让", "Auto-Pause Near Pen");
        RefreshShortcutControls();
        RefreshEdgeGestureControls();
        updating = false;
    }

    void OnEdgeGestureStateChanged()
    {
        DispatcherQueue?.TryEnqueue(RefreshEdgeGestureControls);
    }

    void RefreshEdgeGestureControls()
    {
        if (app.EdgeGestures == null) return;
        var cfg = app.EdgeGestures.GetConfigSnapshot();
        var st = app.EdgeGestures.GetStatusSnapshot();
        bool prev = updating;
        updating = true;
        EdgeEnabledSwitch.IsOn = cfg.Enabled;
        EdgeQuickPanel.Visibility = cfg.Enabled ? Visibility.Visible : Visibility.Collapsed;
        EdgeLeftCheck.Content = cfg.SwapLeftRight
            ? Lang.T("左侧调音量", "Left Volume")
            : Lang.T("左侧调亮度", "Left Brightness");
        EdgeRightCheck.Content = cfg.SwapLeftRight
            ? Lang.T("右侧调亮度", "Right Brightness")
            : Lang.T("右侧调音量", "Right Volume");
        EdgeLeftCheck.IsChecked = cfg.LeftEnabled;
        EdgeRightCheck.IsChecked = cfg.RightEnabled;
        EdgeTopCheck.IsChecked = cfg.TopEnabled;
        EdgeBackCheck.IsChecked = cfg.BackEnabled;
        EdgeFsPauseCheck.IsChecked = cfg.PauseInFullscreen;
        EdgePenPauseCheck.IsChecked = cfg.PauseOnPenProximity;

        if (!cfg.Enabled)
            EdgeStatus.Text = Lang.T("已关闭", "Off");
        else if (st.PausedFullscreen)
            EdgeStatus.Text = Lang.T("全屏避让中", "Paused (Fullscreen)");
        else if (st.PausedPen)
            EdgeStatus.Text = Lang.T("手写笔避让中", "Paused (Pen)");
        else if (cfg.UseRawHidPassive)
            EdgeStatus.Text = st.RawTouchSeen
                ? Lang.T("Raw HID 旁路 (已收到触摸)", "Raw HID Passive (Active)")
                : Lang.T("Raw HID 旁路 (等待触摸)", "Raw HID Passive");
        else
            EdgeStatus.Text = st.RawHidActive
                ? Lang.T("运行中 (边条 + HID 顶边)", "Active (Strip + HID Top)")
                : Lang.T("运行中 (边条模式)", "Active (Strip)");
        updating = prev;
    }

    void RefreshShortcutControls()
    {
        var km = app.KeyMapping;
        if (ShortcutEnabled.IsOn != km.Enabled) ShortcutEnabled.IsOn = km.Enabled;
        string down = km.VolumeDown.FormatLabel();
        if (!Equals(VolDownBtn.Content, down)) VolDownBtn.Content = down;
        string up = km.VolumeUp.FormatLabel();
        if (!Equals(VolUpBtn.Content, up)) VolUpBtn.Content = up;
        if (VolDownBtn.IsEnabled != km.Enabled) VolDownBtn.IsEnabled = km.Enabled;
        if (VolUpBtn.IsEnabled != km.Enabled) VolUpBtn.IsEnabled = km.Enabled;
        string status = app.ChordDeviceConnected ? "" : Lang.T("需更新 ShengKeys", "Needs ShengKeys 2.3.1+");
        if (ShortcutStatus.Text != status) ShortcutStatus.Text = status;
    }

    void ReadStats()
    {
        if (scrolling) { dirtyStats = true; return; }
        if (app.Stats is { } s)
        {
            string line = $"{s.Cpu}      {s.Ram}      {s.Battery}";
            if (LiveStats.Text != line) LiveStats.Text = line;
        }
    }

    void Update()
    {
        if (scrolling) { dirtyDevice = true; return; }
        string err = app.HardwareError ?? "";
        if (ErrorText.Text != err) ErrorText.Text = err;
        var errVis = err.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (ErrorText.Visibility != errVis) ErrorText.Visibility = errVis;
        if (app.Device is not { } d) return;
        updating = true;
        area.Select(Array.IndexOf(HardwareBackend.AreaPresets, d.Area));
        if (Middle.SelectedIndex != d.Middle) Middle.SelectedIndex = d.Middle;
        if (Lower.SelectedIndex != d.Lower) Lower.SelectedIndex = d.Lower;
        if (HighResponse.IsOn != d.HighResponse) HighResponse.IsOn = d.HighResponse;
        light.Select(Array.IndexOf(HardwareBackend.BacklightPresets, d.Backlight));
        posture.Select(d.Posture);
        if (TouchpadSmooth.IsOn != d.TouchpadSmooth) TouchpadSmooth.IsOn = d.TouchpadSmooth;
        bool oglFound = !string.IsNullOrEmpty(d.Graphics.AdapterKeyPath);
        ogl.Select(oglFound ? (d.Graphics.IsNativeFreedrenoActive ? 1 : 0) : -1);
        ogl.SetEnabled(0, oglFound && !app.OglBusy);
        ogl.SetEnabled(1, oglFound && d.Graphics.HasNativeFreedreno64 && !app.OglBusy);
        double op = app.OglBusy ? 0.6 : 1.0;
        if (OglEngine.Opacity != op) OglEngine.Opacity = op;
        RefreshShortcutControls();
        updating = false;
    }

    void SetLight(int value) => app.Change(h => { h.SetBacklight(Math.Clamp(value, 0, 100)); return null; });
    int Brightness => app.Device is { Backlight: >= 0 } d ? d.Backlight : 40;
    void Brighten(object sender, RoutedEventArgs e) => SetLight(Brightness + 10);
    void Dim(object sender, RoutedEventArgs e) => SetLight(Brightness - 10);
    void TogglePosture(object sender, RoutedEventArgs e) => app.Change(h => h.SetPosture(HardwareBackend.ToggleTarget()));
    void Repair(object sender, RoutedEventArgs e) => app.Change(_ => { HardwareBackend.FixDesktopIconSpacing(true); return null; });
    void Pair(object sender, RoutedEventArgs e) => app.Change(_ => HardwareBackend.LaunchFocusPenPairing());
    async void PenSettings(object sender, RoutedEventArgs e) => await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:pen"));
    void EditVolDown(object sender, RoutedEventArgs e) => _ = OpenShortcutEditor(isUp: false);
    void EditVolUp(object sender, RoutedEventArgs e) => _ = OpenShortcutEditor(isUp: true);
    void EditEdgeGestures(object sender, RoutedEventArgs e) => _ = OpenEdgeGestureDialog();

    async System.Threading.Tasks.Task OpenEdgeGestureDialog()
    {
        if (app.EdgeGestures == null) return;
        var draft = app.EdgeGestures.GetConfigSnapshot();
        var st = app.EdgeGestures.GetStatusSnapshot();

        var panel = new StackPanel { Spacing = 10, MinWidth = 380 };
        var captureModeBox = new ComboBox
        {
            Header = Lang.T("捕获方式", "Capture Mode"),
            ItemsSource = new[]
            {
                Lang.T("透明边条 + Novatek HID 顶边兜底 (推荐)", "Transparent Strips + Novatek HID Top Fallback (Recommended)"),
                Lang.T("纯 Novatek Raw HID 旁路 (零遮挡，原应用同步收到触摸)", "Novatek Raw HID Passive (Zero Blocking, Apps Still Receive Touch)"),
            },
            SelectedIndex = draft.UseRawHidPassive ? 1 : 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var backKeyBox = new ComboBox
        {
            Header = Lang.T("侧滑返回按键", "Back Swipe Key"),
            ItemsSource = new[] { "Alt + Left", Lang.T("浏览器后退键 (VK_BROWSER_BACK)", "Browser Back (VK_BROWSER_BACK)") },
            SelectedIndex = draft.BackUseBrowserKey ? 1 : 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var swapChk = new CheckBox { Content = Lang.T("左右功能互换 (左音量 / 右亮度)", "Swap Left / Right (Left Volume, Right Brightness)"), IsChecked = draft.SwapLeftRight };
        var invertChk = new CheckBox { Content = Lang.T("反转上下滑动方向", "Invert Vertical Slide Direction"), IsChecked = draft.InvertSlide };
        var osdChk = new CheckBox { Content = Lang.T("显示轻量浮条与返回箭头", "Show Floating OSD & Back Indicator"), IsChecked = draft.ShowOsd };

        Slider MakeSlider(string header, int min, int max, int value) => new()
        {
            Header = header,
            Minimum = min,
            Maximum = max,
            Value = value,
            StepFrequency = 1,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        var widthSl = MakeSlider(Lang.T("边条触发宽度 (DIP)", "Strip Width (DIP)"), 8, 32, draft.StripWidthDip);
        var insetSl = MakeSlider(Lang.T("侧边内移距离 (DIP)", "Side Edge Inset (DIP)"), 0, 24, draft.StripInsetDip);
        var slopSl = MakeSlider(Lang.T("起手防误触死区 (DIP)", "Start Dead-Zone (DIP)"), 6, 24, draft.SlopDip);
        var travelSl = MakeSlider(Lang.T("满行程占屏高比例 (%)", "Full-Range Travel (% Screen Height)"), 25, 90, draft.TravelPercent);
        var backDistSl = MakeSlider(Lang.T("侧滑返回触发距离 (DIP)", "Back Swipe Distance (DIP)"), 28, 96, draft.BackDistanceDip);

        var winLeftChk = new CheckBox { Content = Lang.T("关闭 Windows 左侧新闻/小组件边缘侧滑 (HKCU)", "Disable Windows Left Edge Swipe / Widgets (HKCU)"), IsChecked = draft.DisableWinLeftEdge };
        var winRightChk = new CheckBox { Content = Lang.T("关闭 Windows 右侧通知中心边缘侧滑 (HKCU)", "Disable Windows Right Edge Swipe / Notifications (HKCU)"), IsChecked = draft.DisableWinRightEdge };
        var winHint = new TextBlock
        {
            Text = Lang.T("修改当前用户注册表前自动备份原值，取消勾选并保存即还原；若系统仍抢先触发，注销重登即可生效。",
                "Original HKCU values are backed up before changing and restored when unchecked and saved. Sign out and back in if Explorer still intercepts."),
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        };

        var diagText = new TextBlock
        {
            Text = Lang.T(
                $"运行计数: 顶边起手 {st.TopStarts}, 顶边展开 {st.TopOpens}, 侧滑返回 {st.BackTriggers}",
                $"Session counters: top starts {st.TopStarts}, top opens {st.TopOpens}, back triggers {st.BackTriggers}"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        };
        var probeText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var actionRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var probeBtn = new Button { Content = Lang.T("检测亮度与音量接口", "Probe Brightness & Volume") };
        var resetBtn = new Button { Content = Lang.T("恢复默认参数", "Reset Tuning") };
        actionRow.Children.Add(probeBtn);
        actionRow.Children.Add(resetBtn);

        probeBtn.Click += async (_, _) =>
        {
            probeBtn.IsEnabled = false;
            probeText.Visibility = Visibility.Visible;
            probeText.Text = Lang.T("正在只读检测...", "Probing hardware...");
            var p = await app.EdgeGestures.ProbeHardwareAsync();
            string briPart = p.BrightnessOk
                ? Lang.T($"亮度 {p.Brightness}% ({(p.IsShengPanel ? "XMI6500" : "WMI")})", $"Brightness {p.Brightness}% ({(p.IsShengPanel ? "XMI6500" : "WMI")})")
                : $"Brightness err 0x{unchecked((uint)p.BrightnessHr):X8}";
            string volPart = p.VolumeOk
                ? Lang.T($"音量 {p.Volume}%{(p.Muted ? " (已静音)" : "")}", $"Volume {p.Volume}%{(p.Muted ? " (Muted)" : "")}")
                : $"Volume err 0x{unchecked((uint)p.VolumeHr):X8}";
            probeText.Text = $"{briPart}   |   {volPart}";
            probeBtn.IsEnabled = true;
        };

        resetBtn.Click += (_, _) =>
        {
            draft.ResetGestureTuning();
            captureModeBox.SelectedIndex = draft.UseRawHidPassive ? 1 : 0;
            backKeyBox.SelectedIndex = draft.BackUseBrowserKey ? 1 : 0;
            swapChk.IsChecked = draft.SwapLeftRight;
            invertChk.IsChecked = draft.InvertSlide;
            osdChk.IsChecked = draft.ShowOsd;
            widthSl.Value = draft.StripWidthDip;
            insetSl.Value = draft.StripInsetDip;
            slopSl.Value = draft.SlopDip;
            travelSl.Value = draft.TravelPercent;
            backDistSl.Value = draft.BackDistanceDip;
        };

        foreach (UIElement el in new UIElement[]
        {
            captureModeBox, backKeyBox, swapChk, invertChk, osdChk,
            widthSl, insetSl, slopSl, travelSl, backDistSl,
            winLeftChk, winRightChk, winHint, actionRow, probeText, diagText
        })
            panel.Children.Add(el);

        var scroll = new ScrollViewer
        {
            Content = panel,
            MaxHeight = 520,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = Lang.T("边缘触控手势设置", "Edge Touch Gesture Settings"),
            Content = scroll,
            PrimaryButtonText = Lang.T("保存", "Save"),
            CloseButtonText = Lang.T("取消", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            draft.UseRawHidPassive = captureModeBox.SelectedIndex == 1;
            draft.BackUseBrowserKey = backKeyBox.SelectedIndex == 1;
            draft.SwapLeftRight = swapChk.IsChecked == true;
            draft.InvertSlide = invertChk.IsChecked == true;
            draft.ShowOsd = osdChk.IsChecked == true;
            draft.StripWidthDip = (int)Math.Round(widthSl.Value);
            draft.StripInsetDip = (int)Math.Round(insetSl.Value);
            draft.SlopDip = (int)Math.Round(slopSl.Value);
            draft.TravelPercent = (int)Math.Round(travelSl.Value);
            draft.BackDistanceDip = (int)Math.Round(backDistSl.Value);
            bool prevWinLeft = app.EdgeGestures.GetConfigSnapshot().DisableWinLeftEdge;
            bool prevWinRight = app.EdgeGestures.GetConfigSnapshot().DisableWinRightEdge;
            draft.DisableWinLeftEdge = winLeftChk.IsChecked == true;
            draft.DisableWinRightEdge = winRightChk.IsChecked == true;
            bool applyWin = draft.DisableWinLeftEdge != prevWinLeft || draft.DisableWinRightEdge != prevWinRight;
            string err = app.EdgeGestures.UpdateConfig(draft, applyWindowsSwipes: applyWin, out _);
            if (!string.IsNullOrEmpty(err))
            {
                ErrorText.Text = err;
                ErrorText.Visibility = Visibility.Visible;
            }
            RefreshEdgeGestureControls();
        }
    }

    async System.Threading.Tasks.Task OpenShortcutEditor(bool isUp)
    {
        var draft = (isUp ? app.KeyMapping.VolumeUp : app.KeyMapping.VolumeDown).Clone();
        var root = new StackPanel { Spacing = 10, MinWidth = 360 };
        var preview = new TextBlock { FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        var recordBtn = new ToggleButton { HorizontalAlignment = HorizontalAlignment.Stretch };
        var modeBox = new ComboBox
        {
            Header = Lang.T("模式", "Mode"),
            ItemsSource = new[] { "VK", "Scan Code" },
            SelectedIndex = draft.UseScanCode ? 1 : 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var presetBox = new ComboBox
        {
            Header = Lang.T("常用键", "Key"),
            ItemsSource = KeyCatalog.Presets.Select(p => p.Label).ToArray(),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var codeBox = new TextBox
        {
            Header = Lang.T("代码 (十进制 / 0x十六进制)", "Code (dec / 0xhex)"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var extCheck = new CheckBox { Content = Lang.T("扩展键 (E0)", "Extended (E0)") };

        var modFlags = new[]
        {
            (ChordMods.LCtrl, "LCtrl"), (ChordMods.RCtrl, "RCtrl"),
            (ChordMods.LAlt, "LAlt"), (ChordMods.RAlt, "RAlt"),
            (ChordMods.LShift, "LShift"), (ChordMods.RShift, "RShift"),
            (ChordMods.LWin, "LWin"), (ChordMods.RWin, "RWin"),
        };
        var modButtons = new ToggleButton[modFlags.Length];
        var modGrid = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        for (int c = 0; c < 4; c++) modGrid.ColumnDefinitions.Add(new ColumnDefinition());
        modGrid.RowDefinitions.Add(new RowDefinition());
        modGrid.RowDefinitions.Add(new RowDefinition());
        for (int i = 0; i < modFlags.Length; i++)
        {
            var tb = new ToggleButton
            {
                Content = modFlags[i].Item2,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                FontSize = 12,
                Padding = new Thickness(4, 6, 4, 6),
            };
            modButtons[i] = tb;
            Grid.SetColumn(tb, i % 4);
            Grid.SetRow(tb, i / 4);
            modGrid.Children.Add(tb);
        }

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var clearBtn = new Button { Content = Lang.T("禁用", "Disable") };
        var resetBtn = new Button { Content = Lang.T("默认", "Default") };
        var testBtn = new Button { Content = Lang.T("测试", "Test") };
        var errText = new TextBlock
        {
            FontSize = 12,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
            Visibility = Visibility.Collapsed,
        };
        actions.Children.Add(clearBtn);
        actions.Children.Add(resetBtn);
        actions.Children.Add(testBtn);

        bool syncingUi = false;
        void SyncDialogUi()
        {
            syncingUi = true;
            preview.Text = draft.FormatLabel();
            recordBtn.Content = recordBtn.IsChecked == true
                ? Lang.T("按下任意键…", "Press any key…")
                : Lang.T("录制快捷键", "Record Shortcut");
            modeBox.SelectedIndex = draft.UseScanCode ? 1 : 0;
            presetBox.Visibility = draft.UseScanCode ? Visibility.Collapsed : Visibility.Visible;
            int code = draft.UseScanCode ? draft.ScanCode : draft.Vk;
            codeBox.Text = code > 0 ? $"0x{code:X2}" : "";
            presetBox.SelectedIndex = !draft.UseScanCode
                ? Array.FindIndex(KeyCatalog.Presets, p => p.Vk == draft.Vk)
                : -1;
            extCheck.IsChecked = draft.Extended;
            for (int i = 0; i < modFlags.Length; i++)
                modButtons[i].IsChecked = (draft.Modifiers & (uint)modFlags[i].Item1) != 0;
            syncingUi = false;
        }

        modeBox.SelectionChanged += (_, _) =>
        {
            if (syncingUi) return;
            draft.UseScanCode = modeBox.SelectedIndex == 1;
            SyncDialogUi();
        };
        presetBox.SelectionChanged += (_, _) =>
        {
            if (syncingUi || presetBox.SelectedIndex < 0) return;
            draft.UseScanCode = false;
            draft.Vk = KeyCatalog.Presets[presetBox.SelectedIndex].Vk;
            draft.Extended = KeyCatalog.IsKnownExtendedVk(draft.Vk);
            errText.Visibility = Visibility.Collapsed;
            SyncDialogUi();
        };
        codeBox.TextChanged += (_, _) =>
        {
            if (syncingUi) return;
            string t = codeBox.Text?.Trim() ?? "";
            if (t.Length == 0)
            {
                if (draft.UseScanCode) draft.ScanCode = 0; else draft.Vk = 0;
                preview.Text = draft.FormatLabel();
                errText.Visibility = Visibility.Collapsed;
                return;
            }
            if (KeyCatalog.TryParseCode(t, out int v) && v >= 0 && v <= (draft.UseScanCode ? 0xFF : 0xFE))
            {
                if (draft.UseScanCode) draft.ScanCode = v;
                else
                {
                    draft.Vk = v;
                    draft.Extended = KeyCatalog.IsKnownExtendedVk(v);
                }
                preview.Text = draft.FormatLabel();
                errText.Visibility = Visibility.Collapsed;
            }
            else
            {
                errText.Text = Lang.T("无效代码", "Invalid code");
                errText.Visibility = Visibility.Visible;
            }
        };
        extCheck.Click += (_, _) => { if (!syncingUi) { draft.Extended = extCheck.IsChecked == true; preview.Text = draft.FormatLabel(); } };
        for (int i = 0; i < modButtons.Length; i++)
        {
            int idx = i;
            modButtons[i].Click += (_, _) =>
            {
                if (syncingUi) return;
                uint flag = (uint)modFlags[idx].Item1;
                if (modButtons[idx].IsChecked == true) draft.Modifiers |= flag;
                else draft.Modifiers &= ~flag;
                preview.Text = draft.FormatLabel();
            };
        }
        clearBtn.Click += (_, _) => { draft.Vk = 0; draft.ScanCode = 0; draft.Modifiers = 0; draft.Extended = false; recordBtn.IsChecked = false; SyncDialogUi(); };
        resetBtn.Click += (_, _) => { draft = isUp ? KeyMappingConfig.DefaultVolumeUp() : KeyMappingConfig.DefaultVolumeDown(); recordBtn.IsChecked = false; SyncDialogUi(); };
        testBtn.Click += (_, _) =>
        {
            if (KeySender.Send(draft, out string e)) errText.Visibility = Visibility.Collapsed;
            else { errText.Text = e ?? Lang.T("未设置按键", "No key set"); errText.Visibility = Visibility.Visible; }
        };
        recordBtn.Click += (_, _) => SyncDialogUi();

        void OnRecordKeyDown(object s, KeyRoutedEventArgs ke)
        {
            if (recordBtn.IsChecked != true) return;
            ke.Handled = true;
            int vk = (int)ke.Key;
            if (vk is 0x10 or 0x11 or 0x12 or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x5B or 0x5C)
                return; // Wait for the main non-modifier key.
            uint mods = 0;
            if ((GetAsyncKeyState(0xA2) & 0x8000) != 0) mods |= (uint)ChordMods.LCtrl;
            if ((GetAsyncKeyState(0xA3) & 0x8000) != 0) mods |= (uint)ChordMods.RCtrl;
            if ((GetAsyncKeyState(0xA4) & 0x8000) != 0) mods |= (uint)ChordMods.LAlt;
            if ((GetAsyncKeyState(0xA5) & 0x8000) != 0) mods |= (uint)ChordMods.RAlt;
            if ((GetAsyncKeyState(0xA0) & 0x8000) != 0) mods |= (uint)ChordMods.LShift;
            if ((GetAsyncKeyState(0xA1) & 0x8000) != 0) mods |= (uint)ChordMods.RShift;
            if ((GetAsyncKeyState(0x5B) & 0x8000) != 0) mods |= (uint)ChordMods.LWin;
            if ((GetAsyncKeyState(0x5C) & 0x8000) != 0) mods |= (uint)ChordMods.RWin;
            draft.UseScanCode = false;
            draft.Vk = vk;
            uint vsc = MapVirtualKeyW((uint)vk, 4);
            draft.ScanCode = (int)(vsc & 0xFF);
            draft.Extended = ke.KeyStatus.IsExtendedKey || (vsc >> 8) == 0xE0 || KeyCatalog.IsKnownExtendedVk(vk);
            draft.Modifiers = mods;
            recordBtn.IsChecked = false;
            errText.Visibility = Visibility.Collapsed;
            SyncDialogUi();
        }

        root.Children.Add(preview);
        root.Children.Add(recordBtn);
        root.Children.Add(modeBox);
        root.Children.Add(presetBox);
        root.Children.Add(codeBox);
        root.Children.Add(extCheck);
        root.Children.Add(modGrid);
        root.Children.Add(actions);
        root.Children.Add(errText);
        SyncDialogUi();

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = isUp ? Lang.T("电源 + 音量加", "Power + Volume Up") : Lang.T("电源 + 音量减", "Power + Volume Down"),
            Content = root,
            PrimaryButtonText = Lang.T("保存", "Save"),
            CloseButtonText = Lang.T("取消", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.PreviewKeyDown += OnRecordKeyDown;
        var res = await dialog.ShowAsync();
        if (res == ContentDialogResult.Primary)
        {
            app.UpdateKeyMapping(m =>
            {
                if (isUp) m.VolumeUp = draft.Clone();
                else m.VolumeDown = draft.Clone();
            });
        }
    }
}
