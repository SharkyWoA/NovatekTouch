using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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

        if (mode == "sv-plain")
        {
            var stack = new StackPanel { Spacing = 14, Padding = new Thickness(26, 20, 26, 36), MaxWidth = 1040 };
            for (int i = 0; i < 12; i++)
                stack.Children.Add(new TextBlock { Text = $"Static Section {i} - benchmark line to measure pure ScrollView DComp cost", Height = 140, FontSize = 20 });
            content = stack;
        }
        else if (mode == "sv-stackcache" && content is Grid g && g.Children.Count > 0 && g.Children[0] is StackPanel sp)
        {
            sp.CacheMode = new BitmapCache();
        }
        else if (mode == "sv-cardcache" && content is Grid g2 && g2.Children.Count > 0 && g2.Children[0] is StackPanel sp2)
        {
            foreach (var child in sp2.Children)
                if (child is Border b) b.CacheMode = new BitmapCache();
        }
        else if (mode == "sib-cards-border" || mode == "sib-cards-rect" || mode == "sib-both-border" || mode == "sib-both-2738" || mode == "sib-both-nosbar")
        {
            ReplaceCardsWithSiblingBg(spOrRoot(content), useRect: mode == "sib-cards-rect");
            ClearRadius(spOrRoot(content), true, true, true, true, onlyWithChild: true);
            if (mode == "sib-both-border" || mode == "sib-both-2738" || mode == "sib-both-nosbar")
                ApplySiblingButtonTemplates(spOrRoot(content));
        }
        else if (mode == "nr-all-3k" || mode == "nr-all-1369" || mode == "nr-all-2738")
        {
            ClearRadius(spOrRoot(content), true, true, true, true, onlyWithChild: false);
        }
        else if (mode == "nr-border-all")
        {
            ClearRadius(spOrRoot(content), true, false, false, false, onlyWithChild: false);
        }
        else if (mode == "nr-btn-only")
        {
            ClearRadius(spOrRoot(content), false, true, false, false, onlyWithChild: false);
        }
        else if (mode == "nr-combo-tog")
        {
            ClearRadius(spOrRoot(content), false, false, true, false, onlyWithChild: false);
        }
        else if (mode == "nr-keep-cards")
        {
            ClearRadius(spOrRoot(content), false, true, true, true, onlyWithChild: false);
        }
        else if (mode == "nr-toggleswitch")
        {
            ClearRadius(spOrRoot(content), false, false, false, true, onlyWithChild: false);
        }
        else if (mode == "sv-noradius" && content is Grid g3 && g3.Children.Count > 0 && g3.Children[0] is StackPanel sp3)
        {
            ClearRadius(sp3, true, true, true, true, onlyWithChild: false);
        }
        else if (mode == "sv-noborder" && content is Grid g4 && g4.Children.Count > 0 && g4.Children[0] is StackPanel sp4)
        {
            foreach (var child in sp4.Children)
                if (child is Border b) { b.BorderThickness = new Thickness(0); b.CornerRadius = new CornerRadius(0); }
        }
        else if (mode == "sv-noupdate")
        {
            // Also cache nothing, just hide vertical scrollbar to isolate scrollbar redraws
        }

        var sv = new ScrollView
        {
            HorizontalScrollMode = ScrollingScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollingScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = (mode == "sv-nosbar" || mode == "sib-both-nosbar") ? ScrollingScrollBarVisibility.Hidden : ScrollingScrollBarVisibility.Auto,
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

    static DependencyObject spOrRoot(UIElement content)
        => content is Grid g && g.Children.Count > 0 ? g.Children[0] : content;

    static void ReplaceCardsWithSiblingBg(DependencyObject root, bool useRect)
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
            if (useRect)
            {
                var rect = new Microsoft.UI.Xaml.Shapes.Rectangle
                {
                    RadiusX = cr.TopLeft,
                    RadiusY = cr.TopLeft,
                    Fill = bg,
                    Stroke = bb,
                    StrokeThickness = bt.Top,
                    IsHitTestVisible = false,
                };
                host.Children.Add(rect);
            }
            else
            {
                var bgBorder = new Border
                {
                    Background = bg,
                    BorderBrush = bb,
                    BorderThickness = bt,
                    CornerRadius = cr,
                    IsHitTestVisible = false,
                };
                host.Children.Add(bgBorder);
            }
            if (inner is FrameworkElement fe)
            {
                fe.Margin = pad;
                host.Children.Add(fe);
            }
            else if (inner != null)
            {
                host.Children.Add(inner);
            }
            sp.Children[i] = host;
        }
    }

    static readonly ControlTemplate SibButtonTemplate = (ControlTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(
        "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ButtonBase'>" +
        "<Grid Background='Transparent'>" +
        "<Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='4' IsHitTestVisible='False'/>" +
        "<ContentPresenter Content='{TemplateBinding Content}' ContentTemplate='{TemplateBinding ContentTemplate}' ContentTransitions='{TemplateBinding ContentTransitions}' Padding='{TemplateBinding Padding}' HorizontalContentAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalContentAlignment='{TemplateBinding VerticalContentAlignment}'/>" +
        "</Grid></ControlTemplate>");

    static void ApplySiblingButtonTemplates(DependencyObject root)
    {
        if (root is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase bb)
        {
            bb.CornerRadius = new CornerRadius(0);
            bb.Template = SibButtonTemplate;
        }
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++) ApplySiblingButtonTemplates(VisualTreeHelper.GetChild(root, i));
    }

    static void ClearRadius(DependencyObject root, bool borders, bool btns, bool combos, bool toggles, bool onlyWithChild)
    {
        if (root is Border b) { if (borders && (!onlyWithChild || b.Child != null)) b.CornerRadius = new CornerRadius(0); }
        else if (root is ComboBox cb) { if (combos) cb.CornerRadius = new CornerRadius(0); }
        else if (root is ToggleSwitch ts) { if (toggles) ts.CornerRadius = new CornerRadius(0); }
        else if (root is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase bb) { if (btns) bb.CornerRadius = new CornerRadius(0); }
        else if (root is Control c) { if (borders && btns && combos && toggles) c.CornerRadius = new CornerRadius(0); }
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++) ClearRadius(VisualTreeHelper.GetChild(root, i), borders, btns, combos, toggles, onlyWithChild);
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
            double p50 = d[d.Length / 2];
            double p95 = d[(int)(d.Length * 0.95)];
            double max = d[^1];
            string hitches = string.Join(",", sub.Where(x => x.dt > 14.0).Take(10).Select(x => $"{x.t:F0}:{x.dt:F1}"));
            line = $"{label,-16} n={d.Length,3} moved={moved,3} maxStep={maxStep:F1} off=[{minOff:F0}..{maxOff:F0}] fps={1000.0 / avg:F1} avg={avg:F2}ms p50={p50:F2} p95={p95:F2} max={max:F2} >10={d.Count(x => x > 10)} >16.7={d.Count(x => x > 16.7)} app={appCpu:F1}% dwm={dwmCpu:F1}% hitches=[{hitches}]";
        }
        File.AppendAllText(@"C:\Users\Public\scroll_bench.txt", line + "\r\n");
    }
}
