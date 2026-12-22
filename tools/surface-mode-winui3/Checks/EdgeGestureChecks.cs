using System;
using System.Collections.Generic;
using System.IO;
using ShengControlCenter;

internal static class EdgeGestureChecks
{
    sealed class FakeEdgeRegistryStore : IEdgeRegistryStore
    {
        public readonly Dictionary<string, uint> Values = new(StringComparer.OrdinalIgnoreCase);
        public string FailOnKeyName;

        static string Full(string subKey, string valueName) => $"{subKey}\\{valueName}";

        public bool TryReadDword(string subKey, string valueName, out uint? value, out int error)
        {
            error = 0;
            if (Values.TryGetValue(Full(subKey, valueName), out uint v))
            {
                value = v;
                return true;
            }
            value = null;
            return true;
        }

        public int WriteDword(string subKey, string valueName, uint? value)
        {
            string k = Full(subKey, valueName);
            if (FailOnKeyName != null && string.Equals(valueName, FailOnKeyName, StringComparison.OrdinalIgnoreCase))
                return 5; // ERROR_ACCESS_DENIED
            if (!value.HasValue)
                Values.Remove(k);
            else
                Values[k] = value.Value;
            return 0;
        }
    }

    internal static void Run(Action<bool, string> check)
    {
        TestConfigDefaultsAndRoundTrip(check);
        TestStripLayoutAndDpi(check);
        TestVerticalSlidersAndBoundaries(check);
        TestTopPullDown(check);
        TestInwardBackSwipeAndAxisLock(check);
        TestNovatekTouchAndPenHidDecoding(check);
        TestWindowsEdgeSwipeBackupRestoreAndRollback(check);
    }

    static void TestConfigDefaultsAndRoundTrip(Action<bool, string> check)
    {
        var def = new EdgeGestureConfig();
        def.EnsureDefaults();
        check(!def.Enabled, "edge gestures must be disabled by default");
        check(def.PauseInFullscreen && def.PauseOnPenProximity, "fullscreen and pen auto-pause default on");
        check(!def.DisableWinLeftEdge && !def.DisableWinRightEdge, "windows edge swipe toggles default off");

        string dir = Directory.CreateTempSubdirectory("sheng-edge-cfg").FullName;
        try
        {
            string path = Path.Combine(dir, "edge_gestures.json");
            var cfg = def.Clone();
            cfg.Enabled = true;
            cfg.StripWidthDip = 999;
            cfg.StripInsetDip = -5;
            cfg.TravelPercent = 10;
            cfg.BackDistanceDip = 500;
            cfg.Save(path);

            var loaded = EdgeGestureConfig.Load(path);
            check(loaded.Enabled, "loaded enabled");
            check(loaded.StripWidthDip == 32, "strip width clamped max");
            check(loaded.StripInsetDip == 0, "strip inset clamped min");
            check(loaded.TravelPercent == 25, "travel percent clamped min");
            check(loaded.BackDistanceDip == 96, "back distance clamped max");
        }
        finally { Directory.Delete(dir, true); }
    }

    static void TestStripLayoutAndDpi(Action<bool, string> check)
    {
        var cfg = new EdgeGestureConfig();
        cfg.EnsureDefaults();
        var s200 = new EdgeScreen(3048, 2032, 192, 0);
        var left = EdgeGestureMath.ComputeStripRect(s200, cfg, EdgeSide.Left);
        var right = EdgeGestureMath.ComputeStripRect(s200, cfg, EdgeSide.Right);
        var top = EdgeGestureMath.ComputeStripRect(s200, cfg, EdgeSide.Top);

        check(left.X == 0 && left.Width == 28 && left.Y == 203, "200% DPI left strip layout");
        check(right.X == 3048 - 28 && right.Width == 28 && right.Height == 2032 - 406, "200% DPI right strip layout");
        check(top.Y == 0 && top.X == 254 && top.Height == 36, "top strip starts at row 0 and avoids corners");
        check(EdgeGestureMath.HitTest(s200, cfg, 10, 500) == EdgeSide.Left, "hit left strip");
        check(EdgeGestureMath.HitTest(s200, cfg, 3040, 500) == EdgeSide.Right, "hit right strip");
        check(EdgeGestureMath.HitTest(s200, cfg, 1500, 5) == EdgeSide.Top, "hit top strip");
        check(EdgeGestureMath.HitTest(s200, cfg, 5, 5) == EdgeSide.None, "top-left corner excluded");
        check(EdgeGestureMath.HitTest(s200, cfg, 1500, 2025) == EdgeSide.None, "bottom edge excluded");
    }

    static void TestVerticalSlidersAndBoundaries(Action<bool, string> check)
    {
        var cfg = new EdgeGestureConfig { Enabled = true };
        cfg.EnsureDefaults();
        var screen = new EdgeScreen(3048, 2032, 192, 0);

        // Left edge vertical slide up => Brightness positive delta
        var st = EdgeGestureMath.BeginStroke(cfg, EdgeSide.Left, 1, 10, 1000, 100);
        // Inside 12 DIP (24 px) dead-zone => Ignore
        check(EdgeGestureMath.UpdateStroke(ref st, screen, cfg, 1, 10, 980, 140, out int d0) == EdgeAction.Ignore && d0 == 0,
            "dead zone ignored");
        // Cross dead-zone upward by 124 px (24 px dead zone consumed once -> 100 px net)
        check(EdgeGestureMath.UpdateStroke(ref st, screen, cfg, 1, 10, 876, 200, out int d1) == EdgeAction.Brightness && d1 > 0,
            "left slide up adjusts brightness up");
        int bri = EdgeGestureMath.ApplyFixedDelta(50000, d1, EdgeAction.Brightness);
        check(EdgeGestureMath.FixedToPercent(bri, EdgeAction.Brightness) > 50, "brightness rises cleanly");

        // Saturation at 1% then immediate reverse up responds without dead travel
        bri = EdgeGestureMath.ApplyFixedDelta(1000, -50000, EdgeAction.Brightness);
        check(bri == 1000 && EdgeGestureMath.FixedToPercent(bri, EdgeAction.Brightness) == 1, "brightness clamps to 1%");
        check(EdgeGestureMath.UpdateStroke(ref st, screen, cfg, 1, 10, 776, 260, out int d2) == EdgeAction.Brightness && d2 > 0,
            "immediate reverse responds");

        // Timeout > 800ms before moving cancels stroke
        var late = EdgeGestureMath.BeginStroke(cfg, EdgeSide.Right, 2, 3040, 1000, 100);
        check(EdgeGestureMath.UpdateStroke(ref late, screen, cfg, 2, 3040, 900, 950, out _) == EdgeAction.Ignore && !late.Live,
            "800ms pre-move timeout cancels");

        // Swap left/right + invert
        cfg.SwapLeftRight = true;
        cfg.InvertSlide = true;
        var sw = EdgeGestureMath.BeginStroke(cfg, EdgeSide.Left, 3, 10, 1000, 100);
        check(EdgeGestureMath.UpdateStroke(ref sw, screen, cfg, 3, 10, 800, 180, out int d3) == EdgeAction.Volume && d3 < 0,
            "swap and invert affect left slide");
    }

    static void TestTopPullDown(Action<bool, string> check)
    {
        var cfg = new EdgeGestureConfig { Enabled = true };
        cfg.EnsureDefaults();
        var screen = new EdgeScreen(3048, 2032, 192, 0);

        // Straight pull down >= 26 DIP (52 px at 200%) opens Control Center flyout
        var top = EdgeGestureMath.BeginStroke(cfg, EdgeSide.Top, 10, 1500, 2, 100);
        check(EdgeGestureMath.UpdateStroke(ref top, screen, cfg, 10, 1500, 30, 150, out _) == EdgeAction.Ignore && top.Live,
            "short top pull waits");
        check(EdgeGestureMath.UpdateStroke(ref top, screen, cfg, 10, 1505, 60, 220, out _) == EdgeAction.OpenFlyout && !top.Live,
            "top pull down opens flyout once");

        // Horizontal swipe along top edge cancels cleanly
        var horiz = EdgeGestureMath.BeginStroke(cfg, EdgeSide.Top, 11, 1500, 2, 100);
        check(EdgeGestureMath.UpdateStroke(ref horiz, screen, cfg, 11, 1600, 10, 150, out _) == EdgeAction.Ignore && !horiz.Live,
            "horizontal top swipe rejected");
    }

    static void TestInwardBackSwipeAndAxisLock(Action<bool, string> check)
    {
        var cfg = new EdgeGestureConfig { Enabled = true, BackEnabled = true, BackDistanceDip = 52 };
        cfg.EnsureDefaults();
        var screen = new EdgeScreen(3048, 2032, 192, 0);

        // Left edge inward swipe -> arms at 52 DIP (104 px) -> fires on release
        var stL = EdgeGestureMath.BeginStroke(cfg, EdgeSide.Left, 20, 4, 1000, 100);
        check(EdgeGestureMath.UpdateStroke(ref stL, screen, cfg, 20, 50, 1002, 150, out _) == EdgeAction.NavBack && !stL.Armed,
            "left inward locks into nav back");
        check(EdgeGestureMath.UpdateStroke(ref stL, screen, cfg, 20, 120, 1004, 210, out _) == EdgeAction.NavBack && stL.Armed,
            "left inward arms past threshold");
        check(EdgeGestureMath.CompleteBackStroke(ref stL), "left back fires on release");

        // Right edge inward swipe -> arm -> slide back toward edge -> cancels cleanly!
        var stR = EdgeGestureMath.BeginStroke(cfg, EdgeSide.Right, 21, 3044, 1000, 100);
        check(EdgeGestureMath.UpdateStroke(ref stR, screen, cfg, 21, 2900, 1000, 180, out _) == EdgeAction.NavBack && stR.Armed,
            "right inward arms");
        check(EdgeGestureMath.UpdateStroke(ref stR, screen, cfg, 21, 3030, 1000, 240, out _) == EdgeAction.NavBack && !stR.Armed,
            "retreating disarms back gesture");
        check(!EdgeGestureMath.CompleteBackStroke(ref stR), "disarmed back gesture does not fire");

        // Once locked into vertical slide, drifting inward does NOT convert to Back
        var vert = EdgeGestureMath.BeginStroke(cfg, EdgeSide.Left, 22, 8, 1000, 100);
        check(EdgeGestureMath.UpdateStroke(ref vert, screen, cfg, 22, 8, 900, 150, out _) == EdgeAction.Brightness,
            "vertical lock first");
        check(EdgeGestureMath.UpdateStroke(ref vert, screen, cfg, 22, 100, 900, 200, out _) == EdgeAction.Brightness,
            "vertical lock never switches to back");
    }

    static void TestNovatekTouchAndPenHidDecoding(Action<bool, string> check)
    {
        // Build valid 64-byte Report ID 0x01 frame at top-left logical (0, 0)
        byte[] report = new byte[64];
        report[0] = NovatekHidDecoder.TouchReportId;
        report[1] = 0x07; // Tip + InRange + Confidence
        report[2] = 5;    // ContactId
        // lx = 30479 (right edge in rot 0), ly = 0 (top edge in rot 0)
        report[3] = (byte)(NovatekHidDecoder.MaxLogicalX & 0xFF);
        report[4] = (byte)(NovatekHidDecoder.MaxLogicalX >> 8);
        report[5] = 0;
        report[6] = 0;
        report[63] = 1;

        var r0 = NovatekHidDecoder.DecodeTouchReport(report, new EdgeScreen(3048, 2032, 192, 0));
        check(r0.ContactCount == 1 && r0.ContactId == 5 && r0.X == 3047 && r0.Y == 0, "HID decode rot 0");

        var r1 = NovatekHidDecoder.DecodeTouchReport(report, new EdgeScreen(2032, 3048, 192, 1));
        check(r1.ContactCount == 1 && r1.X == 2031 && r1.Y == 3047, "HID decode rot 90");

        var r2 = NovatekHidDecoder.DecodeTouchReport(report, new EdgeScreen(3048, 2032, 192, 2));
        check(r2.ContactCount == 1 && r2.X == 0 && r2.Y == 2031, "HID decode rot 180");

        var r3 = NovatekHidDecoder.DecodeTouchReport(report, new EdgeScreen(2032, 3048, 192, 3));
        check(r3.ContactCount == 1 && r3.X == 0 && r3.Y == 0, "HID decode rot 270");

        // Reject invalid length / bad report ID / out-of-range coordinate
        check(NovatekHidDecoder.DecodeTouchReport(report.AsSpan(0, 63), new EdgeScreen(3048, 2032, 192, 0)).ContactCount == -1,
            "HID reject truncated frame");
        report[3] = 0xFF;
        report[4] = 0xFF;
        check(NovatekHidDecoder.DecodeTouchReport(report, new EdgeScreen(3048, 2032, 192, 0)).ContactCount == -1,
            "HID reject out-of-range X");

        // Focus Pen proximity Report ID 0x0A
        byte[] pen = { NovatekHidDecoder.PenReportId, 0x02, 0, 0, 0, 0, 0, 0 }; // InRange=1, Tip=0
        check(NovatekHidDecoder.TryDecodePenProximity(pen, out bool active1) && active1, "pen hover in-range detected");
        pen[1] = 0x00;
        check(NovatekHidDecoder.TryDecodePenProximity(pen, out bool active0) && !active0, "pen out-of-range detected");
        pen[0] = 0x01;
        check(!NovatekHidDecoder.TryDecodePenProximity(pen, out _), "non-pen report ignored");
    }

    static void TestWindowsEdgeSwipeBackupRestoreAndRollback(Action<bool, string> check)
    {
        var store = new FakeEdgeRegistryStore();
        // Initial state: Left_Edgy_Enabled = 1, Right_Edgy_Enabled absent, EnableC2DEdgyGesture = 1
        store.Values[$"{WindowsEdgeSwipeManager.WispTouchKey}\\Left_Edgy_Enabled"] = 1u;
        store.Values[$"{WindowsEdgeSwipeManager.CurrentTouchKey}\\EnableC2DEdgyGesture"] = 1u;
        var mgr = new WindowsEdgeSwipeManager(store);

        check(mgr.Apply(disableLeft: true, disableRight: true, out bool changed1) == 0 && changed1,
            "disable both Windows edge swipes");
        check(store.Values[$"{WindowsEdgeSwipeManager.WispTouchKey}\\Left_Edgy_Enabled"] == 0u, "left written 0");
        check(store.Values[$"{WindowsEdgeSwipeManager.WispTouchKey}\\Right_Edgy_Enabled"] == 0u, "right written 0");
        check(store.Values[$"{WindowsEdgeSwipeManager.CurrentTouchKey}\\EnableC2DEdgyGesture"] == 0u, "c2d written 0");
        check(mgr.TryQueryManagedState(out bool lm, out bool rm) && lm && rm, "managed markers recorded");

        // Simulate external user re-enabling Left_Edgy_Enabled = 1 before we uncheck: restore must respect external change
        store.Values[$"{WindowsEdgeSwipeManager.WispTouchKey}\\Left_Edgy_Enabled"] = 1u;
        check(mgr.Apply(disableLeft: false, disableRight: false, out bool changed2) == 0 && changed2,
            "restore both Windows edge swipes");
        check(store.Values[$"{WindowsEdgeSwipeManager.WispTouchKey}\\Left_Edgy_Enabled"] == 1u, "left stays 1");
        check(!store.Values.ContainsKey($"{WindowsEdgeSwipeManager.WispTouchKey}\\Right_Edgy_Enabled"),
            "previously absent right key deleted on restore");
        check(store.Values[$"{WindowsEdgeSwipeManager.CurrentTouchKey}\\EnableC2DEdgyGesture"] == 1u,
            "c2d restored to 1");
        check(mgr.TryQueryManagedState(out lm, out rm) && !lm && !rm, "backup markers cleaned");

        // Simulated write failure rolls back prior partial writes cleanly
        store.FailOnKeyName = "EnableC2DEdgyGesture";
        check(mgr.Apply(disableLeft: false, disableRight: true, out bool changed3) != 0 && !changed3,
            "simulated write failure returns error");
        check(!store.Values.ContainsKey($"{WindowsEdgeSwipeManager.WispTouchKey}\\Right_Edgy_Enabled"),
            "rollback deletes partially written right key");
        check(mgr.TryQueryManagedState(out lm, out rm) && !lm && !rm,
            "rollback deletes partially written backup marker");
    }
}
