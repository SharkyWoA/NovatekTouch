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
        new QuickSettings(Resolution, RefreshRate, Scaling, Output, Surface, Performance, Thermal, false, OutputHint, RotationPills);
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
        AutoRotateSwitch.Toggled += (_, _) =>
        {
            if (updating) return;
            app.SetAutoRotateDesktop(AutoRotateSwitch.IsOn);
        };
        ShortcutEnabled.Toggled += (_, _) =>
        {
            if (updating) return;
            bool on = ShortcutEnabled.IsOn;
            app.UpdateKeyMapping(m => m.Enabled = on);
        };
        app.DeviceChanged += Update;
        app.StatsChanged += ReadStats;
        app.SettingsChanged += ApplyLang;
        MainScroll.ViewChanging += (_, _) => scrolling = true;
        MainScroll.ViewChanged += (_, e) =>
        {
            if (e.IsIntermediate) return;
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
        RotationHeader.Text = Lang.T("旋转方向", "Rotation");
        AutoRotateSwitch.OnContent = AutoRotateSwitch.OffContent = Lang.T("自动旋转", "Auto-Rotate");
        AutoRotateSwitch.IsOn = app.AutoRotateDesktop;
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
        RefreshShortcutControls();
        updating = false;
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
        if (AutoRotateSwitch.IsOn != app.AutoRotateDesktop) AutoRotateSwitch.IsOn = app.AutoRotateDesktop;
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
