# Full native panel experiment

Build this project in a separate Windows VM. It links the same application entry point, tray, renderer, shortcuts, settings, window catalog, placement logic, icon and DPI manifest as `src`. Only the panel and its dependencies change. The WPF build has no WebView2 package, HTML bundle or browser startup path. Both builds share the app name, preferences and activation event. Run one at a time in a disposable user profile.

## What to compare

| Behavior | WebView2 | BasicPanel | This project |
| --- | --- | --- | --- |
| Per-window controls | 10–150% in steps of 5, reset, pause, reset all | Same range and actions | Same range and actions |
| Window list | App icons, titles, keyed rows | Text rows, rebuild on membership change | Native icons, titles, surviving rows retained |
| Preferences | Appearance, mouse, keyboard, indicator, sign-in | Inherits appearance, no settings page | Same five preferences, same save and reconfiguration calls |
| Keyboard | Escape returns from settings or hides the panel | Escape hides the panel | Escape returns or hides, focus returns to Settings if active |
| Feedback | Shortcut availability, warnings, footer hint | Warning and recovery message | Shortcut availability, live warning text and footer hint |
| Presentation | Geist, SVG icons, tabs and switches | Segoe UI, recovery controls | Segoe UI, system glyphs, radio groups and checkboxes |

The native slider uses a 24 DIP interaction area, a 4 DIP track and a 14 DIP thumb. The 100% marker accounts for the thumb inset. WPF handles track clicks and thumb drags. Verify dragging from a bare track separately from dragging the thumb. The native panel uses no animations. Its settings controls remain allocated when hidden. The window list, titles and icon cache are cleared on hide. In `tests/Compare-Panels.ps1`, `native-panel` is the recovery UI with the browser payload still bundled. `native-full` is this standalone project.

## Build on a disposable Windows runner

Use a clean checkout with the bundled UI already built. Run from the repository root with the same .NET SDK and publish flags for both variants.

```powershell
foreach ($pair in @(
    @{ Project = 'src'; Output = 'web' },
    @{ Project = 'experiments/panel'; Output = 'native-full' }
)) {
    dotnet publish $pair.Project -c Release -r win-x64 --self-contained true `
        '-p:PublishSingleFile=true' '-p:EnableCompressionInSingleFile=false' `
        '-p:PublishReadyToRun=true' '-p:PublishReadyToRunComposite=false' `
        '-p:IncludeNativeLibrariesForSelfExtract=true' '-p:DebugType=None' `
        '-p:DebugSymbols=false' -o "artifacts/$($pair.Output)"
    if ($LASTEXITCODE) { throw 'Publish failed' }
}
```

## Independent QA before ranking

Use the same two disposable editor windows, initial preferences and display scale. Keep the second editor focused with text selected. Check foreground ownership and the full sequence of directed characters across launch, hide and reopen. Only direct panel or tray interaction should activate the panel.

1. Find a visible enabled Slider by app and title. Set the first editor to 60% and the second to 125%. Check both levels, input routing and capture exclusion. Pause, resume, reset one percentage and reset all.
2. Check Tab, Shift+Tab, arrows, Home, End and Escape. Add or close another window during a drag. Check that the surviving row still controls its own target.
3. Open Settings. Change System, Light and Dark, select Off for each shortcut group, restore the defaults and toggle the indicator. Reopen and check persistence. Leave the actual startup shortcut untouched.
4. Check narrow panels and long titles. Compare warning visibility, focus cues and accessible names in both themes. Verify reader announcements separately.

The existing measurement script locates the same top-level title, Slider control type, **Hide to tray** and **Quit Window Dimmer** buttons. For native settings use UI Automation `SelectionItemPattern.Select` on radio buttons such as `Themes_Dark`, `WheelKeys_None` and `PageKeys_CtrlAlt`. Use `TogglePattern.Toggle` for **Show brightness indicator**. The web panel uses tabs and switches. Browser-only DOM tests do not exercise the native controls.

### Check switch persistence

The [.NET 10 WPF automation provider](https://github.com/dotnet/wpf/blob/release/10.0/src/Microsoft.DotNet.Wpf/src/PresentationFramework/System/Windows/Automation/Peers/ToggleButtonAutomationPeer.cs#L37-L43) calls `OnToggle` directly. [Mouse and keyboard clicks](https://github.com/dotnet/wpf/blob/release/10.0/src/Microsoft.DotNet.Wpf/src/PresentationFramework/System/Windows/Controls/Primitives/ToggleButton.cs#L221-L228) also call `OnToggle`. The panel saves from `Checked` and `Unchecked` so all three paths reach the same handler.

- On the hosted runner, `-CheckNative` assumes the indicator starts enabled. Use a fresh disposable profile for each run. After the toggle, verify dark theme, wheel off, Ctrl + Shift for keyboard and `ShowLevel = false` individually. Changing the checkbox by mouse or Space should also persist across reopening.
- The sign-in state comes from the startup shortcut. The guard in `SyncSwitches` suppresses writes while loading either checkbox and while restoring the observed sign-in state after a failure. Exercise failures with an in-memory stand-in for the shortcut reader and writer in a separate fixture. Expect zero writes on open and one attempted write for a rejected change, even when the checkbox returns to its original state.

## Timing and memory

Leave a visible fixture open. Run `tests/Measure-Memory.ps1` unchanged for each build with `-File artifacts/<variant>/WindowDimmer.exe -Startup -Automate`. Alternate web, native, native, web and repeat. Run the same sequence without `-Startup` to collect tray, open, hidden at 3 and 50 seconds, and reopen measurements. Compare private working set and private commit separately over each process tree. Report executable bytes alongside the measurements.

The startup metric ends at the first visible enabled slider. Also time the first successful adjustment through composition, including 125%, and settings open and return. Record input loss, focus changes, visible jumps and capture errors separately. Any of these failures disqualifies a build regardless of resource savings. The harness alone cannot establish physical display latency or battery use.

### Separate proposal for 45 seconds hidden

This proposal is outside the switch fix. Compare the current native build with one that releases its control tree after 45 seconds of continuous hiding.

1. Keep a small `DimmerPanel` window with the same handle. Move the panel XAML, named controls, control styles and binding sources into one detachable `UserControl`. The current window's generated fields would retain controls if only [Content](https://learn.microsoft.com/en-us/dotnet/api/system.windows.controls.contentcontrol.content?view=windowsdesktop-10.0) were cleared. Keep levels, warnings, preferences, shortcut registration and tray ownership outside the detachable view.
2. Clear titles, icons and rows immediately as before. Arm a one-shot [DispatcherTimer](https://learn.microsoft.com/en-us/dotnet/api/system.windows.threading.dispatchertimer?view=windowsdesktop-10.0) at background priority. Stop it on reopen, close and its first tick. Associate each hide with a generation. At the tick, require the same generation, a hidden window, at least 45 seconds elapsed and no shutdown underway. Record actual release time because a busy dispatcher may deliver the tick late.
3. Stop view timers, cancel pending view callbacks, clear the panel's saved logical focus if it references the view, and detach [subscriptions from longer-lived objects](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/optimizing-performance-object-behavior). Clear both `Content` and the view field. Leave the renderer, input and other windows alone. Allow normal collection. Even a [request for a background collection](https://learn.microsoft.com/en-us/dotnet/standard/garbage-collection/induced) may block. Avoid process-wide working set trimming.
4. Rebuild once before the next show. Read current values from the live controller and settings. Keep the existing non-activating launch behavior. Check a reopen at 44 seconds, another after release, and repeated cycles with an active 125% window. Confirm the restored level, settings and keyboard focus each time.

Compare private working set and commit at 3, 50 and 120 seconds, handle growth and the first adjustment after reopen. A weak reference to the discarded view in a diagnostic build can reveal retention after a natural collection. Shared framework caches may remain resident. The size of any saving is an open measurement.
