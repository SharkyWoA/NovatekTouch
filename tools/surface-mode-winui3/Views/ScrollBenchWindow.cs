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

        bool useMain = mode.StartsWith("main-", StringComparison.Ordinal);
        bool useScrollView = mode.Contains("sview", StringComparison.Ordinal);
        bool stripNav = mode.Contains("nonav", StringComparison.Ordinal);

        if (useMain)
        {
            var mw = new MainWindow();
            win = mw;
            mw.AppWindow.MoveAndResize(new RectInt32(0, 0, width, height));
            var root = (Grid)mw.Content;
            var nav = (NavigationView)root.FindName("Nav");
            if (stripNav)
            {
                root.Children.Remove(nav);
                var page = new HomePage();
                if (useScrollView)
                {
                    var sv = WrapInScrollView(page);
                    Grid.SetRow(sv, 1);
                    root.Children.Add(sv);
                    getOffset = () => sv.VerticalOffset;
                }
                else
                {
                    var oldSv = (ScrollViewer)page.Content;
                    Grid.SetRow(page, 1);
                    root.Children.Add(page);
                    getOffset = () => oldSv.VerticalOffset;
                }
            }
            else
            {
                mw.ShowPage(0);
                var body = (ContentControl)root.FindName("Body");
                var page = (HomePage)body.Content;
                if (useScrollView)
                {
                    var sv = WrapInScrollView(page);
                    body.Content = sv;
                    getOffset = () => sv.VerticalOffset;
                }
                else
                {
                    var oldSv = (ScrollViewer)page.Content;
                    getOffset = () => oldSv.VerticalOffset;
                }
            }
            mw.Activate();
        }
        else
        {
            var w = new Window { Title = "ScrollBench:" + mode };
            win = w;
            w.AppWindow.MoveAndResize(new RectInt32(0, 0, width, height));
            var root = new Grid
            {
                RequestedTheme = ElementTheme.Light,
                Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 243, 243, 243)),
            };
            var page = new HomePage();
            if (useScrollView)
            {
                var sv = WrapInScrollView(page);
                root.Children.Add(sv);
                getOffset = () => sv.VerticalOffset;
            }
            else
            {
                var oldSv = (ScrollViewer)page.Content;
                root.Children.Add(page);
                getOffset = () => oldSv.VerticalOffset;
            }
            w.Content = root;
            w.Activate();
        }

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

    static ScrollView WrapInScrollView(HomePage page)
    {
        var oldSv = (ScrollViewer)page.Content;
        var body = oldSv.Content;
        oldSv.Content = null;
        return new ScrollView
        {
            HorizontalScrollMode = ScrollingScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollingScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollingScrollBarVisibility.Auto,
            Content = (UIElement)body,
        };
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
            line = $"{label,-18} n={d.Length,3} moved={moved,3} maxStep={maxStep:F1} off=[{minOff:F0}..{maxOff:F0}] fps={1000.0 / avg:F1} avg={avg:F2}ms p50={p50:F2} p95={p95:F2} max={max:F2} >10={d.Count(x => x > 10)} >16.7={d.Count(x => x > 16.7)} app={appCpu:F1}% dwm={dwmCpu:F1}% hitches=[{hitches}]";
        }
        File.AppendAllText(@"C:\Users\Public\scroll_bench.txt", line + "\r\n");
    }
}
