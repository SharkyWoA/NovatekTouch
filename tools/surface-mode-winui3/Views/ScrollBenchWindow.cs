using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace ShengControlCenter;

internal sealed class ScrollBenchWindow : Window
{
    readonly List<double> deltas = new();
    readonly Stopwatch sw = new();
    readonly string label;
    readonly Action done;
    readonly DispatcherTimer timer;
    double lastMs = -1;
    int ticks;
    readonly object scroller;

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

        UIElement inner = BuildContent(mode);
        if (mode == "scrollview")
        {
            var sv = new ScrollView
            {
                HorizontalScrollMode = ScrollingScrollMode.Disabled,
                HorizontalScrollBarVisibility = ScrollingScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollingScrollBarVisibility.Auto,
                Content = inner,
            };
            scroller = sv;
            root.Children.Add(sv);
        }
        else
        {
            var sv = new ScrollViewer
            {
                HorizontalScrollMode = ScrollingScrollMode.Disabled,
                HorizontalScrollBarVisibility = ScrollingScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollingScrollBarVisibility.Auto,
                Content = inner,
            };
            scroller = sv;
            root.Children.Add(sv);
        }
        Content = root;
        Activate();
        CompositionTarget.Rendering += OnRender;
        sw.Start();
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) =>
        {
            ticks++;
            double t = ticks / 90.0;
            double off = (1.0 - Math.Cos(t * Math.PI * 2.0)) * 0.5 * 600.0;
            if (scroller is ScrollViewer sv) sv.ChangeView(null, off, null, true);
            else if (scroller is ScrollView s2) s2.ScrollTo(0, off, new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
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

    static UIElement BuildContent(string mode)
    {
        var stack = new StackPanel { MaxWidth = 1040, Spacing = 14, Padding = new Thickness(26, 20, 26, 36) };
        if (mode == "plain")
        {
            for (int i = 0; i < 40; i++)
                stack.Children.Add(new TextBlock { Text = $"Plain row #{i} — Xiaomi Pad 6S Pro Scroll Benchmark", FontSize = 18 });
            return stack;
        }
        for (int c = 0; c < 6; c++)
        {
            var cardStack = new StackPanel { Spacing = 10 };
            cardStack.Children.Add(new TextBlock { Text = $"Section {c}", FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            var row = new Grid { ColumnSpacing = 6 };
            for (int k = 0; k < 4; k++)
            {
                row.ColumnDefinitions.Add(new ColumnDefinition());
                var btn = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton
                {
                    Content = $"Option {k}",
                    MinHeight = 36,
                    CornerRadius = new CornerRadius(mode == "nocorner" ? 0 : 4),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    IsChecked = k == 0,
                };
                Grid.SetColumn(btn, k);
                row.Children.Add(btn);
            }
            cardStack.Children.Add(row);
            cardStack.Children.Add(new ToggleSwitch { OnContent = "Toggle", OffContent = "Toggle", IsOn = (c % 2 == 0) });
            var card = new Border
            {
                Background = new SolidColorBrush(Microsoft.UI.Colors.White),
                BorderBrush = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 224, 224, 224)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(mode == "nocorner" ? 0 : 8),
                Padding = new Thickness(20, 16, 20, 16),
                Child = cardStack,
            };
            if (mode == "cardcache") card.CacheMode = new BitmapCache();
            stack.Children.Add(card);
        }
        if (mode == "stackcache") stack.CacheMode = new BitmapCache();
        return stack;
    }

    void OnRender(object sender, object e)
    {
        double now = sw.Elapsed.TotalMilliseconds;
        if (lastMs >= 0) deltas.Add(now - lastMs);
        lastMs = now;
    }

    void WriteReport()
    {
        var d = deltas.Where(x => x > 0.1).OrderBy(x => x).ToArray();
        string line;
        if (d.Length == 0) line = $"{label}: NO_FRAMES";
        else
        {
            double avg = d.Average();
            double p50 = d[d.Length / 2];
            double p95 = d[(int)(d.Length * 0.95)];
            double max = d[^1];
            line = $"{label,-12} frames={d.Length,3} fps={1000.0 / avg:F1} avg={avg:F2}ms p50={p50:F2}ms p95={p95:F2}ms max={max:F2}ms >10ms={d.Count(x => x > 10)} >16.7ms={d.Count(x => x > 16.7)}";
        }
        File.AppendAllText(@"C:\Users\Public\scroll_bench.txt", line + "\r\n");
    }
}
