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

internal sealed class ScrollBenchWindow : Window
{
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint hWnd);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint hWnd, out RECT r);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint dwFlags, int dx, int dy, int dwData, nuint dwExtraInfo);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

    readonly List<(double t, double dt)> frames = new();
    readonly Stopwatch sw = new();
    readonly string label;
    readonly Action done;
    readonly DispatcherTimer timer;
    double lastMs = -1;
    int ticks;

    internal ScrollBenchWindow(string mode, Action onDone)
    {
        label = mode;
        done = onDone;
        Title = "ScrollBench:" + mode;
        AppWindow.MoveAndResize(new RectInt32(120, 40, 1100, 820));
        var root = new Grid
        {
            RequestedTheme = ElementTheme.Light,
            Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 243, 243, 243)),
        };

        var inner = new HomePage();
        if (mode == "real-scrollview")
        {
            // Wrap HomePage's inner content (unwrap MainScroll) in ScrollView
            var oldSv = (ScrollViewer)inner.Content;
            var body = oldSv.Content;
            oldSv.Content = null;
            var sv = new ScrollView
            {
                HorizontalScrollMode = ScrollingScrollMode.Disabled,
                HorizontalScrollBarVisibility = ScrollingScrollBarVisibility.Hidden,
                VerticalScrollBarVisibility = ScrollingScrollBarVisibility.Auto,
                Content = (UIElement)body,
            };
            root.Children.Add(sv);
        }
        else
        {
            root.Children.Add(inner);
        }

        Content = root;
        Activate();
        nint hwnd = Native.Handle(this);
        SetForegroundWindow(hwnd);
        GetWindowRect(hwnd, out var rect);
        SetCursorPos((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);

        CompositionTarget.Rendering += OnRender;
        sw.Start();
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) =>
        {
            ticks++;
            if (ticks == 1)
            {
                SetForegroundWindow(hwnd);
                GetWindowRect(hwnd, out var r2);
                SetCursorPos((r2.Left + r2.Right) / 2, (r2.Top + r2.Bottom) / 2);
            }
            // Real mouse wheel input (uses DirectManipulation / smooth wheel animation just like a user!)
            if (ticks >= 5 && ticks < 85) mouse_event(0x0800, 0, 0, -180, 0);
            else if (ticks >= 85 && ticks < 165) mouse_event(0x0800, 0, 0, 180, 0);
            if (ticks >= 180)
            {
                timer.Stop();
                CompositionTarget.Rendering -= OnRender;
                WriteReport();
                Close();
                done?.Invoke();
            }
        };
        timer.Start();
    }

    void OnRender(object sender, object e)
    {
        double now = sw.Elapsed.TotalMilliseconds;
        if (lastMs >= 0) frames.Add((now, now - lastMs));
        lastMs = now;
    }

    void WriteReport()
    {
        // Skip first 5 warmup frames
        var sub = frames.Skip(5).ToArray();
        var d = sub.Select(x => x.dt).OrderBy(x => x).ToArray();
        string line;
        if (d.Length == 0) line = $"{label}: NO_FRAMES";
        else
        {
            double avg = d.Average();
            double p50 = d[d.Length / 2];
            double p95 = d[(int)(d.Length * 0.95)];
            double max = d[^1];
            string hitches = string.Join(",", sub.Where(x => x.dt > 14.0).Take(12).Select(x => $"{x.t:F0}:{x.dt:F1}"));
            line = $"{label,-16} frames={d.Length,3} fps={1000.0 / avg:F1} avg={avg:F2}ms p50={p50:F2}ms p95={p95:F2}ms max={max:F2}ms >10ms={d.Count(x => x > 10)} >16.7ms={d.Count(x => x > 16.7)} >30ms={d.Count(x => x > 30)} hitches=[{hitches}]";
        }
        File.AppendAllText(@"C:\Users\Public\scroll_bench.txt", line + "\r\n");
    }
}
