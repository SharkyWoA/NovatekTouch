using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ShengControlCenter;

// Scripted display/process fixtures for per-game display presets and AC/DC power refresh switching.
// Never changes the host display or launches real processes.
internal static class GameDisplayChecks
{
    sealed class FakeDisplay : IGameDisplayController
    {
        internal int Width = 3048, Height = 2032, RefreshRate = 144;
        internal bool? Stretch = false;
        internal bool OnAc = true;
        internal bool FailNextApply;
        internal int ApplyCalls;
        internal bool LastTemporary = true;
        internal readonly List<DisplayModeInfo> Modes = new()
        {
            new(3048, 2032, 144, 32), new(3048, 2032, 120, 32), new(3048, 2032, 60, 32),
            new(1920, 1280, 144, 32), new(1920, 1280, 120, 32), new(1920, 1280, 60, 32),
            new(1524, 1016, 144, 32), new(1524, 1016, 120, 32), new(1524, 1016, 60, 32),
        };

        public DisplaySnapshot GetCurrentDisplay() => new()
        {
            Width = Width,
            Height = Height,
            RefreshRate = RefreshRate,
            StretchEnabled = Stretch,
            CapturedAtUtc = "2026-12-22T00:00:00Z",
        };

        public List<DisplayModeInfo> EnumSupportedModes() => new(Modes);

        public DisplayApplyResult ApplyDisplay(int width, int height, int refreshRate, DisplayStretchPreset stretchMode, bool temporary)
        {
            ApplyCalls++;
            LastTemporary = temporary;
            if (FailNextApply)
            {
                FailNextApply = false;
                return new DisplayApplyResult { Success = false, Message = "simulated apply failure" };
            }
            int w = width > 0 ? width : Width;
            int h = height > 0 ? height : Height;
            var chosen = Win32GameDisplayController.SelectBestMode(Modes, w, h, refreshRate, RefreshRate, Width < Height);
            if (!chosen.HasValue)
                return new DisplayApplyResult { Success = false, Message = "unsupported mode" };

            Width = chosen.Value.Width;
            Height = chosen.Value.Height;
            RefreshRate = chosen.Value.RefreshRate;
            bool stretchChanged = false;
            if (stretchMode != DisplayStretchPreset.Unchanged && Stretch.HasValue)
            {
                bool want = stretchMode == DisplayStretchPreset.StretchFill;
                if (Stretch.Value != want)
                {
                    Stretch = want;
                    stretchChanged = true;
                }
            }
            return new DisplayApplyResult
            {
                Success = true,
                AppliedWidth = Width,
                AppliedHeight = Height,
                AppliedRefreshRate = RefreshRate,
                StretchChanged = stretchChanged,
                AppliedStretch = Stretch,
                Message = $"{Width}×{Height} @ {RefreshRate} Hz",
            };
        }

        public DisplayApplyResult RestoreSnapshot(DisplaySnapshot snapshot, bool restoreStretch, bool temporary)
        {
            var stretch = DisplayStretchPreset.Unchanged;
            if (restoreStretch && snapshot.StretchEnabled.HasValue)
                stretch = snapshot.StretchEnabled.Value ? DisplayStretchPreset.StretchFill : DisplayStretchPreset.KeepAspect;
            return ApplyDisplay(snapshot.Width, snapshot.Height, snapshot.RefreshRate, stretch, temporary);
        }

        public bool IsOnAcPower() => OnAc;
    }

    sealed class FakeProcesses : IGameProcessProvider
    {
        internal readonly List<GameRunningProcess> Running = new();
        internal int ForegroundPid;
        internal bool FailLaunch;
        internal int NextPid = 5000;
        internal string LastLaunchedTarget;

        public List<GameRunningProcess> GetRunningProcesses() => new(Running);
        public int GetForegroundProcessId() => ForegroundPid;

        public bool StartLaunchTarget(string target, string args, string workingDir, out int launchedPid, out string error)
        {
            LastLaunchedTarget = target;
            if (FailLaunch)
            {
                launchedPid = 0;
                error = "simulated launch failure";
                return false;
            }
            launchedPid = NextPid++;
            error = null;
            return true;
        }
    }

    internal static void Run(Action<bool, string> check)
    {
        string tmpDir = Directory.CreateTempSubdirectory("sheng-disp-check").FullName;
        try
        {
            string cfgPath = Path.Combine(tmpDir, "game_display.json");
            string recPath = Path.Combine(tmpDir, "display_recovery.json");

            // 1. Validation helpers & portrait mode selection
            check(GameDisplayConfig.IsValidRuleId("preset_01-abc"), "valid rule id");
            check(!GameDisplayConfig.IsValidRuleId(""), "reject empty rule id");
            check(!GameDisplayConfig.IsValidRuleId("bad id!"), "reject invalid chars in rule id");
            check(!GameDisplayConfig.IsValidRuleId(new string('a', 33)), "reject >32 char rule id");
            check(Win32GameProcessProvider.IsSafeLaunchTarget("steam://rungameid/12345", out bool isUri, out _, out _) && isUri, "allow safe steam URI");
            check(!Win32GameProcessProvider.IsSafeLaunchTarget("http://example.com", out _, out _, out _), "reject arbitrary http URI");
            check(!Win32GameProcessProvider.IsSafeLaunchTarget("cmd://evil", out _, out _, out _), "reject unknown URI scheme");
            check(!Win32GameProcessProvider.IsSafeLaunchTarget("--flag", out _, out _, out _), "reject leading dash path");

            var portraitModes = new List<DisplayModeInfo> { new(2032, 3048, 120, 32), new(1016, 1524, 60, 32) };
            var picked = Win32GameDisplayController.SelectBestMode(portraitModes, 1524, 1016, 60, 120, currentIsPortrait: true);
            check(picked.HasValue && picked.Value.Width == 1016 && picked.Value.Height == 1524 && picked.Value.RefreshRate == 60,
                "portrait-aware display mode selection");

            // 2. Config JSON atomic persistence + safe defaults (PowerRefresh OFF, empty rules)
            var defCfg = GameDisplayConfig.Load(cfgPath);
            check(!defCfg.PowerRefresh.Enabled && defCfg.Rules.Count == 0, "default opt-in power refresh and empty rules");
            defCfg.PowerRefresh.Enabled = true;
            defCfg.PowerRefresh.AcRefreshRate = 120;
            defCfg.PowerRefresh.BatteryRefreshRate = 60;
            defCfg.Rules.Add(new GameDisplayRule
            {
                Id = "sample_rule",
                Name = "Sample Game",
                ProcessName = "sample_game.exe, sample_alt.exe",
                LaunchTarget = "steam://rungameid/999999",
                Width = 1524,
                Height = 1016,
                RefreshRate = 60,
                StretchMode = DisplayStretchPreset.StretchFill,
                DelayBeforeLaunchMs = 0,
                WaitForProcessTimeoutSec = 30,
            });
            defCfg.SaveAtomic(cfgPath);
            var reloaded = GameDisplayConfig.Load(cfgPath);
            check(reloaded.PowerRefresh.Enabled && reloaded.PowerRefresh.AcRefreshRate == 120 &&
                  reloaded.Rules.Count == 1 && reloaded.Rules[0].Id == "sample_rule" &&
                  reloaded.Rules[0].GetNormalizedProcessNames().SequenceEqual(new[] { "sample_game", "sample_alt" }),
                  "config JSON round-trip and process name normalization");

            // 3. Auto-watch detect -> switch (temporary=true) -> power change deferred -> exit -> one-step restore to battery Hz
            var disp = new FakeDisplay { Width = 3048, Height = 2032, RefreshRate = 144, Stretch = false, OnAc = true };
            var procs = new FakeProcesses();
            var t0 = new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);
            var engine = new GameDisplayEngine(reloaded, disp, procs, cfgPath, recPath, _ => { });
            engine.Initialize(t0);
            check(disp.RefreshRate == 120 && disp.LastTemporary, "initial AC power refresh applied temporarily");

            // Game starts
            procs.Running.Add(new GameRunningProcess { Pid = 42, ExeName = "sample_game.exe", NormalizedName = "sample_game" });
            procs.ForegroundPid = 42;
            engine.Tick(t0.AddSeconds(1));
            check(engine.State == GameDisplayState.GameActive && disp.Width == 1524 && disp.Height == 1016 &&
                  disp.RefreshRate == 60 && disp.Stretch == true && disp.LastTemporary && File.Exists(recPath),
                  "auto-watch switches resolution, rate, temporary scaling, and persists recovery");

            // Unplug charger while game is running -> deferred (no display change during gameplay!)
            int callsBeforeUnplug = disp.ApplyCalls;
            disp.OnAc = false;
            engine.OnPowerStateChanged(false, t0.AddSeconds(5));
            check(disp.ApplyCalls == callsBeforeUnplug, "power refresh change deferred while game active");

            // Game exits -> waits RestoreDelayMs (800ms) -> restores 3048x2032, stretch=false, and directly applies battery 60Hz
            procs.Running.Clear();
            engine.Tick(t0.AddSeconds(10));
            check(engine.State == GameDisplayState.GameActive, "restore delay debounce respected");
            engine.Tick(t0.AddSeconds(11));
            check(engine.State == GameDisplayState.Idle && disp.Width == 3048 && disp.Height == 2032 &&
                  disp.RefreshRate == 60 && disp.Stretch == false && !File.Exists(recPath),
                  "game exit restores baseline + deferred battery refresh in one step and clears recovery");

            // Plug AC back while idle -> switches to 120Hz; duplicate AC event does not override manual change
            disp.OnAc = true;
            engine.OnPowerStateChanged(true, t0.AddSeconds(15));
            check(disp.RefreshRate == 120, "AC reconnect switches to 120Hz");
            disp.RefreshRate = 144; // simulate user manual override
            engine.OnPowerStateChanged(true, t0.AddSeconds(16));
            check(disp.RefreshRate == 144, "non-transition power broadcast preserves manual refresh rate");

            // 4. Pre-launch: switch -> launch -> process appears -> manual restore suppresses re-trigger until game exits
            var launchOk = engine.LaunchRulePreSwitch("sample_rule", t0.AddSeconds(20));
            check(launchOk.Success && engine.State == GameDisplayState.PreLaunchWaiting &&
                  disp.Width == 1524 && procs.LastLaunchedTarget == "steam://rungameid/999999",
                  "pre-launch switches display before starting target");
            procs.Running.Add(new GameRunningProcess { Pid = 99, ExeName = "sample_alt.exe", NormalizedName = "sample_alt" });
            engine.Tick(t0.AddSeconds(22));
            check(engine.State == GameDisplayState.GameActive, "pre-launch captures launched game process");

            var manualRes = engine.ManualRestoreDesktop(suppressRunningRules: true);
            check(manualRes.Success && engine.State == GameDisplayState.Idle && disp.Width == 3048 && disp.Stretch == false,
                  "manual restore returns desktop cleanly");
            engine.Tick(t0.AddSeconds(24));
            check(engine.State == GameDisplayState.Idle && disp.Width == 3048,
                  "anti-flap suppresses re-trigger while game is still running");

            // Once game exits and restarts, suppression clears
            procs.Running.Clear();
            engine.Tick(t0.AddSeconds(26));
            procs.Running.Add(new GameRunningProcess { Pid = 100, ExeName = "sample_game.exe", NormalizedName = "sample_game" });
            engine.Tick(t0.AddSeconds(27));
            check(engine.State == GameDisplayState.GameActive && disp.Width == 1524, "suppression clears after exit");

            // Shutdown restores desktop
            engine.Shutdown();
            check(engine.State == GameDisplayState.Idle && disp.Width == 3048 && !File.Exists(recPath),
                  "shutdown restores desktop cleanly");

            // 5. Pre-launch timeout and launch-failure immediate rollback
            procs.Running.Clear();
            procs.FailLaunch = true;
            var failLaunch = engine.LaunchRulePreSwitch("sample_rule", t0.AddSeconds(30));
            check(!failLaunch.Success && engine.State == GameDisplayState.Idle && disp.Width == 3048 && !File.Exists(recPath),
                  "failed pre-launch rolls back display immediately");
            procs.FailLaunch = false;

            var waitLaunch = engine.LaunchRulePreSwitch("sample_rule", t0.AddSeconds(35));
            check(waitLaunch.Success && engine.State == GameDisplayState.PreLaunchWaiting, "pre-launch waiting");
            engine.Tick(t0.AddSeconds(70));
            check(engine.State == GameDisplayState.Idle && disp.Width == 3048, "pre-launch timeout restores desktop");

            // 6. Crash recovery: orphan recovery file restores baseline on next startup
            disp.Width = 1524; disp.Height = 1016; disp.RefreshRate = 60; disp.Stretch = true;
            GameDisplayConfig.WriteJsonAtomic(recPath, new DisplayRecoveryState
            {
                Active = true,
                RuleId = "sample_rule",
                RuleName = "Sample Game",
                WatchProcessNames = "sample_game.exe",
                Baseline = new DisplaySnapshot { Width = 3048, Height = 2032, RefreshRate = 144, StretchEnabled = false },
                StretchWasModified = true,
                StartedAtUtc = t0.ToString("o"),
            });
            var recoveredEngine = new GameDisplayEngine(reloaded, disp, procs, cfgPath, recPath, _ => { });
            recoveredEngine.Initialize(t0.AddSeconds(80));
            check(recoveredEngine.State == GameDisplayState.Idle && disp.Width == 3048 && disp.Height == 2032 &&
                  disp.Stretch == false && !File.Exists(recPath),
                  "crash recovery restores orphaned baseline on startup");
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }
}
