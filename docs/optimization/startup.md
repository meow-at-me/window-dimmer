# Cold startup and overlapping windows

[User guide](../../README.md) · [Previous measurements](README.md) · [Current QA record](startup.json)

**Experimental 0.1.3** · [Source revision](https://github.com/meow-at-me/window-dimmer/tree/f696e46) · [Windows installer build](https://github.com/meow-at-me/window-dimmer/actions/runs/53269564071)

For sensitive documents, keep the level at or below 100%. A window above 100% can still briefly show its older image when its contents change while minimized. Press **Ctrl + Alt + Home** with the window active to reset it if you use the default keyboard controls.

The [QA record](startup.json) contains 19 cases. 13 passed, 2 failed, 1 was blocked, 2 were not run and 1 was inconclusive. Earlier case numbers are preserved.

## Why the panel could interrupt another window

The first WebView2 environment call can occupy the panel thread for several hundred milliseconds before it returns a task. The app now uses one background dispatcher for window events, hotkeys, brightness layers and the level indicator. The low-level mouse listener still has its own thread. The panel creates and uses its WebView2 objects on the [same UI thread](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/threading-model).

The panel receives one notification for pending changes. A single edited window needs just an identifier and a value. Multiple windows, reset, pause or removal can require a full snapshot. The worker keeps distinct errors in order while the panel is busy. Its message contains no commands. Delivery can fall back to the UI dispatcher if the notification handle disappears.

### First adjustment during panel creation

Each run started the packaged program in the tray with two synthetic targets. The harness sent 40 hotkey messages while the first panel opened and checked the actual protected levels. The figures show the **first request on a new VM**. Separate VMs can differ in WebView2 startup cost.

| Run | UI thread | Version lookup in advance | Dedicated thread |
| --- | ---: | ---: | ---: |
| [Initial comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53267782860) | 473 ms | 504 ms | 16 ms |
| [Integrated worker](https://github.com/meow-at-me/window-dimmer/actions/runs/53268694582) | 566 ms | 568 ms | 14 ms |
| [Final build](https://github.com/meow-at-me/window-dimmer/actions/runs/53269570256) | 1,043 ms | 541 ms | 14 ms |

The version lookup finished quickly but left the expensive call on the UI thread. That trial stays outside the app. These are directed hotkey messages. The packaged input suite uses Windows input separately.

### Restore during the first open

The observer verified the original layer, opacity, bounds, order and capture protection. It checked 40 restores at 125% in each of two launches, with a 50% editor in front. The numbers below pool 80 observations per implementation. These endpoints precede color verification.

| [Final comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53269570256) | Median | p95 | Maximum | Median through DWM |
| --- | ---: | ---: | ---: | ---: |
| Original host, current renderer | 15.75 ms | 16.67 ms | 454.02 ms | 17.63 ms |
| Early version lookup | 2.96 ms | 15.98 ms | 595.05 ms | 17.32 ms |
| Worker with 8 ms retry | 2.56 ms | 15.89 ms | 16.03 ms | 16.88 ms |
| Worker with 40 ms retry, packaged path | 15.59 ms | 15.97 ms | 45.69 ms | 18.39 ms |

All 80 requests on each worker used the direct location callback in this last comparison. Neither retry fired. The measurements therefore cannot rank the two durations. The longer grace period is for the race observed below.

In the [earlier worker trial](https://github.com/meow-at-me/window-dimmer/actions/runs/53268694582), a fallback ran 12.36 ms after a request. The source reached its correct bounds at 26.75 ms. Two expensive positioning operations followed, and alignment took 158.31 ms. The new 40 ms retry applies only when a reorder or periodic repair sees a previously hidden brightened window with changed bounds. The window’s own event acts immediately. A missing location event may now take longer to recover. The fallback still checks the source identity and capture protection before showing anything.

## What caused a stale foreground color

In the [two-color test](https://github.com/meow-at-me/window-dimmer/actions/runs/53267711670), a separate foreground window repainted from gray 40 to 120 or back again while the source stayed fixed. A reader confirmed each color before moving the cover. Eleven of 36 first readings at 125% were wrong. All eleven matched a blend with the **newer foreground color**. That explains why changing the timing of a redraw alone was unreliable.

The new filter excludes visible windows above the source from the magnifier using [MagSetWindowFilterList](https://learn.microsoft.com/en-us/windows/win32/api/magnification/nf-magnification-magsetwindowfilterlist). It watches paint messages on Window Dimmer’s own control. It never attaches to a foreign process. On filter failure the layer is discarded and a later adjustment can create a fresh one. Capture exclusion is checked independently.

| [Isolated comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53268384571) | No filter | Filter on scheduled refresh | Also filter at paint |
| --- | ---: | ---: | ---: |
| Wrong first samples with a two-color cover | 26/72 | 0/72 | 0/72 |
| Wrong first samples in short reveal trials | 34/96 | 6/96 | 0/96 |
| Short trials outside their time budget | 33/96 | 31/96 | 26/96 |

All three short comparisons exceeded the dwell budget in some trials and failed the strict timing check. Late readings are included above. A zero in this table cannot certify the shortest transitions. The integrated implementation uses a paint observer and a reusable handle list. It was checked independently.

The [public compositor alternatives](https://github.com/meow-at-me/window-dimmer/actions/runs/53268297249) both failed calibration. With the host backdrop, gray 64 became 48 where the expected output was 80. The DWM thumbnail stayed at 64 and even obscured the positive control. The standalone color-matrix control passed on both VMs. The test DLL never ships with the application.

## Checks on the candidate

- **Reveal after overlap.** The [strict black and gray tests](https://github.com/meow-at-me/window-dimmer/actions/runs/53269588270) recorded **0/60** wrong first readings at 125%, down from [59/60 in the previous series](README.md#what-still-blocks-release). The [two-color repeat](https://github.com/meow-at-me/window-dimmer/actions/runs/53269594094) also recorded 0/36. In the protected trials, GDI capture retained the original stripe.
- **Restore after a content change.** In the [marked restore test](https://github.com/meow-at-me/window-dimmer/actions/runs/53269582328), 50% and 100% were each correct in 30/30 trials. At **125%**, 17/30 first samples showed the new content mixed with an old enhanced image. The incremental time to correct it was 47.43 ms at the median and up to 125.57 ms. One error persisted through a separate DWM wait. All 30 eventually settled. This blocks a public release.
- **Timing.** In the same job, continuous adjustment through DWM took 16.25 ms at the median and 16.65 ms at p95. The 125% restore took 31.81 ms at the median through DWM, but 110.87 ms to the first correct marked sample in the separate color test. The synthetic local color probe bypasses capture exclusion. It cannot measure physical scanout.
- **Input.** The [packaged EXE](https://github.com/meow-at-me/window-dimmer/actions/runs/53269606457) retained editor focus and 1,116 ordered letters and digits with each Ctrl/Shift order. It also preserved 80 repeated Hangul characters during restores with each order. With the shortcut disabled, ordinary wheel events reached the editor. [All 25 slider cases](https://github.com/meow-at-me/window-dimmer/actions/runs/53269576381) passed in the candidate, including 11 drag cases. The earlier [keyboard control timed out](https://github.com/meow-at-me/window-dimmer/actions/runs/53269245151) before testing the candidate. The new run completed both builds. The control still lost five key sequences and five delayed replies.
- **Capture.** Both [local Chrome streams](https://github.com/meow-at-me/window-dimmer/actions/runs/53269612314) preserved the original grays when sharing a window and a monitor at 100%, 50%, 125% and reset. This did not include a Zoom or Meet participant.
- **Applications.** The [previous commit in this series](https://github.com/meow-at-me/window-dimmer/actions/runs/53269255481) ran the Chrome, Edge, video, PDF, VS Code and Obsidian fixtures. It skipped Office. A physical laptop, Korean IME composition and a remote viewer remain unverified.

The [stress run](https://github.com/meow-at-me/window-dimmer/actions/runs/53269618194) retained the original protected layers after 500 restores per level, handled 10,000 wheel callbacks at the expected levels, kept focus across 1,000 foreground switches and completed 500 panel reopens. The median wheel callback took 0.44 ms. The median for 200 continuous adjustments through DWM was 16.47 ms.

## Cost and limits

The [worker test](https://github.com/meow-at-me/window-dimmer/actions/runs/53269599981) delivered 10,000/10,000 changes with no wrong or stale levels in each of four conditions. Repeated edits, switching targets, a slider between queued edits, removal and reset all delivered the latest acknowledged state. Rejection and recovery reached the UI in order. Shutdown with an update queued took 6.49 ms.

With 50 targets and a responsive panel, the worker and the direct control both allocated 1,146 bytes per synthetic edit including the test harness. The worker used **3.14 CPU seconds** versus **2.44 seconds** over 10,000 edits. This extra work trades CPU for responsiveness while the panel is blocked. The product changes add no packages. The new paint observer runs on brightened windows only.

The [final installer job](https://github.com/meow-at-me/window-dimmer/actions/runs/53269564071) passed 81/81 edge checks, including discarding a failed filter before and after a reset. These measurements include the private working set of the EXE and its WebView2 children on one hosted machine.

| Point in session | 0.1.2 | 0.1.3 development build |
| --- | ---: | ---: |
| Tray before opening | 12.4 MiB | 12.2 MiB |
| First open | 104.0 MiB | 96.4 MiB |
| Hidden for 50 seconds | 24.3 MiB | 24.3 MiB |
| Median launch to enabled slider, three starts | 1,341 ms | 1,428 ms |

The 10 MiB tray goal is still open. This sample showed a slower first panel even though brightness actions during panel creation improved. Virtual graphics cannot establish physical display latency, energy use or the effect on a laptop battery.

## Installation check

The [installer job](https://github.com/meow-at-me/window-dimmer/actions/runs/53269564071) upgraded 0.1.2 and tested removal on its VM. On a separate Windows PC with no installed copy, downloading and extracting the 132,655,448-byte archive with an authenticated GitHub CLI took 46.13 seconds. The SHA-256 hashes of the MSI and EXE matched both the job log and the included checksum file.

Installing the MSI with Windows Installer took 12.38 seconds. It returned exit code 0. Windows registered 0.1.3 for the current user. The Start menu shortcut pointed to the installed EXE, whose SHA-256 matched the standalone EXE. Its file metadata included the full source revision. The app remained closed, with no sign-in shortcut or saved preferences. This local check ended before first launch.

The hardest step is finding the right download. The public release links install 0.1.2. The [experimental install guide](../../README.md#installing-the-experimental-build) tracks the newest build on this branch. The [0.1.3 installer run](https://github.com/meow-at-me/window-dimmer/actions/runs/53269564071) identifies the archive tested here. The archive expires after three days. Installed copies keep working. Both binaries are unsigned. The CLI download did not test browser download warnings or SmartScreen prompts.

## How to repeat the measurements

Use [Windows checks](../../.github/workflows/windows.yml) on `perf/restore` with the draft option off. See the [suite index](../restore-tests.md#reproduce-on-a-separate-desktop). Use `coldstart` for the direct host, a version lookup, the worker and the earlier retry. Use `uncover`, `history` and `frames` to distinguish a moving foreground window from a change to the minimized source. The raw color and timing verdicts matter even when a workflow completes. Keep these desktop tests off a machine in active use.
