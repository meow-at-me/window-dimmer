# Window Dimmer performance follow-up

> This report documents the earlier experiments through `ec5f164`. See [cold startup and overlapping windows](startup.md) for the later integration of the worker and paint filter.

[Back to the guide](../../README.md) · [Earlier experiments](../restore-tests.md) · [QA results](manifest.json)

**Release on hold.** These changes are on `perf/restore`. The installer still provides 0.1.2. For a window where a flash would be disruptive, stay at or below **100%**. Test a screen share on a receiving device before an important call.

The biggest gain was in [restoring a background window](#what-delayed-a-background-restore). Median time to a correctly positioned, protected layer fell from 157.7 ms to 15.2 ms in the instrumented runs. A startup outlier reached 469.6 ms, and [the first visible color can still be wrong](#what-still-blocks-release).

The [24 QA cases](manifest.json) cover the candidate and the separate experiments. 13 passed, 7 failed, 2 were blocked and 2 were not run. A failure in an experimental build explains why it stayed out of the app.

## What went into the candidate

[The application changes](https://github.com/meow-at-me/window-dimmer/compare/8331565...ec5f164) keep the existing UI and avoid new runtime dependencies. Across six app files, the diff adds 94 lines and removes 17. The worker, alternative timers and timing probes below run only in disposable test builds.

- Partial wheel input uses a thread-local Unicode buffer for the window class. Only completed steps and middle clicks allocate callbacks. The original handle, owner, thread and shortcut checks still apply.
- Reopening the panel reuses brushes for the same resolved theme. Windows frame attributes are retried on each open. The first window list skips sorting when there is no previous order to preserve.
- **Pause dimming** hides all layers immediately. While paused, a backup check can run once a second instead of every 260 ms. Destroy events remain active. If a destroy event is missed, a closed window can remain in the count for about a second. Resume rechecks capture exclusion and refreshes the layers immediately. Ordinary minimization keeps the 260 ms safety check.
- During a global reorder or the periodic check, Windows can still report a temporary frame for a restoring window. For a previously hidden brightened window with changed bounds, the candidate lets a direct location event take precedence. A single short retry checks for a missed event without delaying the direct path. The retry checks the window identity and capture protection before showing the layer. Its scheduled interval is eight milliseconds. The actual wait varies with the dispatcher. If the target still has no usable frame and future events are lost, the ordinary periodic repair remains the fallback.

### Input and panel allocation

The [first comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53216478618) reduced an incomplete wheel packet from 128 to 80 bytes by moving callback creation. It still allocated a string for the window class. Each build handled 8,192 packets of each size per pass. Eight partial packets made one full adjustment. The trial checked direction changes, middle-click reset, focus and the layer's capture exclusion.

The [buffer comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53217300695) and [repeat with native appearance retries](https://github.com/meow-at-me/window-dimmer/actions/runs/53217549903) ran the baseline and candidate in both orders. The repeat used controller revision `cf3e775`. Values below refer to its mouse thread, paused controller thread and synchronous panel call respectively.

| Allocation in the repeat | Baseline 8331565 | Candidate |
| --- | ---: | ---: |
| Packet that did not yet complete a step | 128 B | 0 B |
| Packet completing an adjustment | 552 B | 472 B |
| Average per packet, eight packets per notch | 181 B | 59 B |
| Explicit pause, one or 50 windows | 2,051–2,055 B/s | 643–645 B/s |
| Reopen after 200 ms hidden | 14,630 B | 6,742 B |
| Reopen immediately | 13,188–13,192 B | 5,864 B |

All 1,024 split-input callbacks and 8,192 full-input callbacks arrived in the expected order in each pass. The test called the actual wheel handler on its owner thread. A separate packaged test injected Windows input. The median synchronous reopen after 200 ms was 2.99–3.00 ms before and 2.92–2.96 ms after. For immediate reopens it was 2.48–2.52 ms before and 2.66–2.68 ms after. Lower allocation did not consistently shorten the call.

A deliberately missed destroy event during pause took 995–1,008 ms to clean up instead of 31–108 ms. Both counts of windows were checked immediately on resumption, before the next timer tick.

Allocation is the amount of new managed memory used during an operation. It is different from the total memory held by the running app. The panel timing covers the synchronous host call. Its two test rows had no icons. The receiver separately checked both slider values and one full list per reopen.

### Packaged application

The [paired measurements before the restore change](https://github.com/meow-at-me/window-dimmer/actions/runs/53217574569) on `cf3e775` include WebView2 children. They sum private working sets. The two runners tested the packaged candidate and published version in opposite orders.

| Private working set | Candidate ran first | Candidate ran second |
| --- | ---: | ---: |
| Tray, before first open | 12.0 MiB | 11.8 MiB |
| Two active adjustments at 50% and 125% | 13.2 MiB | 13.0 MiB |
| Open | 105.8 MiB | 96.0 MiB |
| Hidden for 50 seconds | 31.7 MiB | 26.6 MiB |

The 10 MiB tray goal remains open. On the same two machines 0.1.2 used 12.3 MiB before adjustment and 14.3 or 13.4 MiB with two windows adjusted.

The [packaged input run](https://github.com/meow-at-me/window-dimmer/actions/runs/53218680273) with the restore changes retained all 1,116 ordered letters and digits for both Ctrl/Shift orders. It also passed the concurrent wheel and restore checks, including synthetic Hangul delivery. This did not test live Korean IME composition. In the [Chrome capture run](https://github.com/meow-at-me/window-dimmer/actions/runs/53218686446), both the window stream and monitor stream preserved the original grays at 100%, 50%, 125% and 100%. This tells us how the local capture behaved. A participant in Zoom or Google Meet has not verified the result.

The [application checks](https://github.com/meow-at-me/window-dimmer/actions/runs/53218699410) covered Chrome, Edge, a PDF, local video, VS Code and Obsidian. The runner skipped PowerPoint, Word and Excel because they were unavailable or already open. These skips do not count as passes.

The [final package and installer run](https://github.com/meow-at-me/window-dimmer/actions/runs/53218667066) passed **77 of 77 edge checks**. With location events withheld, the retry reached the capture check while hidden after 18.99 ms for a hidden source and 30.60 ms for a minimized source. These are times to recheck protection. Pause and reset cancelled pending shows, and a denied exclusion kept the layer hidden with a warning and a level of 100%.

On this VM, 0.1.2 and the final candidate used 12.5 and 11.9 MiB in the tray, 106.4 and 95.6 MiB with the panel open, and 24.5 and 24.2 MiB after 50 seconds hidden. The median time from launch to an enabled slider was 1,060 ms for 0.1.2 and 1,042 ms for the candidate, with three launches per build. The last warm reopen was slower in this sample at 188 ms versus 84 ms. A single reopen cannot establish a consistent improvement or regression.

### Adjustment and restore timing

The [stress test](https://github.com/meow-at-me/window-dimmer/actions/runs/53218674009) used the controller in a test harness. It checked all 10,000 wheel callbacks and resulting levels, 1,000 foreground switches without focus loss and 500 panel reopens. The same layers retained their requested opacity and capture protection after 500 restores at each level.

| Operation | Samples | Median | p95 | Maximum |
| --- | ---: | ---: | ---: | ---: |
| Wheel to callback completion | 10,000 | 0.42 ms | 0.63 ms | 4.30 ms |
| Continuous adjustment through DWM | 200 | 16.33 ms | 16.55 ms | 16.83 ms |
| Restore through DWM at 50% | 500 | 15.33 ms | 32.28 ms | 48.11 ms |
| Restore through DWM at 125% | 500 | 31.65 ms | 47.71 ms | 63.43 ms |

The first boost took 96.41 ms in this run. A [separate run](https://github.com/meow-at-me/window-dimmer/actions/runs/53218692974) recorded 96.80 ms. A completed callback measures the controller, and the DWM wait includes desktop composition. Neither confirms which color appeared first.

### What still blocks release

The `frames` job can complete even when a color is wrong. Check `result=MISMATCH` and `wrong-first` in the output. The [marked-source run](https://github.com/meow-at-me/window-dimmer/actions/runs/53218793462) changed the source while it was hidden. At 125%, 15 of 30 restores showed an old copy in the first identifiable stripe. Those samples took another 47.06 ms at the median and up to 63.51 ms to correct. Across all 30, the median from requesting restore to observing the correct stripe was 109.98 ms. The first stripe was correct in all 30 trials each at 50% and 100%.

The [uncover test](https://github.com/meow-at-me/window-dimmer/actions/runs/53218803273) moved, hid or lowered an opaque window. At 125%, the first identifiable color was wrong in 30 of 30 black-cover trials and 29 of 30 gray-cover trials. Both jobs failed the strict check. At 50% and 100% there were zero first-color errors in 60 trials per level.

Both local color probes used synthetic windows with capture exclusion bypassed. No qualifying follow-up read found the error persisting after a separate DWM wait. Sampling cannot establish the number of frames a person would see. The protected uncover trials checked a different property. At both 50% and 125%, all 12 first samples per level in GDI capture retained the original color.

### Comparison with the installer

A [same-machine comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53218232677) used the same test harness against 0.1.2 and the earlier `6dd6767` candidate. This candidate used the one-millisecond retry. The test ran the published version first for timing and the candidate first for the marked restore and uncover checks.

| Operation | 0.1.2 | Earlier candidate |
| --- | ---: | ---: |
| Continuous adjustment through DWM, median of 20 | 16.27 ms | 16.25 ms |
| Restore through DWM at 50%, median of 50 | 15.34 ms | 15.28 ms |
| Restore through DWM at 125%, median of 50 | 63.63 ms | 31.87 ms |
| Changed content at 125%, first correct marked sample, median of 30 | 174.90 ms | 126.50 ms |
| Changed content at 125%, incorrect first sample | 30/30 | 7/30 |
| Uncover at 125%, incorrect first sample | 58/60 | 58/60 |

In 29 of the 30 marked 0.1.2 restores the marker disappeared during sampling. That leaves only one continuous measurement from the wrong color to correction. The elapsed times above start at the restore request instead. Both builds still failed the uncover check.

The single eight-second harness CPU samples at 50% were 0.78% of one core on 0.1.2 and 1.56% on the earlier candidate. At 125% they were 1.17% and 1.37%. These short measurements prompted the repeat below.

The [final resource comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53219654302) used 0.1.2, the final candidate twice, then 0.1.2 again. Each state lasted eight seconds per pass. CPU measures the test process as a percentage of one logical core. Each virtual graphics value averages the busiest engine attributed to the desktop compositor across valid samples. DWM activity includes the whole desktop. A zero can reflect counter resolution.

| State | 0.1.2 CPU | Final CPU | 0.1.2 virtual DWM engine | Final virtual DWM engine |
| --- | ---: | ---: | ---: | ---: |
| Ready | 0.00% / 0.00% | 0.00% / 0.00% | 2.57% / 2.57% | 2.57% / 2.57% |
| 50% | 2.34% / 1.76% | 1.76% / 1.76% | 2.57% / 2.14% | 2.57% / 2.57% |
| 125% | 2.54% / 1.76% | 2.15% / 2.15% | 37.57% / 40.71% | 33.71% / 34.71% |
| Minimized | 0.00% / 0.00% | 0.00% / 0.00% | 2.43% / 2.29% | 2.43% / 3.86% |
| Paused | 0.20% / 0.00% | 0.00% / 0.00% | 1.57% / 2.29% | 2.43% / 1.86% |
| Reset | 0.00% / 0.00% | 0.00% / 0.00% | 2.57% / 2.57% | 2.14% / 2.57% |

The final CPU readings for both active levels fell within the two 0.1.2 readings. The short comparison did not establish a sustained CPU change. The most consistent resource gain here was the drop in managed allocation during pause, from 17,040 to 5,424 bytes in both passes. Brightening still drove substantial virtual compositor activity. These counters cannot predict physical GPU load or battery life.

### Repeated adjustments

On [two separate VMs](https://github.com/meow-at-me/window-dimmer/actions/runs/53216878930), each process completed 2,880 adjustments, 480 pause/resume cycles and a final reset. The harness checked both layers' identities, bounds, visibility, opacity and capture protection. GDI object counts stayed at 26. Dimming ran 195.3 seconds and private commit grew from 14.9 to 22.7 MiB. Brightening ran 211.1 seconds and private commit grew from 14.8 to 24.6 MiB. Neither process collected the managed heap during those intervals.

This accelerated run used the controller in [5b5af51](https://github.com/meow-at-me/window-dimmer/commit/5b5af51). It bypassed the mouse hook and panel. It cannot reproduce several hours of periodic drawing or establish whether memory eventually plateaus. [The previous four-hour runs](../restore-tests.md#what-the-long-sessions-cover) still provide the longest continuous measurements. [Hosted jobs stop at six hours](https://docs.github.com/en/actions/reference/limits). Eight hours in one process requires a separate Windows test machine.

## How the experiments informed the changes

### Worker notifications

The [first message-window version](https://github.com/meow-at-me/window-dimmer/actions/runs/53215905512) sent an empty wakeup to the UI and reused two state buffers. With a responsive UI, the earlier worker allocated [1,634 bytes per edit](../restore-tests.md#running-the-controller-on-a-separate-thread). The new worker allocated 1,145–1,146 bytes across one and 50 synthetic targets.

The [negative control](https://github.com/meow-at-me/window-dimmer/actions/runs/53216414386) exposed a warning lost during a blocked UI. The controller reported a general brightening failure, capture refusal and recovery. The UI received only two of the three. [The correction](https://github.com/meow-at-me/window-dimmer/actions/runs/53216566403) retains each distinct warning once and the final state. The UI received all three in order. Destroying the test notification window exercised dispatcher fallback. Recreating it delivered the posted reset and the window was released on shutdown.

Each of the four worker conditions delivered 10,000 edits with zero wrong or stale levels. With 50 targets and a responsive UI the worker used 1.66 CPU seconds versus 1.28 for direct dispatch. Both allocated 1,146 bytes per operation including the harness.

In the [packaged follow-up](https://github.com/meow-at-me/window-dimmer/actions/runs/53216574332), maximum time to the requested layer state over 40 edits during first open was 474 ms with direct dispatch and 31 ms with the worker. The second launches recorded 126 and 20 ms. The implementations used separate VMs. An [earlier run](https://github.com/meow-at-me/window-dimmer/actions/runs/53215912162) also found a native recovery view on the direct path when the full panel did not open. The extra CPU at high window counts and the restore delays below keep the worker experimental.

### What delayed a background restore

A [separate observer](https://github.com/meow-at-me/window-dimmer/actions/runs/53215918374) measured median waits to protected layer alignment of 163 and 149 ms for the two direct launches, and 149 and 157 ms with the worker. Each launch covered 40 nonactivating restores of a background window at 125%, with a 50% editor in front. Only one panel opening occurred per launch.

The [instrumented baseline](https://github.com/meow-at-me/window-dimmer/actions/runs/53217186198) recorded target event delivery, entry and exit of `Shade.Follow`, visibility and independent observations on the same performance counter. For 142 of 160 restores across both implementations, a global sweep showed the hidden layer before the location event took over. One worker example began the global follow at 0.8 ms, returned at 67.7 ms and performed another follow from 67.9 to 152.0 ms. The source reached its original frame at 3.5 ms. The first expensive follow was already in progress.

[The first change](https://github.com/meow-at-me/window-dimmer/actions/runs/53218012049) avoids the speculative bind when the frame differs from the last displayed frame. The source's own visibility or location event still runs immediately. On the ordinary dispatcher, 77 of 80 requests then showed the layer through the direct location event. The other three took the retry or periodic repair path. All three had two long follow calls. The separate worker reached a 4 ms observer median for 40 restores, but a maximum of 808 ms. It then showed the native recovery panel and failed the full WebView2 check, so the second worker launch did not run.

| Ordinary dispatcher | Observer median | Observer p95 | Observer maximum | Through DWM median | Long follow pairs |
| --- | ---: | ---: | ---: | ---: | ---: |
| [Existing](https://github.com/meow-at-me/window-dimmer/actions/runs/53217186198) | 157.7 ms | 189.1 ms | 1008.6 ms | 211.6 ms | 67/80 |
| [Reorder guard, 1 ms](https://github.com/meow-at-me/window-dimmer/actions/runs/53218012049) | 15.7 ms | 149.9 ms | 391.0 ms | 17.6 ms | 3/80 |
| [Repeat, 1 ms](https://github.com/meow-at-me/window-dimmer/actions/runs/53218368465) | 15.8 ms | 148.2 ms | 391.5 ms | 17.8 ms | 3/80 |
| [Reorder and maintenance, 8 ms](https://github.com/meow-at-me/window-dimmer/actions/runs/53218660443) | 15.2 ms | 16.1 ms | 469.6 ms | 17.4 ms | 0/80 |

Each row pools two launches on one VM with 40 requests each. Percentiles use nearest rank on the shared-clock samples. Observer time starts at the restore call and ends when the second thread verifies the original layer, order, bounds, alpha, magnifier and capture exclusion. Through DWM also includes a source-thread hit check. Long follow pairs count requests with two or more measured follow calls lasting at least 20 ms each. The comparisons across builds used different VMs. None of these times confirms a correct first pixel.

The one-millisecond repeat still had three long pairs. The revised controller checks periodic sweeps as well as reorders, with one eight-millisecond retry for the burst. All 80 final requests went through the location event. One was still slow. On the first request of the first launch the source frame was back at 2.96 ms, but the controller did not receive the location event until 457.18 ms. The follow call finished at 457.83 ms. The observer confirmed the result at 469.58 ms. The experimental worker recorded a 178.56 ms maximum on another VM, and two requests still needed the retry.

The shared timestamps link the startup delay to the synchronous portion of `CoreWebView2Environment.CreateAsync`. In the first launch on each of the four direct builds, the first restore request landed **inside** that call. In all four second launches the call had already returned. The times below are relative to the first restore request on the final build. A negative time means the event happened before that request.

| Direct launch | Environment call began | Call returned a task | Native panel handle ready | Location event received | Layer verified |
| --- | ---: | ---: | ---: | ---: | ---: |
| First | −45.13 ms | 401.70 ms | 444.51 ms | 457.18 ms | 469.58 ms |
| Second | −42.76 ms | −32.73 ms | 6.28 ms | 17.92 ms | 26.06 ms |

The first call held the UI thread for 446.83 ms. The asynchronous wait for the WebView2 controller happened later. This distinction matters when measuring the effect of [separating brightness work from the panel](#worker-notifications). In the first worker launch the location callback ran 1.70 ms after the request, while the panel was still in the environment call. The worker still had delays on other restores.

Two slow outliers on the first revised direct launch came from late event delivery. At the first restore the source was already back at 2.75 ms, the location callback arrived at 388.05 ms, and the layer became visible at 388.50 ms. A shorter layer operation cannot remove time spent waiting to receive the event.

### Moving the first repaint

The [first trial](https://github.com/meow-at-me/window-dimmer/actions/runs/53215850389) moved one existing redraw request past the show call on an unchanged frame. The [repeat](https://github.com/meow-at-me/window-dimmer/actions/runs/53216687598) explicitly tracked a pending redraw so that failed placement could not skip the next request. Each VM ran control, shifted, shifted and control.

| 125% test in the repeat | Existing | Shifted |
| --- | ---: | ---: |
| Timing VM, incorrect first stripe | 22/60 | 0/60 |
| Timing VM, protected restore through DWM, median by pass | 31.91 / 31.52 ms | 63.21 / 63.10 ms |
| Source VM, incorrect first stripe with immediate restore | 19/60 | 1/60 |
| Source VM, incorrect first stripe after source paint acknowledgment | 35/60 | 2/60 |

All requested source paints in the acknowledgment rows completed before restore. The synthetic source's paint handler finishing was insufficient to ensure the magnified copy was current. The test waits only in the diagnostic branch. Moving the repaint still failed on a second desktop and increased protected composition time. The strip reads used a synthetic unprotected layer. Separate text capture tests kept real protection enabled.

### Scheduling multiple brightened windows

The [first comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53216051404) and [repeat with fault injection](https://github.com/meow-at-me/window-dimmer/actions/runs/53216948977) used eight synthetic sources on one thread and a controller on another. The repeat checked actual timer ownership through 12 phases, including hidden and minimized subsets, pause, reset and shutdown. The test destroyed one protected layer and verified that the other remained protected and both repainted after automatic repair. Each of the three builds recovered in both passes.

| Controller thread, allocated bytes per second | 1 brightened | 2 brightened | 8 brightened | Wrong first stripes in separate 125% restores |
| --- | ---: | ---: | ---: | ---: |
| Current WPF timer per window | 13,164–13,169 | 17,262–17,357 | 16,297–16,731 | 29/60 |
| Shared WPF timer | 13,233–13,255 | 9,867–9,989 | 3,384–3,482 | 22/60 |
| Win32 timer per window | 1,986–1,992 | 1,736–1,818 | 1,106–1,130 | 12/60 |

All three builds recorded about 21 paint messages per second with one brightened source. Eight brightened sources received only 3.72–3.89 per second per window. Some gaps approached 330 ms. These counts cannot measure displayed frame rate, and the lower allocation rates at eight windows also reflect fewer paint opportunities. CPU results varied between passes. All three builds failed the separate marked restore test. The [other timer experiment](../restore-tests.md#idle-repaint-costs) describes the message priority and timing constraints.

## Next checks before shipping

1. **Isolate the stale color.** In the move trial, keep the source fixed and change the opaque cover from gray 40 to 120 immediately before moving it. Repeat in reverse order. Verify both painted values first. Compare the first stripe against the older and newer cover blends, and report any sample matching neither. This should help distinguish an old magnified copy from the most recent occluder. Keep the protected capture check separate.
2. **Repeat cold startup.** Record the first restore on each fresh profile separately from the pooled percentiles. Measure how long the environment call takes to return a task and when the location callback runs. Require the full panel, correct input, focus and capture protection on both launches.
3. **Confirm real use.** Repeat Office, live Korean IME composition and a two-device Zoom or Meet call. Measure physical display behavior, GPU power and an uninterrupted eight-hour session on a dedicated Windows laptop.

## Reproduction

Run the [Windows checks workflow](../../.github/workflows/windows.yml) on the experimental branch with **draft disabled**. Use the suite names in the [test index](../restore-tests.md#reproduce-on-a-separate-desktop). Each job owns its temporary desktop. The paired comparisons reverse the order on a single VM per phase. Read the individual verdicts. A completed comparison can contain rejected candidates.
