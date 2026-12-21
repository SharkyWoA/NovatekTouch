using System;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;

namespace ShengControlCenter;

public sealed partial class FpsHudWindow : Window
{
    readonly App app = App.Instance;
    readonly StringBuilder sysParts = new(64);
    uint? pointer;
    Point offset;
    readonly double createdScale;
    bool disposed;
    bool? lastDark;
    (int Width, int Height, bool Locked, int Opacity, int Diameter) previous;
    bool hasAppliedStyle;
    double lastZoom = -1;
    string lastApi = "", lastFps = "", lastLow = "", lastTimes = "", lastSys = "";
    bool lastShowFrameLine, lastShowApi, lastShowFps, lastShowLow, lastShowTimes, lastShowSys, lastShowGraph;
    double lastGraphHeight = -1, lastGraphMinW = -1, lastPanelWidth = -1;
    int lastHistoryLen = -1;
    double lastHistoryTail = double.NaN, lastHistoryHead = double.NaN, lastHistorySum = double.NaN;
    double cachedMeasureW, cachedMeasureH;

    public FpsHudWindow(double scale = 0)
    {
        createdScale = scale > 0 ? scale : Native.WorkArea(new PointInt32(0, 0)).Scale;
        InitializeComponent();
        Native.Floating(this, true);
        Native.AttachHudSubclass(Native.Handle(this), app.Config.Locked);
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
        Native.DetachHudSubclass(Native.Handle(this));
        Close();
    }

    internal static PointCollection Plot(double[] history, double width, double height)
    {
        var points = new PointCollection();
        if (history == null || history.Length == 0 || width <= 2 || height <= 2) return points;
        double span = width - 2;
        double scaleY = (height - 2) / 33.33;
        int offset = 48 - history.Length;
        for (int i = 0; i < history.Length; i++)
            points.Add(new Point(1 + (offset + i) * span / 47,
                height - 1 - Math.Clamp(history[i], 1, 33.33) * scaleY));
        return points;
    }

    static bool SetLabel(TextBlock block, bool show, string text, double fontSize,
        ref bool prevShow, ref string prevText, bool zoomChanged)
    {
        bool dirty = false;
        if (prevShow != show)
        {
            block.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            prevShow = show;
            dirty = true;
        }
        if (zoomChanged)
        {
            block.FontSize = fontSize;
            dirty = true;
        }
        if (show && prevText != text)
        {
            block.Text = text;
            prevText = text;
            dirty = true;
        }
        return dirty;
    }

    static int QuantizeUp(int value, int step) => ((value + step - 1) / step) * step;

    internal void UpdateHud()
    {
        if (disposed) return;
        var c = app.Config;
        var s = app.Stats;
        double zoom = c.Scale / 100d;
        bool zoomChanged = Math.Abs(zoom - lastZoom) > 0.001;
        if (zoomChanged) lastZoom = zoom;

        if (lastDark != c.IsDark)
        {
            Root.RequestedTheme = app.Theme;
            Native.ApplyWindowChrome(this, c.IsDark, noBorder: true);
            lastDark = c.IsDark;
        }

        bool layoutDirty = zoomChanged;
        bool showFrameLine = c.ShowApi || c.ShowFps || c.ShowFrameStats;
        if (lastShowFrameLine != showFrameLine)
        {
            FrameLine.Visibility = showFrameLine ? Visibility.Visible : Visibility.Collapsed;
            lastShowFrameLine = showFrameLine;
            layoutDirty = true;
        }

        layoutDirty |= SetLabel(Api, c.ShowApi, s?.Api ?? Lang.T("空闲", "IDLE"), 13 * zoom,
            ref lastShowApi, ref lastApi, zoomChanged);
        layoutDirty |= SetLabel(Fps, c.ShowFps, s?.Fps ?? "-- FPS", 16 * zoom,
            ref lastShowFps, ref lastFps, zoomChanged);
        layoutDirty |= SetLabel(Low, c.ShowFrameStats, s?.Low ?? Lang.T("低帧 --", "1% --"), 13 * zoom,
            ref lastShowLow, ref lastLow, zoomChanged);
        layoutDirty |= SetLabel(Times, c.ShowGpuCpuMs, s?.Times ?? "GPU --   CPU --", 13 * zoom,
            ref lastShowTimes, ref lastTimes, zoomChanged);

        sysParts.Clear();
        if (c.ShowCpu) sysParts.Append(s?.Cpu ?? "CPU --");
        if (c.ShowRam)
        {
            if (sysParts.Length > 0) sysParts.Append("    ");
            sysParts.Append(s?.Ram ?? Lang.T("内存 --", "RAM --"));
        }
        if (c.ShowPower)
        {
            if (sysParts.Length > 0) sysParts.Append("    ");
            sysParts.Append(s?.Battery ?? Lang.T("电池 --", "BAT --"));
        }
        bool showSys = sysParts.Length > 0;
        string sysText = showSys ? sysParts.ToString() : "";
        layoutDirty |= SetLabel(SystemLine, showSys, sysText, 13 * zoom,
            ref lastShowSys, ref lastSys, zoomChanged);

        double graphH = 28 * zoom;
        double graphMinW = 176 * zoom;
        if (lastShowGraph != c.ShowGraph)
        {
            Graph.Visibility = c.ShowGraph ? Visibility.Visible : Visibility.Collapsed;
            lastShowGraph = c.ShowGraph;
            layoutDirty = true;
        }
        if (Math.Abs(lastGraphHeight - graphH) > 0.1) { Graph.Height = graphH; lastGraphHeight = graphH; layoutDirty = true; }
        if (Math.Abs(lastGraphMinW - graphMinW) > 0.1) { Graph.MinWidth = graphMinW; lastGraphMinW = graphMinW; layoutDirty = true; }

        if (layoutDirty || cachedMeasureW <= 0)
        {
            Panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            cachedMeasureW = Panel.DesiredSize.Width;
            cachedMeasureH = Panel.DesiredSize.Height;
        }

        if (c.ShowGraph)
        {
            var hist = s?.History;
            int len = hist?.Length ?? 0;
            double head = len > 0 ? hist[0] : double.NaN;
            double tail = len > 0 ? hist[len - 1] : double.NaN;
            double sum = 0;
            for (int i = 0; i < len; i++) sum += hist[i];
            if (len != lastHistoryLen || head != lastHistoryHead || tail != lastHistoryTail ||
                Math.Abs(sum - lastHistorySum) > 0.01 || Math.Abs(cachedMeasureW - lastPanelWidth) > 0.5)
            {
                Trace.Points = Plot(hist, cachedMeasureW, graphH);
                lastHistoryLen = len;
                lastHistoryHead = head;
                lastHistoryTail = tail;
                lastHistorySum = sum;
                lastPanelWidth = cachedMeasureW;
            }
        }

        if (pointer != null && !c.Locked) return;
        if (c.Locked && pointer != null) Root.ReleasePointerCaptures();

        bool reset = c.PosX == -1 && c.PosY == -1;
        bool wasVisible = AppWindow.IsVisible;
        if (!layoutDirty && wasVisible && hasAppliedStyle &&
            previous.Locked == c.Locked && previous.Opacity == c.Opacity && !reset)
        {
            // Fast path: content text/graph changed within same layout bucket — zero HWND/DWM churn!
            return;
        }

        var (area, dpi) = Native.WorkArea(reset ? new PointInt32(0, 0) : new PointInt32(c.PosX, c.PosY));
        double width = Math.Max(84 * zoom, cachedMeasureW + 20 * zoom);
        double height = Math.Max(34 * zoom, cachedMeasureH + 10 * zoom);
        int rawW = (int)Math.Ceiling(width * dpi);
        int rawH = (int)Math.Ceiling(height * dpi);
        // Quantize upward in 24x8 px buckets so "99 FPS" -> "100 FPS" never resizes the HWND or resets SetWindowRgn.
        int w = QuantizeUp(rawW, 24);
        int h = QuantizeUp(rawH, 8);
        if (wasVisible && hasAppliedStyle && !zoomChanged &&
            rawW <= previous.Width && previous.Width - rawW <= 36 &&
            rawH <= previous.Height && previous.Height - rawH <= 12)
        {
            w = previous.Width;
            h = previous.Height;
        }
        int x = reset ? area.Left + (int)(12 * dpi) : c.PosX;
        int y = reset ? area.Top + (int)(12 * dpi) : c.PosY;
        var bounds = Clamp(x, y, w, h, area);
        var rect = new RectInt32(bounds.X, bounds.Y, w, h);
        int diameter = Math.Min(h, (int)(12 * dpi * zoom));

        if (!wasVisible)
        {
            // Apply position, extended styles (WS_EX_NOACTIVATE/TRANSPARENT), layered alpha, and region BEFORE showing!
            AppWindow.MoveAndResize(rect);
            ApplyStyle(w, h, c.Locked, c.Opacity, diameter, force: true);
            Native.ShowWindow(Native.Handle(this), Native.SW_SHOWNOACTIVATE);
            return;
        }
        if (AppWindow.Size.Width != w || AppWindow.Size.Height != h ||
            AppWindow.Position.X != rect.X || AppWindow.Position.Y != rect.Y)
            AppWindow.MoveAndResize(rect);
        ApplyStyle(w, h, c.Locked, c.Opacity, diameter, force: false);
    }

    void ApplyStyle(int w, int h, bool locked, int opacity, int diameter, bool force)
    {
        var style = (w, h, locked, opacity, diameter);
        if (!force && hasAppliedStyle && style == previous) return;
        bool updateRgn = force || !hasAppliedStyle || previous.Width != w || previous.Height != h || previous.Diameter != diameter;
        Native.HudStyle(Native.Handle(this), locked, opacity, w, h, diameter, updateRgn);
        previous = style;
        hasAppliedStyle = true;
    }

    static PointInt32 Clamp(int x, int y, int w, int h, Native.Rect area) =>
        new(Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - w)),
            Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - h)));

    void StartDrag(object sender, PointerRoutedEventArgs e)
    {
        if (pointer != null || app.Config.Locked || !Root.CapturePointer(e.Pointer)) return;
        pointer = e.Pointer.PointerId;
        offset = e.GetCurrentPoint(Root).Position;
        e.Handled = true;
    }

    void Drag(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerId != pointer || app.Config.Locked) return;
        Point p = e.GetCurrentPoint(Root).Position;
        double dpi = Root.XamlRoot.RasterizationScale;
        var pos = AppWindow.Position;
        int x = pos.X + (int)Math.Round((p.X - offset.X) * dpi);
        int y = pos.Y + (int)Math.Round((p.Y - offset.Y) * dpi);
        var area = Native.WorkArea(new PointInt32(x, y)).Area;
        AppWindow.Move(Clamp(x, y, AppWindow.Size.Width, AppWindow.Size.Height, area));
        e.Handled = true;
    }

    void EndDrag(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerId != pointer) return;
        pointer = null;
        Root.ReleasePointerCapture(e.Pointer);
        app.Config.PosX = AppWindow.Position.X;
        app.Config.PosY = AppWindow.Position.Y;
        app.Config.Save();
    }
}
