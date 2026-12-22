using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using ShengGraphicsCompat;
using Windows.Storage.Pickers;

namespace ShengControlCenter;

public sealed partial class GraphicsCompatPage : Page
{
    static readonly CompatMode[] Modes = [CompatMode.Auto, CompatMode.DxvkDx9, CompatMode.DxvkDx8, CompatMode.CncDdraw];
    readonly List<GameCompatEntry> games = CompatManager.LoadEntries();
    readonly App app = App.Instance;
    int[] powerRates = HardwareBackend.Rates;
    GameDisplayConfig displayConfig;
    GameDisplayStatus displayStatus;
    bool accelBusy;
    bool displayBusy;
    bool windowedOptUpdating;
    bool displayUiUpdating;

    public GraphicsCompatPage()
    {
        InitializeComponent();
        displayConfig = app.GameDisplay?.GetConfigSnapshot() ?? GameDisplayConfig.Load();
        WindowedGameOpt.Toggled += ToggleWindowedGameOpt;
        PowerRefreshToggle.Toggled += TogglePowerRefresh;
        AcRateBox.SelectionChanged += PowerRateChanged;
        BatteryRateBox.SelectionChanged += PowerRateChanged;
        AutoWatchToggle.Toggled += ToggleAutoWatch;
        app.DeviceChanged += UpdateDriver;
        app.SettingsChanged += ApplyLang;
        if (app.GameDisplay != null)
            app.GameDisplay.StateChanged += RefreshDisplayState;
        ApplyLang();
        UpdateWindowedGameOpt();
        RefreshDisplayState();
    }

    void SetDriverStatus(string text)
    {
        DriverStatus.Text = text ?? "";
        DriverStatus.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    void SetStatus(string text)
    {
        Status.Text = text ?? "";
        Status.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    void SetDisplayPresetStatus(string text)
    {
        DisplayPresetStatus.Text = text ?? "";
        DisplayPresetStatus.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    void ApplyLang()
    {
        PageTitle.Text = Lang.T("图形与加速", "Graphics");
        OglSection.Text = Lang.T("OpenGL 引擎", "OpenGL Engine");
        WindowedOptSection.Text = Lang.T("窗口化游戏优化", "Windowed Game Optimization");
        AutomationProperties.SetName(WindowedGameOpt, WindowedOptSection.Text);

        PowerRefreshSection.Text = Lang.T("插电 / 电池自动刷新率", "Power Refresh Rate");
        AutomationProperties.SetName(PowerRefreshToggle, PowerRefreshSection.Text);
        AcRateBox.Header = Lang.T("插电刷新率 (AC)", "Plugged In (AC)");
        BatteryRateBox.Header = Lang.T("电池刷新率 (DC)", "On Battery (DC)");

        DisplayPresetSection.Text = Lang.T("逐游戏显示预设", "Per-Game Display Presets");
        AutoWatchToggle.OnContent = AutoWatchToggle.OffContent = Lang.T("后台自动监听", "Auto Watch");
        AutomationProperties.SetName(AutoWatchToggle, Lang.T("后台自动监听", "Auto Watch"));
        AddPresetBtn.Content = Lang.T("添加预设", "Add Preset");
        ScanPresetBtn.Content = Lang.T("扫描运行中", "Scan Running");
        RestoreDesktopBtn.Content = Lang.T("立即还原桌面", "Restore Desktop");
        ActiveRestoreBtn.Content = Lang.T("还原桌面", "Restore");

        GameSection.Text = Lang.T("单游戏加速", "Per-Game Compatibility");
        ScanBtn.Content = Lang.T("扫描运行中", "Scan Running");
        BrowseBtn.Content = Lang.T("添加游戏", "Add Game");
        SyncBtn.Content = Lang.T("更新全部", "Update All");
        UpdateDriver();
        SyncDisplayControls();
        DrawDisplayRules();
        DrawGames();
    }

    static bool ReadWindowedGameOpt()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences");
            string val = key?.GetValue("DirectXUserGlobalSettings") as string ?? "";
            foreach (string part in val.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                if (part.Trim().Equals("SwapEffectUpgradeEnable=1", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch { }
        return false;
    }

    static void WriteWindowedGameOpt(bool enable)
    {
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences");
        string existing = key?.GetValue("DirectXUserGlobalSettings") as string ?? "";
        var parts = new List<string>();
        bool replaced = false;
        foreach (string raw in existing.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = raw.Trim();
            if (trimmed.StartsWith("SwapEffectUpgradeEnable=", StringComparison.OrdinalIgnoreCase))
            {
                parts.Add("SwapEffectUpgradeEnable=" + (enable ? "1" : "0"));
                replaced = true;
            }
            else if (trimmed.Length > 0)
            {
                parts.Add(trimmed);
            }
        }
        if (!replaced) parts.Add("SwapEffectUpgradeEnable=" + (enable ? "1" : "0"));
        key?.SetValue("DirectXUserGlobalSettings", string.Join(";", parts) + ";", RegistryValueKind.String);
    }

    void UpdateWindowedGameOpt()
    {
        windowedOptUpdating = true;
        WindowedGameOpt.IsOn = ReadWindowedGameOpt();
        windowedOptUpdating = false;
    }

    void ToggleWindowedGameOpt(object sender, RoutedEventArgs e)
    {
        if (windowedOptUpdating) return;
        try
        {
            WriteWindowedGameOpt(WindowedGameOpt.IsOn);
        }
        catch (Exception ex)
        {
            SetDriverStatus(Lang.T("设置失败 ", "Failed: ") + ex.Message);
            UpdateWindowedGameOpt();
        }
    }

    void UpdateDriver()
    {
        var state = app.Device?.Graphics ?? CompatManager.ReadOpenGlState();
        bool found = !string.IsNullOrEmpty(state.AdapterKeyPath);
        bool nativeActive = found && state.IsNativeFreedrenoActive;
        bool busy = app.OglBusy;
        Zink.IsEnabled = found && !busy;
        Freedreno.IsEnabled = found && state.HasNativeFreedreno64 && !busy;
        Drivers.IsHitTestVisible = !busy;
        Drivers.Opacity = busy ? 0.6 : 1.0;
        Zink.Content = (!nativeActive && found ? "✓ " : "") + "Zink";
        Freedreno.Content = (nativeActive ? "✓ " : "") + "Freedreno";
        Style accent = Application.Current.Resources["AccentButtonStyle"] as Style;
        Zink.Style = (!nativeActive && found) ? accent : null;
        Freedreno.Style = nativeActive ? accent : null;
        UpdateDisplayStatusLabels();
    }

    void UseZink(object sender, RoutedEventArgs e) => Switch(false);
    void UseNative(object sender, RoutedEventArgs e) => Switch(true);

    async void Switch(bool native)
    {
        if (app.OglBusy) return;
        SetDriverStatus(null);
        string error = await app.SwitchOpenGlEngine(native);
        SetDriverStatus(error);
    }

    // ---- Power Refresh Rate & Per-Game Display Presets ----

    async void RefreshDisplayState()
    {
        if (app.GameDisplay == null || app.Exiting) return;
        displayConfig = app.GameDisplay.GetConfigSnapshot();
        try
        {
            var status = await app.GameDisplay.GetStatusAsync();
            var modes = await app.GameDisplay.EnumSupportedModesAsync();
            var rates = new SortedSet<int>(HardwareBackend.Rates);
            foreach (var m in modes) if (m.RefreshRate > 0) rates.Add(m.RefreshRate);
            rates.Add(displayConfig.PowerRefresh.AcRefreshRate);
            rates.Add(displayConfig.PowerRefresh.BatteryRefreshRate);
            powerRates = rates.ToArray();
            displayStatus = status;
        }
        catch { }
        SyncDisplayControls();
        DrawDisplayRules();
    }

    void SyncDisplayControls()
    {
        displayUiUpdating = true;
        try
        {
            PowerRefreshToggle.IsOn = displayConfig.PowerRefresh.Enabled;
            string[] labels = powerRates.Select(r => $"{r} Hz").ToArray();
            AcRateBox.ItemsSource = labels;
            BatteryRateBox.ItemsSource = labels;
            AcRateBox.SelectedIndex = Array.IndexOf(powerRates, displayConfig.PowerRefresh.AcRefreshRate);
            BatteryRateBox.SelectedIndex = Array.IndexOf(powerRates, displayConfig.PowerRefresh.BatteryRefreshRate);
            AcRateBox.IsEnabled = displayConfig.PowerRefresh.Enabled;
            BatteryRateBox.IsEnabled = displayConfig.PowerRefresh.Enabled;
            AutoWatchToggle.IsOn = displayConfig.WatchEnabled;
            UpdateDisplayStatusLabels();
        }
        finally
        {
            displayUiUpdating = false;
        }
    }

    void UpdateDisplayStatusLabels()
    {
        string powerText = displayStatus != null
            ? (displayStatus.IsOnAcPower ? Lang.T("当前：插电 (AC)", "Power: Plugged In (AC)") : Lang.T("当前：电池 (DC)", "Power: On Battery (DC)"))
            : "";
        string deferHint = Lang.T(
            "使用临时切换不覆盖桌面默认配置；游戏显示预设生效期间自动延后，退出后一步切回目标刷新率",
            "Uses temporary display switch without overwriting saved desktop settings; deferred while a game preset is active");
        PowerRefreshHint.Text = string.IsNullOrEmpty(powerText) ? deferHint : $"{powerText}   |   {deferHint}";

        if (displayStatus?.CurrentDisplay is { Width: > 0 } cur)
        {
            DisplayLiveStatus.Text = Lang.T("当前显示：", "Current Display: ") + cur.FormatShort();
        }
        else if (app.Device is { Width: > 0 } dev)
        {
            string sc = dev.StretchFill ? Lang.T("拉伸铺满", "Stretch") : Lang.T("保持比例", "Aspect Fit");
            DisplayLiveStatus.Text = Lang.T("当前显示：", "Current Display: ") + $"{dev.Width}×{dev.Height} @ {dev.Rate} Hz ({sc})";
        }
        else
        {
            DisplayLiveStatus.Text = Lang.T(
                "按游戏自动切换临时分辨率、刷新率与硬件缩放，退出或异常关闭后无损还原",
                "Automatically switches temporary resolution, refresh rate and panel scaling per game, with lossless restore");
        }

        if (displayStatus != null && displayStatus.State != GameDisplayState.Idle)
        {
            string prefix = displayStatus.State == GameDisplayState.PreLaunchWaiting
                ? Lang.T("等待游戏进程：", "Waiting for process: ")
                : Lang.T("显示预设生效中：", "Active preset: ");
            string baseText = displayStatus.SavedBaseline != null
                ? Lang.T(" | 退出还原：", " | Restore: ") + displayStatus.SavedBaseline.FormatShort()
                : "";
            ActivePresetText.Text = $"{prefix}{displayStatus.ActiveRuleName} -> {displayStatus.ActiveTargetSummary}{baseText}";
            ActivePresetBanner.Visibility = Visibility.Visible;
        }
        else
        {
            ActivePresetBanner.Visibility = Visibility.Collapsed;
        }
    }

    async Task RunDisplay(Func<Task> action)
    {
        if (displayBusy) return;
        displayBusy = true;
        DisplayPresetPanel.IsHitTestVisible = false;
        DisplayPresetPanel.Opacity = 0.7;
        try { await action(); }
        catch (Exception ex) { SetDisplayPresetStatus(ex.Message); }
        finally
        {
            displayBusy = false;
            DisplayPresetPanel.IsHitTestVisible = true;
            DisplayPresetPanel.Opacity = 1.0;
        }
    }

    async void TogglePowerRefresh(object sender, RoutedEventArgs e)
    {
        if (displayUiUpdating || app.GameDisplay == null) return;
        var next = displayConfig.Clone();
        next.PowerRefresh.Enabled = PowerRefreshToggle.IsOn;
        await SaveDisplayConfigAsync(next, applyPowerIfChanged: true);
    }

    async void PowerRateChanged(object sender, SelectionChangedEventArgs e)
    {
        if (displayUiUpdating || app.GameDisplay == null) return;
        if (AcRateBox.SelectedIndex < 0 || BatteryRateBox.SelectedIndex < 0) return;
        int acHz = powerRates[AcRateBox.SelectedIndex];
        int batHz = powerRates[BatteryRateBox.SelectedIndex];
        if (acHz == displayConfig.PowerRefresh.AcRefreshRate && batHz == displayConfig.PowerRefresh.BatteryRefreshRate)
            return;
        var next = displayConfig.Clone();
        next.PowerRefresh.AcRefreshRate = acHz;
        next.PowerRefresh.BatteryRefreshRate = batHz;
        await SaveDisplayConfigAsync(next, applyPowerIfChanged: true);
    }

    async void ToggleAutoWatch(object sender, RoutedEventArgs e)
    {
        if (displayUiUpdating || app.GameDisplay == null) return;
        var next = displayConfig.Clone();
        next.WatchEnabled = AutoWatchToggle.IsOn;
        await SaveDisplayConfigAsync(next, applyPowerIfChanged: false);
    }

    async Task SaveDisplayConfigAsync(GameDisplayConfig next, bool applyPowerIfChanged)
    {
        if (app.GameDisplay == null) return;
        await app.GameDisplay.UpdateConfigAsync(next, applyPowerIfChanged);
        displayConfig = app.GameDisplay.GetConfigSnapshot();
        displayStatus = await app.GameDisplay.GetStatusAsync();
        SyncDisplayControls();
        DrawDisplayRules();
        if (!string.IsNullOrEmpty(displayStatus?.LastStatusMessage))
            SetDisplayPresetStatus(displayStatus.LastStatusMessage);
    }

    async void AddDisplayPreset(object sender, RoutedEventArgs e) => await RunDisplay(async () =>
    {
        await OpenDisplayPresetEditor(null, null);
    });

    async void ScanDisplayProcesses(object sender, RoutedEventArgs e) => await RunDisplay(async () =>
    {
        DisplayCandidates.Children.Clear();
        SetDisplayPresetStatus(null);
        if (app.GameDisplay == null) return;
        var list = await app.GameDisplay.ScanWindowedProcessesAsync();
        if (list.Count == 0)
        {
            SetDisplayPresetStatus(Lang.T("未找到可添加的运行中窗口", "No running windowed apps found"));
            return;
        }
        foreach (var item in list)
        {
            var info = new StackPanel { Spacing = 2 };
            info.Children.Add(new TextBlock { Text = $"{item.WindowTitle}    ({item.ExeName})", TextWrapping = TextWrapping.Wrap, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            if (!string.IsNullOrEmpty(item.FullPath))
                info.Children.Add(new TextBlock { Text = item.FullPath, FontSize = 12, Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"], TextWrapping = TextWrapping.Wrap });
            var btn = new Button
            {
                Content = info,
                MinHeight = 44,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            btn.Click += async (_, _) => await RunDisplay(async () =>
            {
                DisplayCandidates.Children.Clear();
                var draft = new GameDisplayRule
                {
                    Name = string.IsNullOrWhiteSpace(item.WindowTitle) ? Path.GetFileNameWithoutExtension(item.ExeName) : item.WindowTitle,
                    ProcessName = item.ExeName,
                    LaunchTarget = item.FullPath ?? "",
                };
                await OpenDisplayPresetEditor(null, draft);
            });
            DisplayCandidates.Children.Add(btn);
        }
    });

    async void RestoreDesktop(object sender, RoutedEventArgs e) => await RunDisplay(async () =>
    {
        if (app.GameDisplay == null) return;
        var res = await app.GameDisplay.ManualRestoreAsync(suppressRunningRules: true);
        displayStatus = await app.GameDisplay.GetStatusAsync();
        UpdateDisplayStatusLabels();
        SetDisplayPresetStatus(res.Message);
    });

    void DrawDisplayRules()
    {
        DisplayRules.Children.Clear();
        if (displayConfig.Rules.Count == 0)
        {
            DisplayRules.Children.Add(new TextBlock
            {
                Text = Lang.T(
                    "尚未添加游戏显示预设。点击「添加预设」或「扫描运行中」配置，也可在下方单游戏加速列表中一键配置。",
                    "No display presets yet. Use Add Preset, Scan Running, or click Display Preset on any game below."),
                FontSize = 13,
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }

        foreach (var rule in displayConfig.Rules)
        {
            var r = rule;
            var card = new Border
            {
                Padding = new Thickness(12, 10, 12, 10),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                Background = (Brush)Application.Current.Resources["CardBackgroundFillColorSecondaryBrush"],
            };
            var stack = new StackPanel { Spacing = 8 };

            var header = new Grid { ColumnSpacing = 10 };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titlePanel = new StackPanel { Spacing = 4 };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            titleRow.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(r.Name) ? r.ProcessName : r.Name,
                FontSize = 15,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            });
            titleRow.Children.Add(Badge(r.FormatTargetSummary()));
            if (r.HasLaunchTarget) titleRow.Children.Add(Badge(Lang.T("先切后启", "Pre-Launch")));
            titlePanel.Children.Add(titleRow);

            string detail = Lang.T("进程：", "Process: ") + r.ProcessName;
            if (r.HasLaunchTarget) detail += "   |   " + Lang.T("启动：", "Launch: ") + r.LaunchTarget;
            titlePanel.Children.Add(new TextBlock
            {
                Text = detail,
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
            });

            var enabledSwitch = new ToggleSwitch
            {
                IsOn = r.Enabled,
                MinWidth = 0,
                OnContent = "",
                OffContent = "",
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetName(enabledSwitch, Lang.T("启用预设 ", "Enable preset ") + r.Name);
            enabledSwitch.Toggled += async (_, _) => await RunDisplay(async () =>
            {
                var next = displayConfig.Clone();
                var target = next.Rules.FirstOrDefault(x => x.Id == r.Id);
                if (target == null || target.Enabled == enabledSwitch.IsOn) return;
                target.Enabled = enabledSwitch.IsOn;
                await SaveDisplayConfigAsync(next, applyPowerIfChanged: false);
            });

            Grid.SetColumn(titlePanel, 0);
            Grid.SetColumn(enabledSwitch, 1);
            header.Children.Add(titlePanel);
            header.Children.Add(enabledSwitch);
            stack.Children.Add(header);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            if (r.HasLaunchTarget)
            {
                var launchBtn = new Button
                {
                    Content = Lang.T("先切后启", "Launch"),
                    Style = Application.Current.Resources["AccentButtonStyle"] as Style,
                };
                launchBtn.Click += async (_, _) => await RunDisplay(async () =>
                {
                    if (app.GameDisplay == null) return;
                    var res = await app.GameDisplay.LaunchPresetAsync(r.Id);
                    displayStatus = await app.GameDisplay.GetStatusAsync();
                    UpdateDisplayStatusLabels();
                    SetDisplayPresetStatus(res.Message);
                });
                actions.Children.Add(launchBtn);

                var scBtn = new Button { Content = Lang.T("桌面快捷方式", "Shortcut") };
                scBtn.Click += async (_, _) => await RunDisplay(() =>
                {
                    string lnk = PresetShortcutHelper.CreateDesktopPreLaunchShortcut(r, Environment.ProcessPath, out string err);
                    SetDisplayPresetStatus(lnk != null
                        ? Lang.T("已创建桌面快捷方式：", "Shortcut created: ") + Path.GetFileName(lnk)
                        : err);
                    return Task.CompletedTask;
                });
                actions.Children.Add(scBtn);
            }

            var editBtn = new Button { Content = Lang.T("编辑", "Edit") };
            editBtn.Click += async (_, _) => await RunDisplay(async () => await OpenDisplayPresetEditor(r, null));
            actions.Children.Add(editBtn);

            var delBtn = new Button { Content = Lang.T("删除", "Delete") };
            delBtn.Click += async (_, _) => await RunDisplay(async () =>
            {
                var next = displayConfig.Clone();
                next.Rules.RemoveAll(x => x.Id == r.Id);
                await SaveDisplayConfigAsync(next, applyPowerIfChanged: false);
            });
            actions.Children.Add(delBtn);

            stack.Children.Add(actions);
            card.Child = stack;
            DisplayRules.Children.Add(card);
        }
    }

    async Task OpenDisplayPresetEditor(GameDisplayRule existing, GameDisplayRule prefill)
    {
        var draft = existing != null ? existing.Clone() : (prefill != null ? prefill.Clone() : new GameDisplayRule());
        var modes = app.GameDisplay != null ? await app.GameDisplay.EnumSupportedModesAsync() : new List<DisplayModeInfo>();

        var resOptions = new List<(int W, int H, string Label)>
        {
            (0, 0, Lang.T("保持当前分辨率", "Keep current resolution")),
        };
        void AddRes(int w, int h, string extra = null)
        {
            if (w <= 0 || h <= 0) return;
            int cw = Math.Max(w, h), ch = Math.Min(w, h);
            if (resOptions.Any(o => o.W == cw && o.H == ch)) return;
            resOptions.Add((cw, ch, extra != null ? $"{cw}×{ch} ({extra})" : $"{cw}×{ch}"));
        }
        AddRes(1524, 1016, "1/2");
        AddRes(1920, 1280);
        AddRes(1920, 1080);
        AddRes(2560, 1706);
        AddRes(3048, 2032, Lang.T("原生", "Native"));
        foreach (var m in modes) AddRes(m.Width, m.Height);
        if (draft.Width > 0 && draft.Height > 0) AddRes(draft.Width, draft.Height);

        var rateSet = new SortedSet<int>(HardwareBackend.Rates);
        foreach (var m in modes) if (m.RefreshRate > 0) rateSet.Add(m.RefreshRate);
        if (draft.RefreshRate > 0) rateSet.Add(draft.RefreshRate);
        var rateOptions = new List<(int Hz, string Label)> { (0, Lang.T("保持当前刷新率", "Keep current")) };
        foreach (int hz in rateSet) rateOptions.Add((hz, $"{hz} Hz"));

        var stretchOptions = new[]
        {
            (DisplayStretchPreset.Unchanged, GameDisplayRule.FormatStretchLabel(DisplayStretchPreset.Unchanged)),
            (DisplayStretchPreset.KeepAspect, GameDisplayRule.FormatStretchLabel(DisplayStretchPreset.KeepAspect)),
            (DisplayStretchPreset.StretchFill, GameDisplayRule.FormatStretchLabel(DisplayStretchPreset.StretchFill)),
        };

        var nameBox = new TextBox
        {
            Header = Lang.T("名称", "Name"),
            Text = draft.Name ?? "",
            PlaceholderText = Lang.T("显示名称（如 My Game）", "Display name"),
        };
        var procBox = new TextBox
        {
            Header = Lang.T("监听进程名（多个用逗号分隔）", "Process Name(s) (comma-separated)"),
            Text = draft.ProcessName ?? "",
            PlaceholderText = "game.exe",
        };
        var resBox = new ComboBox
        {
            Header = Lang.T("目标分辨率", "Target Resolution"),
            ItemsSource = resOptions.Select(o => o.Label).ToArray(),
            SelectedIndex = Math.Max(0, resOptions.FindIndex(o =>
                (draft.Width == 0 && o.W == 0) ||
                (o.W == Math.Max(draft.Width, draft.Height) && o.H == Math.Min(draft.Width, draft.Height)))),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var rateBox = new ComboBox
        {
            Header = Lang.T("目标刷新率", "Target Refresh Rate"),
            ItemsSource = rateOptions.Select(o => o.Label).ToArray(),
            SelectedIndex = Math.Max(0, rateOptions.FindIndex(o => o.Hz == draft.RefreshRate)),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var stretchBox = new ComboBox
        {
            Header = Lang.T("面板硬件缩放（非持久化）", "Panel Scaling (temporary)"),
            ItemsSource = stretchOptions.Select(o => o.Item2).ToArray(),
            SelectedIndex = Math.Max(0, Array.FindIndex(stretchOptions, o => o.Item1 == draft.StretchMode)),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        var targetRow = new Grid { ColumnSpacing = 8 };
        targetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        targetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var targetBox = new TextBox
        {
            Header = Lang.T("先切后启目标（可选，.exe 或 steam://rungameid/<ID>）", "Pre-Launch Target (optional, .exe or steam://rungameid/<ID>)"),
            Text = draft.LaunchTarget ?? "",
            PlaceholderText = @"C:\path\game.exe / steam://rungameid/12345",
        };
        var browseTargetBtn = new Button
        {
            Content = Lang.T("浏览", "Browse"),
            VerticalAlignment = VerticalAlignment.Bottom,
            MinHeight = 32,
        };
        bool picking = false;
        browseTargetBtn.Click += async (_, _) =>
        {
            if (picking) return;
            picking = true;
            try
            {
                var picker = new FileOpenPicker();
                WinRT.Interop.InitializeWithWindow.Initialize(picker, app.MainHandle);
                picker.FileTypeFilter.Add(".exe");
                var file = await picker.PickSingleFileAsync();
                if (file != null)
                {
                    targetBox.Text = file.Path;
                    if (string.IsNullOrWhiteSpace(procBox.Text))
                        procBox.Text = Path.GetFileName(file.Path);
                    if (string.IsNullOrWhiteSpace(nameBox.Text))
                        nameBox.Text = Path.GetFileNameWithoutExtension(file.Path);
                }
            }
            finally { picking = false; }
        };
        Grid.SetColumn(targetBox, 0);
        Grid.SetColumn(browseTargetBtn, 1);
        targetRow.Children.Add(targetBox);
        targetRow.Children.Add(browseTargetBtn);

        var argsBox = new TextBox
        {
            Header = Lang.T("启动参数（可选）", "Launch Arguments (optional)"),
            Text = draft.LaunchArgs ?? "",
        };

        var timingRow = new Grid { ColumnSpacing = 10 };
        timingRow.ColumnDefinitions.Add(new ColumnDefinition());
        timingRow.ColumnDefinitions.Add(new ColumnDefinition());
        var delayBox = new TextBox
        {
            Header = Lang.T("切屏后等待 (ms)", "Pre-Launch Delay (ms)"),
            Text = draft.DelayBeforeLaunchMs.ToString(CultureInfo.InvariantCulture),
        };
        var timeoutBox = new TextBox
        {
            Header = Lang.T("等待进程超时 (秒)", "Process Timeout (s)"),
            Text = draft.WaitForProcessTimeoutSec.ToString(CultureInfo.InvariantCulture),
        };
        Grid.SetColumn(delayBox, 0);
        Grid.SetColumn(timeoutBox, 1);
        timingRow.Children.Add(delayBox);
        timingRow.Children.Add(timeoutBox);

        var enabledCheck = new CheckBox
        {
            Content = Lang.T("启用后台自动监听", "Enable automatic background detection"),
            IsChecked = draft.Enabled,
        };
        var errText = new TextBlock
        {
            FontSize = 12,
            Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };

        var form = new StackPanel { Spacing = 10, MinWidth = 420 };
        form.Children.Add(nameBox);
        form.Children.Add(procBox);
        form.Children.Add(resBox);
        form.Children.Add(rateBox);
        form.Children.Add(stretchBox);
        form.Children.Add(targetRow);
        form.Children.Add(argsBox);
        form.Children.Add(timingRow);
        form.Children.Add(enabledCheck);
        form.Children.Add(errText);

        var scroll = new ScrollViewer
        {
            Content = form,
            MaxHeight = 520,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = existing != null ? Lang.T("编辑显示预设", "Edit Display Preset") : Lang.T("添加显示预设", "Add Display Preset"),
            Content = scroll,
            PrimaryButtonText = Lang.T("保存", "Save"),
            CloseButtonText = Lang.T("取消", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };

        dialog.PrimaryButtonClick += (_, args) =>
        {
            string target = (targetBox.Text ?? "").Trim();
            string proc = (procBox.Text ?? "").Trim();
            if (target.Length > 0)
            {
                if (!Win32GameProcessProvider.IsSafeLaunchTarget(target, out bool isUri, out string cleanTarget, out string targetErr))
                {
                    errText.Text = targetErr;
                    errText.Visibility = Visibility.Visible;
                    args.Cancel = true;
                    return;
                }
                target = cleanTarget;
                if (proc.Length == 0 && !isUri)
                {
                    try { proc = Path.GetFileName(cleanTarget); } catch { }
                }
            }

            if (string.IsNullOrWhiteSpace(proc))
            {
                errText.Text = Lang.T("请填写至少一个监听进程名（如 game.exe）", "Enter at least one process name (e.g. game.exe)");
                errText.Visibility = Visibility.Visible;
                args.Cancel = true;
                return;
            }
            if (!int.TryParse(delayBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int delayMs) ||
                delayMs < 0 || delayMs > 10000)
            {
                errText.Text = Lang.T("切屏后等待需在 0 到 10000 ms 之间", "Pre-launch delay must be 0 to 10000 ms");
                errText.Visibility = Visibility.Visible;
                args.Cancel = true;
                return;
            }
            if (!int.TryParse(timeoutBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int timeoutSec) ||
                timeoutSec < 10 || timeoutSec > 300)
            {
                errText.Text = Lang.T("等待进程超时需在 10 到 300 秒之间", "Process timeout must be 10 to 300 seconds");
                errText.Visibility = Visibility.Visible;
                args.Cancel = true;
                return;
            }

            var selRes = resOptions[Math.Max(0, resBox.SelectedIndex)];
            var selRate = rateOptions[Math.Max(0, rateBox.SelectedIndex)];
            var selStretch = stretchOptions[Math.Max(0, stretchBox.SelectedIndex)].Item1;

            draft.Name = string.IsNullOrWhiteSpace(nameBox.Text) ? proc : nameBox.Text.Trim();
            draft.ProcessName = proc;
            draft.Width = selRes.W;
            draft.Height = selRes.H;
            draft.RefreshRate = selRate.Hz;
            draft.StretchMode = selStretch;
            draft.LaunchTarget = target;
            draft.LaunchArgs = (argsBox.Text ?? "").Trim();
            draft.DelayBeforeLaunchMs = delayMs;
            draft.WaitForProcessTimeoutSec = timeoutSec;
            draft.Enabled = enabledCheck.IsChecked == true;
            errText.Visibility = Visibility.Collapsed;
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            var next = displayConfig.Clone();
            int idx = existing != null ? next.Rules.FindIndex(x => x.Id == existing.Id) : -1;
            if (idx >= 0) next.Rules[idx] = draft;
            else next.Rules.Add(draft);
            await SaveDisplayConfigAsync(next, applyPowerIfChanged: false);
        }
    }

    async Task<bool> Confirm(string title, string message, string yes)
    {
        var dialog = new ContentDialog { Title = title, Content = message, PrimaryButtonText = yes,
            CloseButtonText = Lang.T("取消", "Cancel"), XamlRoot = XamlRoot, RequestedTheme = ActualTheme };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    async Task Run(Func<Task> action)
    {
        if (accelBusy) return;
        accelBusy = true;
        Accelerator.IsHitTestVisible = false;
        Accelerator.Opacity = 0.7;
        try { await action(); }
        catch (Exception ex) { SetStatus(ex.Message); }
        finally
        {
            accelBusy = false;
            Accelerator.IsHitTestVisible = true;
            Accelerator.Opacity = 1.0;
        }
    }

    static Border Badge(string text, bool warning = false) => new()
    {
        Background = new SolidColorBrush(Windows.UI.Color.FromArgb(36, warning ? (byte)230 : (byte)26,
            warning ? (byte)132 : (byte)150, warning ? (byte)20 : (byte)220)),
        Padding = new Thickness(8, 3, 8, 3), CornerRadius = new CornerRadius(4),
        Child = new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap }
    };

    async void Scan(object sender, RoutedEventArgs e) => await Run(async () =>
    {
        Candidates.Children.Clear();
        SetStatus(null);
        var list = await Task.Run(CompatManager.ScanRunningProcesses);
        if (list.Count == 0) SetStatus(Lang.T("未找到运行中的游戏", "No running games found"));
        foreach (var item in list)
        {
            var info = new StackPanel { Spacing = 4 };
            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            header.Children.Add(Badge(item.LiveApi));
            header.Children.Add(new TextBlock { Text = item.ProcessName + "    " + item.Analysis.ArchLabel() });
            info.Children.Add(header);
            info.Children.Add(new TextBlock { Text = item.ExePath, TextWrapping = TextWrapping.Wrap });
            if (item.Analysis.HasAntiCheat) info.Children.Add(Badge(Lang.T("反作弊 ", "Anti-Cheat: ") + item.Analysis.AntiCheatName, true));
            var button = new Button { Content = info, MinHeight = 44, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left };
            button.Click += async (_, _) => await Run(() => Add(item.ExePath, !item.LoadedOldDxLive, item.LiveApi));
            Candidates.Children.Add(button);
        }
    });

    async void Browse(object sender, RoutedEventArgs e) => await Run(async () =>
    {
        var picker = new FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, app.MainHandle);
        picker.FileTypeFilter.Add(".exe");
        var file = await picker.PickSingleFileAsync();
        if (file != null) await Add(file.Path, true, null);
    });

    async Task Add(string file, bool automatic, string liveApi)
    {
        if (games.Exists(g => string.Equals(g.ExePath, file, StringComparison.OrdinalIgnoreCase)))
        {
            SetStatus(Lang.T("已在列表中", "Already added"));
            return;
        }
        var a = await Task.Run(() => PeAnalyzer.Analyze(file));
        if (a.Arch == PeArch.Arm64) { SetStatus(Lang.T("原生 ARM64 无需兼容层", "Native ARM64 needs no compatibility layer")); return; }
        if (a.Arch == PeArch.Unknown) { SetStatus(Lang.T("无法识别架构", "Unknown architecture")); return; }
        if (a.ImportsModernApi && !(a.ImportsD3d9 || a.ImportsD3d8 || a.ImportsDdraw) &&
            !await Confirm(a.ModernApiName, Lang.T("继续添加？", "Add anyway?"), Lang.T("添加", "Add"))) return;
        if (a.HasAntiCheat)
        {
            if (!await Confirm(Lang.T("反作弊", "Anti-Cheat"), a.AntiCheatName, Lang.T("仅添加", "Add Only"))) return;
            automatic = false;
        }
        var game = new GameCompatEntry { ExePath = file, DisplayName = Path.GetFileNameWithoutExtension(file),
            Arch = a.Arch, Mode = a.RecommendedMode(), DetectedApi = liveApi ?? a.ApiLabel(),
            HasAntiCheat = a.HasAntiCheat, AntiCheatName = a.AntiCheatName };
        games.Add(game);
        Candidates.Children.Clear();
        if (automatic) await Deploy(game);
        else SetStatus(null);
        Save();
    }

    async Task<bool> Deploy(GameCompatEntry game, bool batch = false)
    {
        var current = await Task.Run(() => PeAnalyzer.Analyze(game.ExePath));
        game.HasAntiCheat = current.HasAntiCheat || game.HasAntiCheat;
        if (current.HasAntiCheat) game.AntiCheatName = current.AntiCheatName;
        if (game.HasAntiCheat && (batch || !await Confirm(Lang.T("反作弊", "Anti-Cheat"),
            game.AntiCheatName, Lang.T("启用", "Enable")))) return false;
        var result = await Task.Run(() => (Ok: CompatManager.Deploy(game, out string msg), Message: msg));
        SetStatus(result.Ok ? null : result.Message);
        return result.Ok;
    }

    async void Sync(object sender, RoutedEventArgs e) => await Run(async () =>
    {
        int count = 0, skipped = 0;
        foreach (var g in games)
        {
            if (!g.Enabled) continue;
            if (await Deploy(g, true)) count++; else skipped++;
        }
        SetStatus(Lang.T($"已更新 {count}，跳过 {skipped}", $"Updated {count}, skipped {skipped}"));
        Save();
    });

    void Save()
    {
        CompatManager.SaveEntries(games);
        DrawGames();
    }

    void DrawGames()
    {
        Games.Children.Clear();
        foreach (var game in games)
        {
            var card = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 8) };
            card.Children.Add(new TextBlock { Text = $"{game.DisplayName}    {game.Arch}    {game.DetectedApi}",
                TextWrapping = TextWrapping.Wrap, FontSize = 16 });
            card.Children.Add(new TextBlock { Text = game.ExePath, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
            if (game.HasAntiCheat) card.Children.Add(Badge(Lang.T("反作弊 ", "Anti-Cheat: ") + game.AntiCheatName, true));
            var mode = new ComboBox { MinHeight = 40, HorizontalAlignment = HorizontalAlignment.Stretch,
                ItemsSource = new[] { Lang.T("自动", "Auto"), "DXVK DX9", "DXVK DX8", "cnc-ddraw DX7" },
                SelectedIndex = Array.IndexOf(Modes, game.Mode) };
            mode.SelectionChanged += async (_, _) => await Run(async () =>
            {
                if (mode.SelectedIndex < 0 || Modes[mode.SelectedIndex] == game.Mode) return;
                var old = game.Mode;
                game.Mode = Modes[mode.SelectedIndex];
                if (game.Enabled && !await Deploy(game)) game.Mode = old;
                Save();
            });
            card.Children.Add(mode);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            var toggle = new Button { Content = game.Enabled ? Lang.T("还原", "Restore") : Lang.T("启用", "Enable") };
            toggle.Click += async (_, _) => await Run(async () =>
            {
                if (game.Enabled) Restore(game);
                else await Deploy(game);
                Save();
            });
            var presetBtn = new Button { Content = Lang.T("显示预设", "Display Preset") };
            presetBtn.Click += async (_, _) => await RunDisplay(async () =>
            {
                string exeName = Path.GetFileName(game.ExePath ?? "") ?? "";
                string norm = GameDisplayRule.NormalizeProcessName(exeName);
                var existing = displayConfig.Rules.FirstOrDefault(r =>
                    r.GetNormalizedProcessNames().Contains(norm, StringComparer.OrdinalIgnoreCase));
                var prefill = existing == null
                    ? new GameDisplayRule { Name = game.DisplayName ?? Path.GetFileNameWithoutExtension(exeName), ProcessName = exeName, LaunchTarget = game.ExePath ?? "" }
                    : null;
                await OpenDisplayPresetEditor(existing, prefill);
            });
            var open = new Button { Content = Lang.T("目录", "Folder") };
            open.Click += async (_, _) => await Run(() =>
            {
                if (Directory.Exists(game.GameDir)) Process.Start(new ProcessStartInfo(game.GameDir) { UseShellExecute = true });
                return Task.CompletedTask;
            });
            var remove = new Button { Content = Lang.T("移除", "Remove") };
            remove.Click += async (_, _) => await Run(() =>
            {
                if (!game.Enabled || Restore(game)) games.Remove(game);
                Save();
                return Task.CompletedTask;
            });
            actions.Children.Add(toggle);
            actions.Children.Add(presetBtn);
            actions.Children.Add(open);
            actions.Children.Add(remove);
            card.Children.Add(actions);
            Games.Children.Add(card);
        }
    }

    bool Restore(GameCompatEntry game)
    {
        bool ok = CompatManager.Restore(game, out string message);
        SetStatus(ok ? null : message);
        return ok;
    }
}
