# Sheng Control Center

Unpackaged WinUI 3 frontend for Xiaomi Pad 6S Pro. The existing scheduled task and
WinForms executable remain unchanged. Exit the legacy tray application before
running this build. Both use the same session mutex and driver preferences.

## Windows build

Use the .NET 8 SDK and Windows build tools. From the repository root run

~~~powershell
dotnet run --project tools/surface-mode-winui3/Checks/BackendChecks.csproj -c Release
dotnet publish tools/surface-mode-winui3/ShengControlCenter.csproj -c Release -r win-arm64 -p:Platform=ARM64 -p:SelfContained=true -p:WindowsAppSDKSelfContained=true -p:WindowsPackageType=None -o out/ShengControlCenter-arm64
~~~

For an x64 development machine use -r win-x64 -p:Platform=x64 and a separate
output directory. Copy the entire publish directory. The app expects the existing
sheng drivers and utilities. PresentMon is read from
C:\WinSheng\tools\PresentMon.exe, game compatibility packs from
C:\WinSheng\compat, and pen pairing tools from C:\WinSheng\tools\pen.

## Launch

With no flags the app starts in the tray. Either mouse button opens quick settings.
Closing the main window leaves the tray running. Choose 退出程序 to exit.

The tray flashlight uses the separate ShengKeys feature collection on usage
page 0xFF58, usage 4. A missing collection disables the controls. Set brightness
from 1 to 16 (default 16) before switching on, or adjust it while lit. The preset
only lasts for this session. The percentage is a requested level. At 100%,
ShengKeys requests up to 400 mA for the first five seconds and 250 mA
thereafter, subject to PMIC protection. Hiding the panel leaves the light on. Quitting
requests switch-off. The driver times out after about six seconds without a
renewal and caps each session at five minutes. Waking the display or reopening
the panel never turns the light back on.

~~~powershell
$exe = '.\out\ShengControlCenter-arm64\ShengControlCenter.exe'
& $exe --show-page home --theme light
& $exe --show-page audio
& $exe --show-page graphics
& $exe --show-page fps --theme dark
& $exe --show-flyout
& $exe --show-hud
& $exe --launch-preset <preset-id>
~~~

UI requests are forwarded to the running instance. The legacy --eq and --gfx
options open the respective pages. `--launch-preset <preset-id>` forwards only
a validated preset ID to the running instance, switches temporary display
settings (`dwFlags = 0` and non-persistent panel scaling) before launching the
saved target, and restores the baseline on exit (or next startup after a crash).
Per-game display presets and AC/battery automatic refresh rate settings are
saved in `%APPDATA%\WinSheng\game_display.json` (crash recovery state in
`display_recovery.json`). Hardware commands run before the UI starts, including
`--display-preset-status`. The existing --perf command also accepts the spelling
`--perf-set`. Theme selection is saved in `%APPDATA%\WinSheng\ui_settings.ini`.
HUD settings use the existing per-user registry key. The `--show-hud` option
enables the saved HUD switch.

## Device verification

- Check --status, --perf status, --eq-status, and --gfx-status against the legacy utility. Wait for the WinExe process to exit when checking exit codes.
- Test the primary screen presets, rates and rotation on supported modes. Test projection with a connected monitor, then verify pen mapping and active area in external-only mode.
- Unplug and reconnect the keyboard. Check backlight restoration, posture enforcement, side buttons, high response and all three CPU caps.
- Check EQ bypass, mute, enhancement strength, restart persistence and APO import/export. Original presets keep their parametric filters. Moving a fixed-band slider converts the sampled static response into ten adjustable peak filters. The bass shortcut uses the cinema profile with virtual bass at level 10.
- Test the two OpenGL choices with saved work. Switching requests an adapter restart. Verify both registry locations and a freshly launched graphics application. Use a disposable game directory to verify deployment and restoration.
- Verify PresentMon access, HUD sizing, touch dragging, click-through, saved coordinates and tray deactivation on the tablet and external display. Check both themes and mixed DPI. The CI contract tests do not exercise live drivers.
