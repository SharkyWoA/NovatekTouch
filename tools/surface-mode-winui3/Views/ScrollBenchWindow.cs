using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace ShengControlCenter;

internal sealed class ScrollBenchRunner
{
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint hWnd);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint hWnd, out RECT r);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint dwFlags, int dx, int dy, int dwData, nuint dwExtraInfo);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

    readonly List<(double t, double dt, double off)> frames = new();
    readonly Stopwatch sw = new();
    readonly string label;
    readonly Action done;
    readonly DispatcherTimer timer;
    readonly Window win;
    readonly Func<double> getOffset;
    readonly Process selfProc = Process.GetCurrentProcess();
    readonly Process dwmProc;
    TimeSpan selfCpu0, dwmCpu0;
    double lastMs = -1, minOff = double.MaxValue, maxOff = double.MinValue;
    int ticks;

    // 100% visually rounded childless-Border templates (zero CornerRadius on content-bearing presenters!)
    static readonly ControlTemplate SibToggleTemplate = (ControlTemplate)XamlReader.Load(
        "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ToggleButton'>" +
        "<Grid x:Name='RootGrid' Background='Transparent'>" +
        "<Border x:Name='Bg' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='{TemplateBinding CornerRadius}' IsHitTestVisible='False'/>" +
        "<ContentPresenter x:Name='ContentPresenter' Content='{TemplateBinding Content}' ContentTemplate='{TemplateBinding ContentTemplate}' ContentTransitions='{TemplateBinding ContentTransitions}' Padding='{TemplateBinding Padding}' HorizontalContentAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalContentAlignment='{TemplateBinding VerticalContentAlignment}' AutomationProperties.AccessibilityView='Raw'/>" +
        "<VisualStateManager.VisualStateGroups><VisualStateGroup x:Name='CommonStates'>" +
        "<VisualState x:Name='Normal'/>" +
        "<VisualState x:Name='PointerOver'><VisualState.Setters>" +
        "<Setter Target='Bg.Background' Value='{ThemeResource ToggleButtonBackgroundPointerOver}'/>" +
        "<Setter Target='Bg.BorderBrush' Value='{ThemeResource ToggleButtonBorderBrushPointerOver}'/>" +
        "<Setter Target='ContentPresenter.Foreground' Value='{ThemeResource ToggleButtonForegroundPointerOver}'/>" +
        "</VisualState.Setters></VisualState>" +
        "<VisualState x:Name='Pressed'><VisualState.Setters>" +
        "<Setter Target='Bg.Background' Value='{ThemeResource ToggleButtonBackgroundPressed}'/>" +
        "<Setter Target='Bg.BorderBrush' Value='{ThemeResource ToggleButtonBorderBrushPressed}'/>" +
        "<Setter Target='ContentPresenter.Foreground' Value='{ThemeResource ToggleButtonForegroundPressed}'/>" +
        "</VisualState.Setters></VisualState>" +
        "<VisualState x:Name='Disabled'><VisualState.Setters>" +
        "<Setter Target='Bg.Background' Value='{ThemeResource ToggleButtonBackgroundDisabled}'/>" +
        "<Setter Target='Bg.BorderBrush' Value='{ThemeResource ToggleButtonBorderBrushDisabled}'/>" +
        "<Setter Target='ContentPresenter.Foreground' Value='{ThemeResource ToggleButtonForegroundDisabled}'/>" +
        "</VisualState.Setters></VisualState>" +
        "<VisualState x:Name='Checked'><VisualState.Setters>" +
        "<Setter Target='Bg.Background' Value='{ThemeResource ToggleButtonBackgroundChecked}'/>" +
        "<Setter Target='Bg.BorderBrush' Value='{ThemeResource ToggleButtonBorderBrushChecked}'/>" +
        "<Setter Target='ContentPresenter.Foreground' Value='{ThemeResource ToggleButtonForegroundChecked}'/>" +
        "</VisualState.Setters></VisualState>" +
        "<VisualState x:Name='CheckedPointerOver'><VisualState.Setters>" +
        "<Setter Target='Bg.Background' Value='{ThemeResource ToggleButtonBackgroundCheckedPointerOver}'/>" +
        "<Setter Target='Bg.BorderBrush' Value='{ThemeResource ToggleButtonBorderBrushCheckedPointerOver}'/>" +
        "<Setter Target='ContentPresenter.Foreground' Value='{ThemeResource ToggleButtonForegroundCheckedPointerOver}'/>" +
        "</VisualState.Setters></VisualState>" +
        "<VisualState x:Name='CheckedPressed'><VisualState.Setters>" +
        "<Setter Target='Bg.Background' Value='{ThemeResource ToggleButtonBackgroundCheckedPressed}'/>" +
        "<Setter Target='Bg.BorderBrush' Value='{ThemeResource ToggleButtonBorderBrushCheckedPressed}'/>" +
        "<Setter Target='ContentPresenter.Foreground' Value='{ThemeResource ToggleButtonForegroundCheckedPressed}'/>" +
        "</VisualState.Setters></VisualState>" +
        "<VisualState x:Name='CheckedDisabled'><VisualState.Setters>" +
        "<Setter Target='Bg.Background' Value='{ThemeResource ToggleButtonBackgroundCheckedDisabled}'/>" +
        "<Setter Target='Bg.BorderBrush' Value='{ThemeResource ToggleButtonBorderBrushCheckedDisabled}'/>" +
        "<Setter Target='ContentPresenter.Foreground' Value='{ThemeResource ToggleButtonForegroundCheckedDisabled}'/>" +
        "</VisualState.Setters></VisualState>" +
        "</VisualStateGroup></VisualStateManager.VisualStateGroups>" +
        "</Grid></ControlTemplate>");

    static readonly ControlTemplate SibButtonTemplate = (ControlTemplate)XamlReader.Load(
        "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'>" +
        "<Grid x:Name='RootGrid' Background='Transparent'>" +
        "<Border x:Name='Bg' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='{TemplateBinding CornerRadius}' IsHitTestVisible='False'/>" +
        "<ContentPresenter x:Name='ContentPresenter' Content='{TemplateBinding Content}' ContentTemplate='{TemplateBinding ContentTemplate}' ContentTransitions='{TemplateBinding ContentTransitions}' Padding='{TemplateBinding Padding}' HorizontalContentAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalContentAlignment='{TemplateBinding VerticalContentAlignment}' AutomationProperties.AccessibilityView='Raw'/>" +
        "<VisualStateManager.VisualStateGroups><VisualStateGroup x:Name='CommonStates'>" +
        "<VisualState x:Name='Normal'/>" +
        "<VisualState x:Name='PointerOver'><VisualState.Setters>" +
        "<Setter Target='Bg.Background' Value='{ThemeResource ButtonBackgroundPointerOver}'/>" +
        "<Setter Target='Bg.BorderBrush' Value='{ThemeResource ButtonBorderBrushPointerOver}'/>" +
        "<Setter Target='ContentPresenter.Foreground' Value='{ThemeResource ButtonForegroundPointerOver}'/>" +
        "</VisualState.Setters></VisualState>" +
        "<VisualState x:Name='Pressed'><VisualState.Setters>" +
        "<Setter Target='Bg.Background' Value='{ThemeResource ButtonBackgroundPressed}'/>" +
        "<Setter Target='Bg.BorderBrush' Value='{ThemeResource ButtonBorderBrushPressed}'/>" +
        "<Setter Target='ContentPresenter.Foreground' Value='{ThemeResource ButtonForegroundPressed}'/>" +
        "</VisualState.Setters></VisualState>" +
        "<VisualState x:Name='Disabled'><VisualState.Setters>" +
        "<Setter Target='Bg.Background' Value='{ThemeResource ButtonBackgroundDisabled}'/>" +
        "<Setter Target='Bg.BorderBrush' Value='{ThemeResource ButtonBorderBrushDisabled}'/>" +
        "<Setter Target='ContentPresenter.Foreground' Value='{ThemeResource ButtonForegroundDisabled}'/>" +
        "</VisualState.Setters></VisualState>" +
        "</VisualStateGroup></VisualStateManager.VisualStateGroups>" +
        "</Grid></ControlTemplate>");

    internal ScrollBenchRunner(string mode, int width, int height, Action onDone)
    {
        label = mode;
        done = onDone;
        var dwms = Process.GetProcessesByName("dwm");
        dwmProc = dwms.Length > 0 ? dwms[0] : null;

        var mw = new MainWindow();
        win = mw;
        mw.AppWindow.MoveAndResize(new RectInt32(0, 0, width, height));
        var root = (Grid)mw.Content;
        mw.ShowPage(0);
        var body = (ContentControl)root.FindName("Body");
        var page = (HomePage)body.Content;
        var oldSv = (ScrollViewer)page.Content;
        var content = (UIElement)oldSv.Content;
        oldSv.Content = null;

        var sp = content is Grid g && g.Children.Count > 0 ? g.Children[0] : content;
        bool sibCard = mode.StartsWith("scard") || mode.StartsWith("sboth") || mode.StartsWith("sall");
        bool sibBtn = mode.StartsWith("sbtn") || mode.StartsWith("sboth") || mode.StartsWith("sall");
        bool cacheCards = mode.StartsWith("sall");

        if (sibCard) ReplaceCardsWithSiblingBg(sp, cacheCards);
        if (sibBtn) ApplySiblingTemplates(sp);

        var sv = new ScrollView
        {
            HorizontalScrollMode = ScrollingScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollingScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollingScrollBarVisibility.Auto,
            Content = content,
        };
        body.Content = sv;
        getOffset = () => sv.VerticalOffset;
        mw.Activate();

        nint hwnd = Native.Handle(win);
        SetForegroundWindow(hwnd);
        GetWindowRect(hwnd, out var rect);
        SetCursorPos((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);

        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) =>
        {
            ticks++;
            if (ticks == 15)
            {
                SetForegroundWindow(hwnd);
                GetWindowRect(hwnd, out var r2);
                SetCursorPos((r2.Left + r2.Right) / 2, (r2.Top + r2.Bottom) / 2);
                selfProc.Refresh();
                selfCpu0 = selfProc.TotalProcessorTime;
                if (dwmProc != null) { dwmProc.Refresh(); dwmCpu0 = dwmProc.TotalProcessorTime; }
                sw.Start();
                CompositionTarget.Rendering += OnRender;
            }
            if (ticks >= 20 && ticks < 100) mouse_event(0x0800, 0, 0, -180, 0);
            else if (ticks >= 100 && ticks < 180) mouse_event(0x0800, 0, 0, 180, 0);
            if (ticks >= 195)
            {
                timer.Stop();
                CompositionTarget.Rendering -= OnRender;
                sw.Stop();
                WriteReport();
                win.Close();
                done?.Invoke();
            }
        };
        timer.Start();
    }

    static void ReplaceCardsWithSiblingBg(DependencyObject root, bool cache)
    {
        if (root is not StackPanel sp) return;
        for (int i = 0; i < sp.Children.Count; i++)
        {
            if (sp.Children[i] is not Border b) continue;
            var inner = b.Child;
            var bg = b.Background;
            var bb = b.BorderBrush;
            var bt = b.BorderThickness;
            var cr = b.CornerRadius;
            var pad = b.Padding;
            b.Child = null;
            var host = new Grid();
            host.Children.Add(new Border
            {
                Background = bg,
                BorderBrush = bb,
                BorderThickness = bt,
                CornerRadius = cr,
                IsHitTestVisible = false,
            });
            if (inner is FrameworkElement fe)
            {
                // Preserve original Padding + 1 DIP border inset
                fe.Margin = new Thickness(pad.Left + bt.Left, pad.Top + bt.Top, pad.Right + bt.Right, pad.Bottom + bt.Bottom);
                host.Children.Add(fe);
            }
            else if (inner != null) host.Children.Add(inner);
            if (cache) host.CacheMode = new BitmapCache();
            sp.Children[i] = host;
        }
    }

    static void ApplySiblingTemplates(DependencyObject root)
    {
        if (root is ToggleButton tb)
            tb.Template = SibToggleTemplate;
        else if (root is Button btn)
            btn.Template = SibButtonTemplate;
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++) ApplySiblingTemplates(VisualTreeHelper.GetChild(root, i));
    }

    void OnRender(object sender, object e)
    {
        double now = sw.Elapsed.TotalMilliseconds;
        double off = getOffset();
        if (off < minOff) minOff = off;
        if (off > maxOff) maxOff = off;
        if (lastMs >= 0) frames.Add((now, now - lastMs, off));
        lastMs = now;
    }

    void WriteReport()
    {
        double wallMs = Math.Max(1.0, sw.Elapsed.TotalMilliseconds);
        selfProc.Refresh();
        double appCpu = (selfProc.TotalProcessorTime - selfCpu0).TotalMilliseconds / wallMs * 100.0;
        double dwmCpu = -1;
        if (dwmProc != null)
        {
            dwmProc.Refresh();
            dwmCpu = (dwmProc.TotalProcessorTime - dwmCpu0).TotalMilliseconds / wallMs * 100.0;
        }
        var sub = frames.Skip(5).ToArray();
        var d = sub.Select(x => x.dt).OrderBy(x => x).ToArray();
        int moved = 0;
        double maxStep = 0;
        for (int i = 1; i < sub.Length; i++)
        {
            double delta = Math.Abs(sub[i].off - sub[i - 1].off);
            if (delta > 0.1) moved++;
            if (delta > maxStep) maxStep = delta;
        }
        string line;
        if (d.Length == 0) line = $"{label}: NO_FRAMES";
        else
        {
            double avg = d.Average();
            line = $"{label,-16} n={d.Length,3} moved={moved,3} maxStep={maxStep:F1} off=[{minOff:F0}..{maxOff:F0}] fps={1000.0 / avg:F1} app={appCpu:F1}% dwm={dwmCpu:F1}%";
        }
        File.AppendAllText(@"C:\Users\Public\scroll_bench.txt", line + "\r\n");
    }
}
