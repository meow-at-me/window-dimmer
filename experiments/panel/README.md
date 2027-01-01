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

The native slider uses a 24 DIP interaction area, a 4 DIP track and a 14 DIP thumb. The 100% marker accounts for the thumb inset. WPF handles track clicks and thumb drags. Verify dragging from a bare track separately from dragging the thumb. The native panel uses no animations. Its settings controls remain allocated when hidden. The window list, titles and icon cache are cleared on hide. The existing `tests/Compare-Panels.ps1` still measures the separate recovery UI and includes the browser payload in that executable.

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
3. Open Settings. Change System, Light and Dark, select Off for each shortcut group, restore the defaults and toggle the indicator. Reopen and check persistence. Exercise sign-in only in a disposable profile.
4. Check narrow panels and long titles. Compare warning visibility, focus cues and accessible names in both themes. Verify reader announcements separately.

The existing measurement script locates the same top-level title, Slider control type, **Hide to tray** and **Quit Window Dimmer** buttons. For native settings use UI Automation `SelectionItemPattern.Select` on radio buttons such as `Themes_Dark`, `WheelKeys_None` and `PageKeys_CtrlAlt`. Use `TogglePattern.Toggle` for **Show brightness indicator** and **Launch at sign-in**. The web panel uses tabs and switches. Browser-only DOM tests do not exercise the native controls.

## Timing and memory

Leave a visible fixture open. Run `tests/Measure-Memory.ps1` unchanged for each build with `-File artifacts/<variant>/WindowDimmer.exe -Startup -Automate`. Alternate web, native, native, web and repeat. Run the same sequence without `-Startup` to collect tray, open, hidden at 3 and 50 seconds, and reopen measurements. Compare private working set and private commit separately over each process tree. Report executable bytes alongside the measurements.

The startup metric ends at the first visible enabled slider. Also time the first successful adjustment through composition, including 125%, and settings open and return. Record input loss, focus changes, visible jumps and capture errors separately. Any of these failures disqualifies a build regardless of resource savings. The harness alone cannot establish physical display latency or battery use.
