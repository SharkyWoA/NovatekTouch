using System;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ShengControlCenter;

public sealed partial class HomePage : Page
{
    sealed record KeyOption(string Name, int Code);

    readonly KeyOption[] keyOptions = CreateKeyOptions();

    static KeyOption[] CreateKeyOptions()
    {
        var options = new System.Collections.Generic.List<KeyOption>
        {
            new(Lang.T("无", "None"), 0), new("Print Screen", 0x2c), new("Escape", 0x1b),
            new("Enter", 0x0d), new("Space", 0x20), new("Tab", 0x09), new("Backspace", 0x08),
            new("Insert", 0x2d), new("Delete", 0x2e), new("Home", 0x24), new("End", 0x23),
            new("Page Up", 0x21), new("Page Down", 0x22), new("Left", 0x25), new("Up", 0x26),
            new("Right", 0x27), new("Down", 0x28)
        };
        for (int key = 0x30; key <= 0x39; key++) options.Add(new(((char)key).ToString(), key));
        for (int key = 0x41; key <= 0x5a; key++) options.Add(new(((char)key).ToString(), key));
        for (int key = 1; key <= 24; key++) options.Add(new($"F{key}", 0x6f + key));
        return options.ToArray();
    }

    readonly App app = App.Instance;
    readonly Pills area, light, posture, ogl;
    bool updating;

    static string[] PostureLabels => Lang.IsZh
        ? new[] { "跟随键盘", "锁定桌面", "锁定平板" }
        : new[] { "Auto", "Desktop", "Tablet" };

    public HomePage()
    {
        InitializeComponent();
        new QuickSettings(Resolution, RefreshRate, Scaling, Output, Surface, Performance, false, OutputHint);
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
        VolumeDownTarget.SelectionChanged += (_, _) => UpdateKeyMap(false);
        VolumeUpTarget.SelectionChanged += (_, _) => UpdateKeyMap(true);
        foreach (var box in new[] { DownControl, DownAlt, DownShift, DownWindows })
        {
            box.Checked += (_, _) => UpdateKeyMap(false);
            box.Unchecked += (_, _) => UpdateKeyMap(false);
        }
        foreach (var box in new[] { UpControl, UpAlt, UpShift, UpWindows })
        {
            box.Checked += (_, _) => UpdateKeyMap(true);
            box.Unchecked += (_, _) => UpdateKeyMap(true);
        }
        KeyMapEnabled.Toggled += (_, _) =>
        {
            if (!updating) app.UpdateKeyMapping(config => config.Enabled = KeyMapEnabled.IsOn);
        };
        app.DeviceChanged += Update;
        app.StatsChanged += ReadStats;
        app.SettingsChanged += ApplyLang;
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
        TouchSection.Text = Lang.T("触控与手写笔", "Touch & Pen");
        HighResponse.OnContent = HighResponse.OffContent = Lang.T("触控高响应", "High-Response Touch");
        PenAreaHeader.Text = Lang.T("有效区域", "Active Area");
        Middle.Header = Lang.T("上侧键", "Upper Button");
        Lower.Header = Lang.T("下侧键", "Lower Button");
        int midIdx = app.Device?.Middle ?? Middle.SelectedIndex;
        int lowIdx = app.Device?.Lower ?? Lower.SelectedIndex;
        var penLabels = Enumerable.Range(0, 4).Select(HardwareBackend.PenActionLabel).ToArray();
        Middle.ItemsSource = penLabels;
        Lower.ItemsSource = penLabels;
        if (midIdx >= 0) Middle.SelectedIndex = midIdx;
        if (lowIdx >= 0) Lower.SelectedIndex = lowIdx;
        PairBtn.Content = Lang.T("配对触控笔", "Pair Pen");
        PenSettingsBtn.Content = Lang.T("笔设置", "Pen Settings");
        KeyboardSection.Text = Lang.T("键盘与形态", "Keyboard & Posture");
        DimBtn.Content = Lang.T("调暗 10%", "-10%");
        BrightenBtn.Content = Lang.T("调亮 10%", "+10%");
        PostureBtn.Content = Lang.T("切换形态", "Toggle Posture");
        RepairBtn.Content = Lang.T("修复图标间距", "Fix Icon Spacing");
        KeyMapSection.Text = Lang.T("按键映射", "Key Mapping");
        KeyMapEnabled.Header = Lang.T("启用组合键映射", "Enable key mapping");
        UpdateKeyMapHint();
        VolumeDownChord.Text = Lang.T("电源 + 音量减", "Power + Volume Down");
        VolumeUpChord.Text = Lang.T("电源 + 音量加", "Power + Volume Up");
        DownControl.Content = UpControl.Content = "Ctrl";
        DownAlt.Content = UpAlt.Content = "Alt";
        DownShift.Content = UpShift.Content = "Shift";
        DownWindows.Content = UpWindows.Content = "Win";
        keyOptions[0] = new(Lang.T("无", "None"), 0);
        var names = keyOptions.Select(option => option.Name).ToArray();
        VolumeDownTarget.ItemsSource = names;
        VolumeUpTarget.ItemsSource = names;
        KeyMapEnabled.IsOn = app.KeyMapping.Enabled;
        VolumeDownTarget.SelectedIndex = Array.FindIndex(keyOptions, k => k.Code == app.KeyMapping.VolumeDownKey);
        VolumeUpTarget.SelectedIndex = Array.FindIndex(keyOptions, k => k.Code == app.KeyMapping.VolumeUpKey);
        DownControl.IsChecked = (app.KeyMapping.VolumeDownModifiers & KeyRemapService.ModControl) != 0;
        DownAlt.IsChecked = (app.KeyMapping.VolumeDownModifiers & KeyRemapService.ModAlt) != 0;
        DownShift.IsChecked = (app.KeyMapping.VolumeDownModifiers & KeyRemapService.ModShift) != 0;
        DownWindows.IsChecked = (app.KeyMapping.VolumeDownModifiers & KeyRemapService.ModWindows) != 0;
        UpControl.IsChecked = (app.KeyMapping.VolumeUpModifiers & KeyRemapService.ModControl) != 0;
        UpAlt.IsChecked = (app.KeyMapping.VolumeUpModifiers & KeyRemapService.ModAlt) != 0;
        UpShift.IsChecked = (app.KeyMapping.VolumeUpModifiers & KeyRemapService.ModShift) != 0;
        UpWindows.IsChecked = (app.KeyMapping.VolumeUpModifiers & KeyRemapService.ModWindows) != 0;
        posture.UpdateNames(PostureLabels);
        OglSection.Text = Lang.T("OpenGL 引擎", "OpenGL Engine");
        updating = false;
    }

    void UpdateKeyMap(bool volumeUp)
    {
        if (updating) return;
        if (volumeUp)
        {
            int modifiers = (UpControl.IsChecked == true ? KeyRemapService.ModControl : 0) |
                (UpAlt.IsChecked == true ? KeyRemapService.ModAlt : 0) |
                (UpShift.IsChecked == true ? KeyRemapService.ModShift : 0) |
                (UpWindows.IsChecked == true ? KeyRemapService.ModWindows : 0);
            app.UpdateKeyMapping(config =>
            {
                if (VolumeUpTarget.SelectedIndex >= 0) config.VolumeUpKey = keyOptions[VolumeUpTarget.SelectedIndex].Code;
                config.VolumeUpModifiers = modifiers;
            });
        }
        else
        {
            int modifiers = (DownControl.IsChecked == true ? KeyRemapService.ModControl : 0) |
                (DownAlt.IsChecked == true ? KeyRemapService.ModAlt : 0) |
                (DownShift.IsChecked == true ? KeyRemapService.ModShift : 0) |
                (DownWindows.IsChecked == true ? KeyRemapService.ModWindows : 0);
            app.UpdateKeyMapping(config =>
            {
                if (VolumeDownTarget.SelectedIndex >= 0) config.VolumeDownKey = keyOptions[VolumeDownTarget.SelectedIndex].Code;
                config.VolumeDownModifiers = modifiers;
            });
        }
    }

    void ReadStats()
    {
        if (app.Stats is { } s) LiveStats.Text = $"{s.Cpu}      {s.Ram}      {s.Battery}";
    }

    void UpdateKeyMapHint()
    {
        KeyMapHint.Text = app.KeyMapping.Mask != 0 && !app.ChordDeviceConnected
            ? Lang.T("未连接到兼容的按键驱动。请检查 ShengKeys 2.3 或更高版本。", "No compatible button driver detected. Check for ShengKeys 2.3 or later.")
            : Lang.T("按住电源键再按音量键。启用映射时，单按电源键会在松开时生效。", "Hold Power, then press a volume key. With mappings active, Power alone acts on release.");
    }

    void Update()
    {
        UpdateKeyMapHint();
        ErrorText.Text = app.HardwareError ?? "";
        ErrorText.Visibility = ErrorText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (app.Device is not { } d) return;
        updating = true;
        area.Select(Array.IndexOf(HardwareBackend.AreaPresets, d.Area));
        Middle.SelectedIndex = d.Middle;
        Lower.SelectedIndex = d.Lower;
        HighResponse.IsOn = d.HighResponse;
        light.Select(Array.IndexOf(HardwareBackend.BacklightPresets, d.Backlight));
        posture.Select(d.Posture);
        bool oglFound = !string.IsNullOrEmpty(d.Graphics.AdapterKeyPath);
        ogl.Select(oglFound ? (d.Graphics.IsNativeFreedrenoActive ? 1 : 0) : -1);
        ogl.SetEnabled(0, oglFound && !app.OglBusy);
        ogl.SetEnabled(1, oglFound && d.Graphics.HasNativeFreedreno64 && !app.OglBusy);
        OglEngine.Opacity = app.OglBusy ? 0.6 : 1.0;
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
}
