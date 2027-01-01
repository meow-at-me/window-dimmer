# Restore and input experiments

These tests run on disposable Windows desktops. The production executable never records a screen or disables capture exclusion for a timing test. The synthetic test windows, counters and test-only controller live in the test project.

**Release decision — hold.** The new path moves the layer into place faster. A changing window can still show part of the previous image at 125%. The latest published release has a related problem. For a meeting, use a test call and check what the other participant actually sees. If anything looks off, reset affected windows to **100%** and turn off the indicator before sharing.

## What changed in the candidate

- A hidden layer gets a chance to follow its target immediately on a restore, show, foreground or location event. The normal queue still handles stacking changes and the 260 ms recovery check remains in place.
- Minimizing stops the brightening timer. An unchanged source rectangle can resume without resizing the magnifier or binding the source again. Resetting a window still clears its source.
- A tray launch defers the full panel. The native indicator reuses fonts and its current drawing surface, then releases the bitmap on hide. The panel sends only changed slider levels to WebView2.
- New profiles start with **Ctrl + Shift** for the wheel. Saved shortcuts survive an upgrade.

## What changed on screen

The [matched comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53088504326) built both versions on one runner. The table reports medians. Each restore timing has 50 trials. Each color test has 30. The first brightening is one observation per build and varies considerably across machines.

| Test | 0.1.2 | Experimental |
| --- | ---: | ---: |
| 125% visible to aligned | 46.02 ms | 1.76 ms |
| 125% restore request through DWM | 77.71 ms | 31.46 ms |
| 125% first mismatch, unchanged content | 30/30 | 0/30 |
| 125% first mismatch, changed content | 30/30 | 2/30 |
| 50% first mismatch, both series combined | 0/60 | 0/60 |
| First brightening through DWM | 157.21 ms | 110.36 ms |
| Repeated brightening through DWM, 11 trials | 80.70 ms | 81.08 ms |

The slowest correction after an identifiable wrong color took 74.89 ms in this run. In an [earlier two-gray test](https://github.com/meow-at-me/window-dimmer/actions/runs/53086777121) the candidate showed a mixed color in 11 of 30 changed-content restores. A common example was 144 instead of 160 after the source changed from 96 to 128. This matches mixing the new gray with the previous brightened image. The error rate varies by run. The second test uses a different sequence of grays, so these fractions cannot establish a trend.

The [stage trace](https://github.com/meow-at-me/window-dimmer/actions/runs/53088933293) shows where time goes. In the warmed trials, resizing the native child took about 17–19 ms. Binding a source took another 31–48 ms. Setting opacity, verifying protection and moving the host were usually under 2 ms combined. A first paint can add further delay after the layer is positioned.

## Which renderer to keep testing

The [forward and reverse trials](https://github.com/meow-at-me/window-dimmer/actions/runs/53088697139) ran on one Windows Server 2025 virtual desktop. Each row covers two passes, with 30 unchanged and 30 changed restores at 125% per pass. The two times in the last column are 95th percentiles for the protected request through DWM, with 50 restores per pass. Every row failed a release requirement.

| Path | Original color first | Other wrong color first | Restore p95, forward / reverse |
| --- | ---: | ---: | ---: |
| Candidate, retain source on minimize | 6/120 | 24/120 | 47.77 / 47.81 ms |
| Detach, reconnect and temporarily shorten the timer | 120/120 | 0/120 | 95.49 / 79.81 ms |
| Cloak, refresh synchronously and reveal | 120/120 | 0/120 | 125.62 / 126.57 ms |
| Request three early repaints | 3/120 | 1/120 | 157.20 / 172.30 ms |
| DWM thumbnail with a color effect | Failed calibration | Gray 96, expected 160 | Excluded |

Three early repaints reduced the number of wrong samples. The same test recorded longer waits in its slowest trials. The original timing loop processes queued Windows messages before checking placement and again before waiting for DWM. Its times can include work beyond the first visible frame. One early original color also appeared at **50%** in the candidate's changed-content series. The DWM thumbnail looked fast according to placement alone and failed the actual color test. It is unsuitable for brightening. None of these experimental renderers ships in the app. The [earlier two-gray comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53088274304) reached the same conclusion for detaching, cloaking and thumbnails.

## Input and focus

The [input order test](https://github.com/meow-at-me/window-dimmer/actions/runs/53089352511) ran the packaged executable and a separate editor. Pressing Shift first, then Alt, scrolling and releasing Alt first led the editor into its system menu. The same sequence opened the menu with the wheel feature off. The editor stopped accepting the test text until the watchdog ended the trial. This explains one reproducible interruption. It does not identify every cause of typing lag in another application.

If you have this problem, select **Settings → Mouse wheel → Ctrl + Shift** or **Off**. Avoid pressing Shift followed by Alt, even with the feature off. The keyboard shortcuts and sliders work independently. The input suite uses generated letters and digits on isolated GitHub-hosted runners only.

In the [controlled repeat](https://github.com/meow-at-me/window-dimmer/actions/runs/53090083349), both Ctrl/Shift orders preserved focus and all 1,116 characters during 18 keyboard and wheel changes. During another 20 background restores per order, 80 more characters arrived in order in each editor. Maximum time from injection to the editor's change notification was 5.53 ms with Ctrl first and 3.10 ms with Shift first. The maximum wheel-to-native-level times in those phases were 47.66 and 77.26 ms. Neither metric includes physical display refresh. The wheel-off control passed the wheel through without displaying an indicator.

An [earlier repeat](https://github.com/meow-at-me/window-dimmer/actions/runs/53089715986) stopped before the last reset because the runner terminal covered the second window. Holding both fixtures above the terminal let the test verify that both returned to 100% with no visible replacement layers. The test never returns focus to the editor to hide a focus change.

## Stress and responsiveness

The [split workload](https://github.com/meow-at-me/window-dimmer/actions/runs/53089357658) retained the level, layer identity and capture exclusion on 500 restores at each brightness. The 125% request-through-DWM median was 31.62 ms, p95 was 47.88 ms and the maximum was 157.54 ms. At 50% the corresponding times were 15.25, 32.18 and 127.67 ms. The continuous wheel test over 200 trials measured 16.33 ms median and 16.62 ms p95 through DWM. The first boost took 96.70 ms.

All 10,000 synthetic wheel adjustments reached the intended level. Each callback took 0.32 ms at the median and 0.53 ms at p95, including hit testing and the indicator. The GDI object count stayed at 8 in that loop. The run also passed 1,000 programmatic foreground switches, 500 rapid WebView2 panel cycles, up to 50 simultaneous dimmed windows and pause/resume with three boosted windows. Directed messages, real Windows input injection and physical keyboard operation are different tests.

An [earlier combined stress job](https://github.com/meow-at-me/window-dimmer/actions/runs/53086783176) timed out. A [controlled reproduction](https://github.com/meow-at-me/window-dimmer/actions/runs/53090088730) dimmed and reset 50 overlapping windows before brightening three of them with a 32 MiB managed heap. On the second boost the older test's `DoEvents` call failed to return within ten seconds. That trial never reached the callback measurements. A separate run using the application's dispatcher reached all three windows and processed 120 callbacks in order. From submission on a different thread to checking the applied level, the median was 16.59 ms, p95 was 28.17 ms and the maximum was 40.62 ms. These figures exclude the mouse hook, indicator and pixel presentation.

## Memory, startup and panel choices

Private working set is resident memory unique to a process. The measurements sum the host and its WebView2 children. Private committed memory is tracked separately in the logs. Each memory value below is a snapshot. Startup is the median of three launches to a visible, enabled slider.

| [Packaged application](https://github.com/meow-at-me/window-dimmer/actions/runs/53089722157) | Tray | Panel open | Hidden 3 s | Hidden 50 s | Launch | Quick reopen |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 0.1.2 | 12.3 MiB | 108.7 MiB | 91.4 MiB | 24.3 MiB | 991 ms | 62 ms |
| Candidate | 12.0 MiB | 95.7 MiB | 97.1 MiB | 24.7 MiB | 1,027 ms | 66 ms |

Open-panel resident memory fell by 13.0 MiB in this comparison. Hidden memory and startup did not improve. The same job verified the recovery panel, text, capture checks, saved shortcuts, installer upgrade and removal.

| [Panel-only experiment](https://github.com/meow-at-me/window-dimmer/actions/runs/53089537357) | Open | Hidden 50 s | Reopen after 50 s | Quick reopen | EXE size |
| --- | ---: | ---: | ---: | ---: | ---: |
| WebView2 | 96.4 MiB | 24.6 MiB | 747 ms | 79 ms | 167.67 MiB |
| Basic WPF controls | 35.4 MiB | 36.1 MiB | 80 ms | 82 ms | 167.67 MiB |
| Standalone WPF experiment with settings | 36.8 MiB | 37.2 MiB | 97 ms | 86 ms | 165.33 MiB |

These three builds ran on another shared runner. WebView2 used seven processes with the panel open and one after 50 seconds. Each WPF option used one. The basic panel lacks settings and still bundles WebView2. The [standalone experiment](../experiments/panel/README.md) passed slider changes at 50%, 125% and 100%, pause, resume, light and dark selection, shortcut selection, indicator persistence and return to the window list. An [earlier run](https://github.com/meow-at-me/window-dimmer/actions/runs/53088690422) caught a checkbox that failed to save via UI Automation. The corrected experiment listens to state changes. Drag behavior and screen reader announcements still need assessment. The standard panel remains WebView2.

## Measurement limits

The hosted machines use virtual graphics. They cannot establish physical display latency, high-refresh performance, GPU energy usage or battery drain. CPU samples cover the harness process over eight seconds, expressed relative to one logical processor. A zero means the counter was below its resolution during that interval. The desktop compositor runs in a different process.

The [initial visual probe](https://github.com/meow-at-me/window-dimmer/actions/runs/53085148954) could mistake a changing desktop background for a window pixel. Two follow-up runs correctly failed calibration when the system-colored markers did not match. The current fixture paints fixed black and white marks alongside the gray patch. Only marked samples count. The [forced synchronous repaint experiment](https://github.com/meow-at-me/window-dimmer/actions/runs/53086334979) still produced transient colors and was dropped.

## Application checks

In the [application run](https://github.com/meow-at-me/window-dimmer/actions/runs/53086788897), Chrome, Edge, the Edge PDF reader and a local video stream kept their levels, click-through behavior and capture exclusion. The video continued presenting frames at 125%. Two VS Code editors accepted edits and saved changes at different levels. Obsidian kept the main note and pop-out independent. Both editors passed minimize, restore, pause and resume checks.

One [later run](https://github.com/meow-at-me/window-dimmer/actions/runs/53087823927) saw no change in the Edge video title over 650 ms. Title delivery alone cannot distinguish a stopped video from a delayed report. The [revised check](https://github.com/meow-at-me/window-dimmer/actions/runs/53088498619) and [three further trials](https://github.com/meow-at-me/window-dimmer/actions/runs/53088944276) followed the canvas, video callbacks, media clock, page visibility and submitted frames at 100%, 50%, 125% and 100% again. All four passed. This was a local, silent stream. The original failure remains unexplained.

| Window | Median visible to aligned at 50% | At 125% |
| --- | ---: | ---: |
| Chrome | 3.56 ms | 3.87 ms |
| Edge | 4.08 ms | 4.71 ms |
| Edge PDF | 4.69 ms | 5.07 ms |
| Edge local video | 4.36 ms | 6.72 ms |

Each cell represents four trials. The live application tests check geometry and protection. First-color sampling is confined to the synthetic fixture. Office was unavailable on the hosted runner, so the Office tests printed `SKIP`. The [earlier Windows 11 results](verification.md#everyday-apps) are specific to the older build. Individual KakaoTalk chats, a live Zoom or Meet audience, sleep and resume and physical multi-monitor configurations remain unverified on this candidate.

## What each number means

- **Visible to aligned** starts when the test observes a restored window that is visible and no longer minimized. It ends when its original brightness layer is visible, immediately above it and the same size as the visible frame. A ready window handle does not guarantee that the pixels have reached the display.
- **Restore through DWM** starts at the request to restore. It includes time spent restoring the source app, delivering events, aligning the layer and waiting for a Windows composition boundary.
- **First sampled color** uses a separate process drawing text, two reference marks and a gray patch. A reader thread samples one 18-pixel scanline in memory. No image is written. The first 30 restores keep the same content. The next 30 vary the patch across five calibrated gray levels. The reader checks the marks before classifying the patch. After a correct sample it watches at least three more samples over at least 50 ms. An early wrong color, later regression or lost marker fails the strict test. Sampling can miss a short flash.
- **Wheel to callback completion** exercises hit testing, dispatch, adjustment and the indicator. It excludes hardware mouse polling and display refresh. The separate wheel-through-DWM test includes a composition wait.

Ordinary recordings can omit the very layer we want to measure. The pixel probe therefore uses a separate controller on the synthetic window with capture exclusion disabled in the test only. The probe ignores unmarked samples until the first identifiable patch. Missing marks after that point fail the strict check. Three samples need not represent three distinct display frames.

The protected `--restore` test checks the same handle, requested level and exclusion on every restore, with opacity checks before and after the series. The separate `--observe` test also checks opacity on each restore from a second thread. It uses 80 trials per level with an 85 ms pause between them. The color probe runs separately. None of the software tests certifies zero flicker on a physical display.

## Reproduce on a separate desktop

In [Windows checks](https://github.com/meow-at-me/window-dimmer/actions/workflows/windows.yml), select **Run workflow**, choose the branch under test and select a suite. Leave the draft option off.

| Suite | What it runs |
| --- | --- |
| `checks` | Full panel and recovery controls, shortcut conflicts, focus and indicator visibility, capture exclusion, text rendering, window edges, idle cleanup, installer upgrade and removal. Enable the benchmark option for time to an enabled slider and memory across the app and its WebView2 children. |
| `compare` | Runs the same harness against version 0.1.2 and the candidate in the same VM. Includes restoration, adjustment, movement, pixel sampling and CPU time. |
| `frames` | Repeats the timing and pixel tests on the candidate alone. |
| `stress` | 500 restores each at 50% and 125%, then 200 trials per repeated timing group. The 10,000 synthetic wheel adjustments, 1,000 foreground changes, 500 rapid panel opens and 1–50 concurrent dimmed windows run with a 32 MiB .NET heap limit. WebView2, native graphics and the OS are outside that limit. Separate steps cover three simultaneous boosts and a short endurance test. |
| `live` | Exercise the packaged app through the Windows input queue. Test both Ctrl/Shift orders, the disabled wheel, concurrent restores, exact editor text, foreground ownership and capture exclusion. |
| `menu` | Reproduce the Alt/Shift menu conflict, including the wheel-off control. A menu stall fails that trial. |
| `panels` | Compare WebView2, the basic WPF fallback and a separate WPF panel with settings. |
| `engines` | Copy the same sources into separate test builds, then compare rendering paths in forward and reverse orders. |
| `trace` | Instrument the disposable checkout to time each part of a cold and prepared brightness change. |
| `tuning` | Compare surface sizes, source binding order and refresh rates. Include stationary content changes, local colors, CPU time and repeated adjustments. |
| `backlog` | Compare the real dispatcher and the older empty-queue wait with 50 overlapping windows. |
| `repaint` | Compare timer registration before and after showing the host. |
| `observe` | Observe layer placement and protection from a separate thread, paired with the color probe. |
| `panelidle` | Measure closing and recreating a hidden native panel while a separate test window stays at 125%. |
| `dispatch` | Alternate two wheel dispatch priorities in packaged applications on the same machine. |
| `gpu` | Check available virtual GPU counters and measure CPU use of the test process and session compositor separately. |
| `apps` | Chrome, Edge, a generated PDF, a local video stream, VS Code, Obsidian and installed Office applications. Missing applications print `SKIP`. No personal documents or accounts are used. |
| `soak` | Two concurrent four-hour sessions on separate runners. One varies dimming and one varies brightening. Both track two windows, pause and resume, and monitor capture protection, handles, memory and graphics objects. |

GitHub [limits hosted jobs to six hours](https://docs.github.com/en/actions/reference/limits). The two endurance runs cover different workloads and cannot demonstrate eight continuous hours in one process. On a dedicated Windows test machine, `dotnet run --project tests -c Release -- --soak --boost` defaults to a single eight-hour session. Do not use an interactive work desktop for these tests.

## Release criteria

A reduction in memory does not justify a visible brightness jump, a stale frame or lost focus. Compare medians, 95th and 99th percentiles and individual exceptions. Check changed content as well as an unchanged window. In comparison mode the `PROBE` lines report transient errors even for a successful job. Candidate experiments keep going after an individual rejection so all candidates get measured. Check each `RESULT` and `VERDICT` line. The backlog experiment treats the diagnostic exit code 72 as an observed stall in the old loop. A green comparison job means the comparison completed. Requesting a draft runs `--probe --strict` on the candidate and blocks packaging if the reader observes even one early original or unexpected color.
