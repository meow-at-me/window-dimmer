# Restore and input experiments

See [Media Player in 0.1.4](#media-player-in-014) for window identification and the latest application checks. The [0.1.3 report](optimization/startup.md) covers the dedicated dispatcher and paint filter in the experimental 0.1.3 package. The comparisons below describe earlier revisions unless specified.

These tests run on disposable Windows desktops. The test harness and experimental renderers stay out of the packaged application. The candidate adds no runtime dependencies. Only the synthetic pixel tests can opt out of capture exclusion to measure the local effect.

**Release decision — hold.** The new path moves the layer into place faster. At 125% a changing window can briefly show the wrong color, sometimes consistent with a previous image. The latest published release has a related problem. For a meeting, use a test call and check what the other participant actually sees. If anything looks off, reset affected windows to **100%** and turn off the indicator before sharing.

| Question | What to check |
| --- | --- |
| Does the window return at the right brightness? | [Marked pixels](#what-changed-on-screen) and [restores while the panel opens](#restoring-a-brightened-window-while-opening-the-panel). A fast layer can still contain a stale image. |
| Why did typing stop? | [Menu shortcuts and focus](#input-and-focus), [Korean text](#korean-syllable-delivery) and [the first tray click](#switching-editors-during-startup). |
| How much memory stays in use? | [Two adjusted windows](#two-adjusted-windows-with-the-panel-hidden), [indicator allocations](#indicator-cost-and-timing) and [long sessions](#what-the-long-sessions-cover). See also [idle repaint costs](#idle-repaint-costs). |
| What happens in a meeting? | [Chrome capture](#what-chrome-captured) tested both surfaces and the indicator. Verify the receiving screen for a specific service. |
| Which work is experimental? | [Native panel comparison](#panel-alternatives), [separate dispatcher](#running-the-controller-on-a-separate-thread) and [filter trials](#discovering-foreground-windows). |
| How do I reproduce the findings? | [Hosted test instructions](#reproduce-on-a-separate-desktop) and [release criteria](#release-criteria). |

The [optimization follow-up](optimization/README.md) covers precision wheels, pause cleanup, panel reuse, worker notifications, multi-window refresh rates and the timing of real restore events. It also links the [QA manifest](optimization/manifest.json).

## Media Player in 0.1.4

Windows can put multiple application windows under a single ApplicationFrameHost process. The [0.1.4 code](https://github.com/meow-at-me/window-dimmer/tree/65389ca) looks up the content window when refreshing the panel. If it belongs to Microsoft Media Player, the row shows **Media Player** and the original window title. The outer frame remains the brightness target. A missing child falls back to the host. The icon comes from the locally installed package and can fall back to the executable icon or a generic window glyph.

The [Windows build](https://github.com/meow-at-me/window-dimmer/actions/runs/53273735953) passed 85 edge cases, including four checks for hosted windows. The [input run](https://github.com/meow-at-me/window-dimmer/actions/runs/53273746031) passed in both modifier orders and with the wheel shortcut off. On a separate PC, the downloaded MSI upgraded 0.1.3 to 0.1.4 in 11.38 seconds. The installed file matched the GitHub checksum. The Start menu shortcut and sign-in preference stayed intact. One process ran in the tray after a background start.

A read-only check on the PC found the player's content window under its outer frame. In an isolated copy of the panel, the installed 40-pixel icon loaded and the player slider moved to 95% while a second row stayed at 100%. Changing the title, reordering the rows, switching to dark mode and recovering from a damaged icon also worked. This test did not apply brightness to a playing video in the Windows Media Player app.

The [first application run](https://github.com/meow-at-me/window-dimmer/actions/runs/53273740900) missed two timing checks during the last Edge video trial. One unadjusted interval had no report. At 125%, the latest submitted frame was 330 ms old, over the 325 ms limit. All three trials passed on an [unchanged repeat](https://github.com/meow-at-me/window-dimmer/actions/runs/53274166661). These checks use a browser video and title reports. They do not establish whether the user saw a pause. Office was unavailable or already open and was skipped.

## What changed in the candidate

The [earlier application diff](https://github.com/meow-at-me/window-dimmer/compare/f348f3c...659df16) under `src/` and `ui/` adds 235 lines and removes 97 across 13 files, including version numbers. The package references stay the same. The test suite, instrumentation and alternative renderers run from separate projects or temporary source copies.

- A hidden layer gets a chance to follow its target immediately on a restore, show, foreground or location event. The normal queue still handles stacking changes and the 260 ms recovery check remains in place.
- Minimizing stops the brightening timer. An unchanged source rectangle can resume without resizing the magnifier or binding the source again. Resetting a window still clears its source.
- A tray launch defers the full panel. The native indicator reuses fonts and its current drawing surface, schedules one hide deadline per burst, and releases its bitmap on hide. The panel sends only changed slider levels to WebView2.
- New profiles start with **Ctrl + Shift** for the wheel. Saved shortcuts survive an upgrade.
- The mouse hook queues each accepted adjustment at normal dispatcher priority and returns immediately. It does not wait for a paint or for the brightness operation to finish.
- [The panel fix](https://github.com/meow-at-me/window-dimmer/commit/d726ddd) keeps the newest slider edit visible until the app replies with the applied level.
- An adjustment rechecks clipping even if the window has kept the same size. A shortcut refresh leaves an active capture warning visible.
- The panel records the foreground window at the start of a tray request. Its Escape handler retains only the current action when the window list changes.

## What changed on screen

The [integrated comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53091290663) built version 0.1.2 and [candidate 34b27fd](https://github.com/meow-at-me/window-dimmer/commit/34b27fd) on one runner. The table reports medians. Each restore timing has 50 trials. Each color test has 30. The first brightening is one direct call to `Set(125)` per build, after controller preparation and the wheel and movement tests. It excludes application startup and the time to deliver the first mouse input. The subsequent brightening median uses 11 calls, resetting after each one.

| Test | 0.1.2 | Experimental |
| --- | ---: | ---: |
| 125% visible to aligned | 33.46 ms | 3.38 ms |
| 125% restore request through DWM | 63.61 ms | 31.37 ms |
| 125% first mismatch, unchanged content | 30/30 | 1/30 |
| 125% first mismatch, changed content | 30/30 | 21/30 |
| 50% first mismatch, both series combined | 1/60 | 0/60 |
| 50% restore request through DWM | 15.29 ms | 15.43 ms |
| Continuous adjustments through DWM, 20 trials | 16.28 ms | 16.30 ms |
| First brightening through DWM | 96.17 ms | 128.73 ms |
| Repeated brightening through DWM, 11 trials | 65.94 ms | 66.94 ms |

At 125%, the changed-content series showed the unadjusted color 3 times and an unexpected color 18 times. The longest interval from the first identifiable sample to the first correct color in that series was 62.95 ms. A [previous comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53088504326) saw 2 errors in 30 changed-content restores, with a correction taking up to 74.89 ms. An [earlier two-gray test](https://github.com/meow-at-me/window-dimmer/actions/runs/53086777121) saw a mixed color 11 times in 30 trials. One example was 144 instead of 160 after the source changed from 96 to 128. This matches mixing the new gray with the previous brightened image. Error counts vary by run. The earlier test used a different sequence of grays, so these fractions cannot establish a trend.

The [stage trace](https://github.com/meow-at-me/window-dimmer/actions/runs/53088933293) shows where time goes. In the warmed trials, resizing the native child took about 17–19 ms. Binding a source took another 31–48 ms. Setting opacity, verifying protection and moving the host were usually under 2 ms combined. A first paint can add further delay after the layer is positioned.

A [same-desktop repeat with marked pixels](https://github.com/meow-at-me/window-dimmer/actions/runs/53106209945) ran identical tests against 0.1.2 and the candidate. The protected 125% restore median through DWM was 63.59 ms in 0.1.2 and 31.73 ms in the candidate. At 50% the medians were 15.40 and 15.42 ms.

| First marked observation | 0.1.2 | Candidate |
| --- | ---: | ---: |
| Wrong first color after a changed 125% restore | 30/30 | 16/30 |
| Median time from restore to correct stripe at 125% | 151.67 ms | 110.95 ms |
| Wrong first color when revealing a changed 125% window | 60/60 | 58/60 |
| Wrong first color at 50% or 100% on reveal | 0/120 | 0/120 |
| Wrong captured reference on protected reveals at 50% and 125% | 0/24 | 0/24 |

All 16 incorrect restores in the candidate matched the new source mixed with its previous copy. The interval to the first correct sample reached 76.57 ms. The older build lost the marker during 29 restores, so a direct comparison of this interval would omit most of its errors. On reveal, the candidate picked up a signature consistent with the black cover in 29 trials and the enhanced gray cover in 29 more. These local observations used a synthetic layer with exclusion bypassed. Protected checks measured the original source through capture and could not inspect the local layer.

The [repeat after correcting region handling](https://github.com/meow-at-me/window-dimmer/actions/runs/53110142104) compared 0.1.2 with [659df16](https://github.com/meow-at-me/window-dimmer/commit/659df16) on one more desktop.

| Latest comparison | 0.1.2 | Candidate |
| --- | ---: | ---: |
| 50% restore through DWM, median of 50 | 15.24 ms | 15.43 ms |
| 125% restore through DWM, median of 50 | 63.65 ms | 31.66 ms |
| Continuous adjustment through DWM, median of 20 | 16.29 ms | 16.34 ms |
| First brightening through DWM, one observation | 96.85 ms | 111.65 ms |
| 125% changed restore, wrong first stripe | 30/30 | 10/30 |
| 125% changed restore to first correct stripe, median | 156.61 ms | 109.06 ms |
| 125% reveal, wrong first stripe | 60/60 | 60/60 |
| 50% and 100% reveals, wrong first stripe | 0/120 | 0/120 |
| Protected 50% and 125% reveals, wrong capture | 0/24 | 0/24 |

The ten incorrect restores took up to 93.09 ms from the first incorrect stripe to the first correct one. Both builds passed all 30 changed restores at each of 50% and 100%. At 125% the candidate still showed the black cover signature 30 times and the enhanced gray cover signature 30 times on reveal. This fails the visual requirement even though the timing and capture measurements completed.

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

A [repeat with timer setup moved after showing](https://github.com/meow-at-me/window-dimmer/actions/runs/53090239767) recorded 27 wrong first samples out of 120 at 125% with the candidate, 4 with the early repaints and 1 with setup moved later. That last option also had an early original sample at 50%. Its original timing loop reported p95 waits of 173.83 and 157.39 ms. None passed both orders.

The [independent timing trial](https://github.com/meow-at-me/window-dimmer/actions/runs/53090583098) moved the observer off the UI thread and spaced restores 85 ms apart. Each timing covers 80 protected restores at 125% per pass. The color counts come from separate runs of the same marked fixture. An early paint looked promising on this machine, but it did not eliminate errors across machines and its median wait through DWM increased by about one refresh interval.

| Path | First color mismatches at 125% | Median request through DWM, forward / reverse | p95, forward / reverse |
| --- | ---: | ---: | ---: |
| Candidate | 21/120 | 31.83 / 31.87 ms | 47.08 / 47.76 ms |
| Three early repaints | 0/120 | 47.18 / 47.50 ms | 63.09 / 63.41 ms |
| Single extra repaint | 3/120 | 47.34 / 47.38 ms | 78.45 / 64.57 ms |
| Start timers after showing | 2/120 | 47.22 / 47.36 ms | 77.86 / 63.37 ms |

### Which image was late

One gray sample can hide a stale image. When the gray changes from 64 to 128, combining the new value with the earlier doubled value also gives 128. The new test flips a pair of black and white marks in the source. At 125%, a fresh unadjusted source has marks 0 and 255, while a new source blended with the previous brightened image has marks near 64 and 191. The reader takes both marks, the gray and fixed references from the same 31-pixel line.

The [first comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53100617826) and [repeat with the fixed black mark painted last](https://github.com/meow-at-me/window-dimmer/actions/runs/53100980074) each ran forward and backward on one desktop. Each count below includes 60 changed-content restores at 125%. The final column comes from separate protected timing trials on the second desktop.

| Path | First comparison, wrong first sample | Repeat, wrong first sample | Request through DWM, medians in both orders |
| --- | ---: | ---: | ---: |
| Candidate | 26/60 | 27/60 | 31.79 / 31.78 ms |
| Move the next background timer tick to the first opportunity | 6/60 | 1/60 | 47.34 / 47.27 ms |
| Three early repaint requests | 0/60 | 1/60 | 47.26 / 46.78 ms |

All 53 wrong first samples in the candidate matched a new source blended with an old brightened copy. In the repeat, six looked like an unadjusted window by gray alone. Neither early repaint strategy passed both comparisons. Both cost about one additional refresh interval on this virtual desktop. A zero in the log's `wrong-after-flush` field means no further wrong reading started after a second worker finished its composition wait. That worker can start late. These samples cannot count the physical frames a user would see.

### Repainting immediately after showing a retained layer

The [first show-time comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53103503372) left the original source binding intact. Each test build requested one additional paint after the host became visible. The order was reversed for the second pass. Protected timings came from the independent observer. Pixel timings include reading back the marked stripe on a virtual desktop.

| Request | Wrong initial color at 125% | Through DWM, median in each order | First correct stripe, median in each order |
| --- | ---: | ---: | ---: |
| No additional paint | 29/60 | 31.78 / 31.85 ms | 109.14 / 108.97 ms |
| Invalidate immediately | 1/60 | 47.24 / 47.25 ms | 127.06 / 126.78 ms |
| Redraw synchronously | 3/60 | 47.14 / 47.27 ms | 127.04 / 127.14 ms |
| Queue one background invalidation | 0/60 | 47.22 / 47.12 ms | 127.06 / 125.23 ms |

The queued variant passed the color checks on this machine. It also added about 15 ms to the median protected composition wait. Independent timing from visible target to aligned layer stayed close to 2.2 ms with all four paths. An aligned layer can still contain an earlier image.

On a [second desktop](https://github.com/meow-at-me/window-dimmer/actions/runs/53104982002), the queued request missed 1/60 first samples at 125%. Its protected DWM medians were 47.38 and 47.35 ms versus 31.79 and 31.71 ms without the extra paint. The immediate and synchronous requests missed 4/60 and 0/60 at 125%, respectively. The synchronous option also missed two samples at 50%. All three variants remain rejected.

### How often to repaint

The [repaint and resize trials](https://github.com/meow-at-me/window-dimmer/actions/runs/53090753265) tested a stationary window whose text and gray patches change. All five builds failed at least one color check.

| Change | Observation | Decision |
| --- | --- | --- |
| Keep the child surface at the last size on reset, clear the old source | Repeated boost medians fell from 67.42 / 81.59 ms to 48.32 / 48.22 ms. There were 13 wrong first samples in 60 restores at 125%. | Keep the small cleared surface for now. Retaining a large surface needs a memory and cross-window privacy check. |
| Bind the source before resizing | Repeated boosts took 98.21 / 112.38 ms at the median. | Reject. |
| Double the steady refresh interval from 33 to 66 ms | The first read missed the new gray in 2 and 5 out of 32 changes versus 1 and 0 for the candidate. There were 29 first-color errors in 30 changed-content restores at 125%. | Keep 33 ms. |
| Suppress periodic repaints | Both passes timed out on the first stationary gray change. The live text check reported 7,044 mismatched RGB channel values. | Reject. A lower CPU reading is meaningless if the text stops updating. |

### Returning through 100%

The [bounded reuse trial](https://github.com/meow-at-me/window-dimmer/actions/runs/53101073701) detached the previous source and kept the child dimensions eligible for the same window for up to 300 ms. The cap was 262,144 pixels. The idle cleanup timer can run late, so retained memory may outlive eligibility. The protected timings below are medians over ten adjustments in each order.

| Request through DWM | Candidate, forward / reverse | Bounded reuse, forward / reverse |
| --- | ---: | ---: |
| Same small window after one composition wait | 96.44 / 109.57 ms | 61.93 / 60.59 ms |
| Same small window after an 80 ms pause and composition wait | 79.99 / 67.61 ms | 51.41 / 51.76 ms |
| Reset window A and immediately apply to B, both calls included | 144.68 / 146.30 ms | 158.00 / 160.69 ms |

The separate color trials caught a bad transition after 80 ms and another during a direct switch between windows on the second pass of bounded reuse. The test rejects a missing reference, a third color or a regression after the correct color. These two observations cannot identify a particular old image. This optimization was rejected.

## Input and focus

The [input order test](https://github.com/meow-at-me/window-dimmer/actions/runs/53089352511) ran the packaged executable and a separate editor. Pressing Shift first, then Alt, scrolling and releasing Alt first led the editor into its system menu. The same sequence opened the menu with the wheel feature off. The editor stopped accepting the test text until the watchdog ended the trial. This explains one reproducible interruption. It does not identify every cause of typing lag in another application.

If you have this problem, select **Settings → Mouse wheel → Ctrl + Shift** or **Off**. Avoid pressing Shift followed by Alt, even with the feature off. The keyboard shortcuts and sliders work independently. The input suite sends generated text to a disposable editor on isolated GitHub-hosted runners only.

In the [controlled repeat](https://github.com/meow-at-me/window-dimmer/actions/runs/53090083349), both Ctrl/Shift orders preserved focus and all 1,116 characters, including 36 during setup and 60 after each of 18 changes. During another 20 background restores per order, 80 more characters arrived in order in the focused editor. Maximum time from injection to the editor's change notification was 5.53 ms with Ctrl first and 3.10 ms with Shift first. The maximum wheel-to-native-level times in those phases were 47.66 and 77.26 ms. Neither metric includes physical display refresh. The wheel-off control passed the wheel through without displaying an indicator.

An [earlier repeat](https://github.com/meow-at-me/window-dimmer/actions/runs/53089715986) stopped before the last reset because the runner terminal covered the second window. Holding both fixtures above the terminal let the test verify that both returned to 100% with no visible replacement layers. The test never returns focus to the editor to hide a focus change.

### Switching editors during startup

The [typing check](https://github.com/meow-at-me/window-dimmer/actions/runs/53106601735) sent 300 ordered letters and digits to another process over 15 seconds per configuration, starting two seconds before requesting a panel. The editor was unadjusted. Both the default shortcut and disabled wheel delivered 300/300 with no focus loss. During startup, the longest delay from a guarded input batch to the editor’s text change was 1.54 ms with the shortcut and 1.27 ms without it. The panel reached the first ready notification 7.76 and 6.24 seconds after the request. The request used the second-launch signal. That path never asks to activate the panel.

The [tray check](https://github.com/meow-at-me/window-dimmer/actions/runs/53107595865) found a different problem. The [earlier lazy-loading prototype](https://github.com/meow-at-me/window-dimmer/commit/ae3c710) sampled the foreground **after** constructing the first panel. This comparison used two experimental builds. When the test switched from editor A to B during construction, the older code activated the panel and B lost focus. The fix remembers A when the tray callback begins. It only requests activation if that window is still in front.

A [fresh-profile repeat](https://github.com/meow-at-me/window-dimmer/actions/runs/53107893813) reversed the order. The older code again took focus. The fix kept focus in B in both runs, with zero foreground events for the application. Without an editor switch, the panel activated as intended on every run. A test-only signal invoked the tray handler in a packaged background process. Both editors were in another process. The fixture paused creation, granted both builds the same foreground permission, and checked the visible WPF panel, focus through the first WebView2 state and a normal quit. This reproduces a switch during the callback, without physically clicking the taskbar.

### Wheel scheduling

Two experiments alternated the original and proposed priorities in the order original, proposed, proposed, original. Each used a newly launched packaged app for every trial. The [first comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53090418731) lowered p95 wheel-to-level time with two stationary brightened windows from 51.62 and 49.26 ms to 33.04 and 33.01 ms. A [second comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53090877716) added rapid wheel bursts interleaved with text. All four trials preserved the text, all 20 burst endpoints and the middle-click reset.

| Second comparison, p95 | Original, first / last | Normal priority, middle two |
| --- | ---: | ---: |
| Wheel to native level, two boosted windows | 79.04 / 79.39 ms | 32.89 / 47.69 ms |
| Wheel to native level during background restores | 49.55 / 63.07 ms | 47.97 / 46.29 ms |
| Last notch in a burst to the final level | 78.27 / 93.76 ms | 61.87 / 63.16 ms |
| Editor character during background restores | 1.58 / 1.48 ms | 1.42 / 1.44 ms |

The candidate uses normal dispatcher priority based on these observations. The wheel callback still posts asynchronously. Large bursts can exceed one refresh interval. Checking the level reads native opacity and geometry, so these figures do not say when the last pixel changed.

The [packaged build after integration](https://github.com/meow-at-me/window-dimmer/actions/runs/53091273687) passed both Ctrl/Shift orders and the wheel-off control. Each enabled trial delivered 1,116 ordered characters, 80 more during wheel adjustments, 80 during concurrent restores and 112 during rapid bursts. The largest delay from a generated character to the editor notification during simultaneous restores was 4.20 ms. Wheel-to-level p95 in that phase was 33.45 and 34.01 ms. The last rapid notch took up to 64.41 ms. Both windows returned to 100% with no remaining visible layer. This covers generated letters and numbers in a Windows text box. Korean IME composition and physical devices need separate testing.

### Korean syllable delivery

A [first run](https://github.com/meow-at-me/window-dimmer/actions/runs/53102639560) sent 80 precomposed Korean syllables with each modifier order during adjustments and restores. Both complete strings arrived in order. The longest delays to the editor's text-change notification were 62.80 and 61.24 ms. An [initial control run](https://github.com/meow-at-me/window-dimmer/actions/runs/53102986536) stopped in one VM before sending a wheel event because the pointer had not reached the intended fixture.

The [repeat with verified pointer positioning](https://github.com/meow-at-me/window-dimmer/actions/runs/53103389230) measured the first Korean character before any brightness layers were active. The background app and its shortcuts were already running. The sequence with concurrent restores was repeated twice on each VM.

| Wheel modifier order | Without layers, first syllable | Without layers, slowest subsequent syllable | During restores, received | During restores, slowest |
| --- | ---: | ---: | ---: | ---: |
| Ctrl then Shift | 55.60 ms | 8.85 ms | 160/160 | 3.29 ms |
| Shift then Ctrl | 58.85 ms | 9.24 ms | 160/160 | 5.20 ms |

Both runs retained focus and also passed the rapid wheel bursts. A slow first syllable occurred without an active effect. The test cannot separate editor initialization from other first-use costs. It injects complete Unicode syllables. It does not exercise Korean IME composition or physical keys.

A [separate repeat](https://github.com/meow-at-me/window-dimmer/actions/runs/53104024660) again delivered all 320 syllables during restores, with a maximum of 6.28 ms in that phase. Each of its three VMs reported a single loaded keyboard layout. None had an active or loaded Korean layout. The initial Korean character without an active layer took 68.85–70.52 ms.

### Rapid slider changes

The [first WebView2 run](https://github.com/meow-at-me/window-dimmer/actions/runs/53101455522) exposed a lost adjustment. From 100%, two right arrows 12 ms apart generated 105% and 105%. The second key used a value that had already fallen behind the user's input. Five of seven sequences ended with an incorrect command list or level. The test dispatches keyboard events inside the actual panel, independently of the global shortcut hook.

The [paired slider checks](https://github.com/meow-at-me/window-dimmer/actions/runs/53101724713) compared the original and modified UI in that order on the same VM for each test. The modified panel numbers outgoing level changes. Each row keeps its latest preview until the host's reply covers that change. A rejected edit can return the real level even with an empty list of changes.

| Check | Before | After |
| --- | --- | --- |
| WebView2 arrow sequences | 2/7 correct | 7/7 correct |
| Delayed mock replies in Edge | 2/7 correct | 7/7 correct |
| Packaged panel, 11 gestures | One observed reversal during a rapid 125% to 50% drag | No observed reversals |

The packaged test uses Windows input and compares UI Automation readings with the native layer and its capture protection. The test holds each final target for at least 500 ms. No UI Automation change notifications arrived in this run, so a brief reversal between polls could be missed. From the first injected gesture to detecting 125% on the first adjustment took 83.00 ms with the modified panel. This is a single observation of the native layer. It excludes final pixel presentation. A quick response from the slider cannot remove a delay in the Windows brightness effect.

The [integrated repeat](https://github.com/meow-at-me/window-dimmer/actions/runs/53102107984) again passed 7/7 arrow sequences and 7/7 delayed response cases. Both builds passed the gestures on that machine. In that pair the first 100% to 125% gesture reached the native level in 95.29 ms before and 110.14 ms after. The corresponding UI readings were 111.26 and 59.85 ms. These single observations show why a smoother control is insufficient evidence of a faster visible brightness change.

The [comparison with explicit completion checks](https://github.com/meow-at-me/window-dimmer/actions/runs/53102781430) confirmed all 25 scenarios ran in both builds. The earlier panel again passed only 2/7 keyboard sequences and 2/7 delayed reply cases. The updated panel passed all 25.

An [additional WebView2 check](https://github.com/meow-at-me/window-dimmer/actions/runs/53102633417) exercised two rows, a quick return to 100%, an unchanged reset with no level delta, a simulated capture protection failure, external adjustments, hide and reopen, and a command with a retired row ID. The real host discarded the denied layer and returned the row to 100% with a warning. Both rows and their percentage buttons finished in sync. This test observed two replies for the two-row edits. The mock tests assume ordered responses and do not simulate transport loss.

### Regions and capture warnings

The [earlier region test](https://github.com/meow-at-me/window-dimmer/actions/runs/53110069999) replaced a window’s clipping region without resizing it. Immediately adjusting the level showed three failures before the next background check. The layer could extend outside a smaller region, remain over an empty region, or cover too little after the window returned to its full rectangle. The adjustment path now checks the current region even when the dimensions have stayed constant. The [integrated checks](https://github.com/meow-at-me/window-dimmer/actions/runs/53110114798) passed all three cases before the repair timer ran. The same run passed the text capture and upgrade checks.

In a [separate negative control](https://github.com/meow-at-me/window-dimmer/actions/runs/53110075636), the panel lost a capture refusal warning after a successful shortcut refresh. The layer had already been discarded. The [updated test](https://github.com/meow-at-me/window-dimmer/actions/runs/53110120603) kept the warning visible until a later successful adjustment. Both controls were performed on the experimental branch.

The [packaged input repeat](https://github.com/meow-at-me/window-dimmer/actions/runs/53110131015) retained editor focus and the full sequence of 1,116 letters and digits with each modifier order. The separate disabled-wheel check passed the wheel through to the editor. These checks used a synthetic desktop.

## Stress and responsiveness

The [region-fix stress run](https://github.com/meow-at-me/window-dimmer/actions/runs/53110125677) completed 500 restores per level, 10,000 correct wheel callbacks and 1,000 foreground switches. It then failed the full-panel readiness check under a 32 MiB managed heap limit, before the panel cycles began. The output does not identify whether the recovery UI appeared. The 125% DWM restore median was 31.66 ms, p95 was 47.75 ms and the maximum was 63.58 ms. Continuous adjustment took 16.30 ms at the median. The wheel test allocated 1,130 bytes per input, including the harness.

A [repeat on a fresh runner](https://github.com/meow-at-me/window-dimmer/actions/runs/53110531476) completed the same checks, including all 500 panel reopens. Its 125% restore median was 31.73 ms, p95 was 47.73 ms and the maximum was 63.64 ms. The 50% median was 15.41 ms. Continuous changes took 16.29 ms at the median and the first boost took 111.23 ms. All 10,000 wheel callbacks completed with the expected levels and all 1,000 foreground changes preserved focus. Full-panel startup under this limit remains intermittent.

The [split workload](https://github.com/meow-at-me/window-dimmer/actions/runs/53089357658) retained the level, layer identity and capture exclusion on 500 restores at each brightness. The 125% request-through-DWM median was 31.62 ms, p95 was 47.88 ms and the maximum was 157.54 ms. At 50% the corresponding times were 15.25, 32.18 and 127.67 ms. The continuous wheel test over 200 trials measured 16.33 ms median and 16.62 ms p95 through DWM. The first boost took 96.70 ms.

All 10,000 synthetic wheel adjustments reached the intended level. Each callback took 0.32 ms at the median and 0.53 ms at p95, including hit testing and the indicator. The GDI object count stayed at 8 in that loop. The run also passed 1,000 programmatic foreground switches, 500 rapid WebView2 panel cycles, up to 50 simultaneous dimmed windows and pause/resume with three boosted windows. Directed messages, real Windows input injection and physical keyboard operation are different tests.

After changing wheel scheduling, the [integrated stress run](https://github.com/meow-at-me/window-dimmer/actions/runs/53091285406) passed the same checks. The 500 protected restorations per level measured 15.44 ms median at 50% and 31.63 ms at 125% through DWM. Continuous adjustments measured 16.32 ms median and 16.50 ms p95. The first prepared boost took 112.10 ms in one observation and the 11 subsequent boosts took 66.03 ms at the median. This misses the 33 ms first-boost target.

An [earlier combined stress job](https://github.com/meow-at-me/window-dimmer/actions/runs/53086783176) timed out. A [controlled reproduction](https://github.com/meow-at-me/window-dimmer/actions/runs/53090088730) dimmed and reset 50 overlapping windows before brightening three of them with a 32 MiB managed heap. On the second boost the older test's `DoEvents` call failed to return within ten seconds. That trial never reached the callback measurements. A separate run using the application's dispatcher reached all three windows and processed 120 callbacks in order. From submission on a different thread to checking the applied level, the median was 16.59 ms, p95 was 28.17 ms and the maximum was 40.62 ms. These figures exclude the mouse hook, indicator and pixel presentation.

The [stress repeat after the panel fix](https://github.com/meow-at-me/window-dimmer/actions/runs/53102153471) measured medians of 15.34 ms at 50% and 31.41 ms at 125% over 500 restores each. At 125%, p95 was 47.77 ms, p99 was 125.72 ms and the maximum was 157.83 ms. Continuous adjustments measured 16.28 ms at the median and 16.48 ms at p95 over 200 trials. The first prepared boost took 112.05 ms. The [packaged input repeat](https://github.com/meow-at-me/window-dimmer/actions/runs/53102140651) passed both Ctrl/Shift orders and the disabled control.

### Resuming the hidden panel

A [WebView2 receiver probe](https://github.com/meow-at-me/window-dimmer/actions/runs/53108383046) found 24 nonempty full window lists for 12 quick reopens. Reloading the model and resuming the browser each sent the same titles, icons and levels. The updated panel sends the full list when it resumes the browser. Hiding still sends a separate empty list. The native recovery panel keeps its existing refresh path.

The [reopen comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53108645638) changed one level to alternate between 70% and 75% while hidden and left a second at 95%. The test checked the message and the rendered slider and percentage on each row. Both groups delivered exactly one current list per reopen with no panel activation.

| Delay before reopening | Lists / reopens | Managed bytes per call on the UI thread | Synchronous open, median / maximum |
| --- | ---: | ---: | ---: |
| 200 ms, before | 24/12 | 16,892 | 5.44 / 6.59 ms |
| 200 ms, after | 12/12 | 14,630 | 2.69 / 7.87 ms |
| Immediate, after | 12/12 | 13,188 | 2.38 / 3.13 ms |

The two-row fixture used text without application icons. The time covers the synchronous host call alone. The slower maximum in the second row and separate VMs limit conclusions about end-to-end speed. The [full checks](https://github.com/meow-at-me/window-dimmer/actions/runs/53108650618) and [repeat stress run](https://github.com/meow-at-me/window-dimmer/actions/runs/53108655502) also passed. The latter recorded 500 rapid reopens, 10,000 correct wheel callbacks, 1,000 foreground switches, 16.29 ms median continuous adjustments through DWM and a 111.37 ms first boost. The protected 125% restore took 31.66 ms at the median and 47.65 ms at p95. Color correctness remains a separate requirement.

### Indicator cost and timing

The [first run](https://github.com/meow-at-me/window-dimmer/actions/runs/53106111785), [repeat](https://github.com/meow-at-me/window-dimmer/actions/runs/53106487051) and [integrated check](https://github.com/meow-at-me/window-dimmer/actions/runs/53107005932) each tested 10,000 calls in batches of 100, then reversed the variant order. The control already reuses fonts and a bitmap. It is the experimental code before the timer and drawing changes, **not** 0.1.2.

| Integrated build, both orders | Managed bytes per display call | Total display time for 10,000 calls |
| --- | ---: | ---: |
| Control | 849–850 | 3.16–3.67 s |
| Reuse the hide timer until the deadline | 409–410 | 3.03–3.24 s |
| Reuse the brush and path within a draw | 689–690 | 3.13–3.15 s |
| Both changes | 249–250 | 3.01–3.02 s |

The combined change reduced managed allocations per call by about 70%. Display calls exclude the message pump between batches and the later timer tick. This does not measure total app memory. In the integrated check, both themes at three scales produced the same six pixel checksums as the control. The combined indicator hid 965–982 ms after the last adjustment. The tests also verified click-through, foreground ownership, exclusion and graphics object cleanup.

The [integrated stress run](https://github.com/meow-at-me/window-dimmer/actions/runs/53107017403) measured 1,130 bytes per wheel callback including the harness, down from 1,730 in the earlier heap comparison. The 10,000 callbacks took 0.30 ms at the median and 0.44 ms at p95. All 1,000 foreground switches and 500 rapid panel cycles completed. Across 500 restores at 125%, the DWM median was 31.42 ms, p95 was 53.85 ms, p99 was 62.95 ms and the maximum was 70.35 ms. During 200 continuous changes the DWM median was 16.29 ms and p95 was 16.53 ms. The first boost took 96.51 ms through DWM. These timings do not establish when the color was correct.

### What the long sessions cover

The [four-hour sessions](https://github.com/meow-at-me/window-dimmer/actions/runs/53086103655) use [the earlier harness](https://github.com/meow-at-me/window-dimmer/blob/1bca676/tests/Stress.cs#L69-L112). The renderer matches the integrated build. The [later region fix](https://github.com/meow-at-me/window-dimmer/commit/659df16) also checks the target’s region on every direct adjustment. Other later changes affect the wheel shortcut, its dispatch priority, the indicator, panel activation and replies to the panel. The long sessions call the controller directly and do not exercise those paths.

Each runner has two synthetic windows. Every ten seconds the first alternates between 50% and 55% or between 125% and 130%. Every sixth cycle pauses both windows for one second. The harness checks the first layer's handle, visibility and capture exclusion, the second window's stored level of 75%, the tracked count and warnings. It samples GDI and USER object counts against a threshold of 20 above the starting value. Private commit covers the entire harness process, including the synthetic windows. It is a different measure from the packaged app's private working set.

Each four-hour session completed 1,417 cycles and passed the checks in that build. Each process yielded 50 resource samples.

| Workload | Private commit at start / 122 min / finish | Managed heap at finish | Process handles, start → finish | GDI range | USER range |
| --- | ---: | ---: | ---: | ---: | ---: |
| Dim | 15.0 / 31.0 / 31.1 MiB | 15.0 MiB | 339 → 333 | 26 | 29–30 |
| Brighten | 14.7 / 95.7 / 96.1 MiB | 21.6 MiB | 343 → 341 | 26 | 29 |

**Memory remains a concern during brightening.** Private commit was already 95.5 MiB by minute 107 and changed little thereafter. The sampled managed heap fell from 77.3 to 1.5 MiB around that point and from 77.8 to 1.7 MiB around minute 214. That pattern is consistent with garbage collection. This version of the test did not count collections or identify retained objects, so it cannot settle whether there is a memory leak.

The [shorter integrated test](https://github.com/meow-at-me/window-dimmer/actions/runs/53091285406) also checks both layers' bounds, opacity, identity and capture exclusion, hiding during pause and cleanup on reset. Those extra checks apply only to the shorter test.

### Idle repaint costs

The [two-timer comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53111297239) replaced the 33 ms WPF timer with [SetTimer](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-settimer) on the layer window in a temporary build. The immediate redraw on alignment stayed in place. [KillTimer](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-killtimer) leaves queued messages behind, so each restart used a new ID. [WM_TIMER](https://learn.microsoft.com/en-us/windows/win32/winmsg/wm-timer) has low priority. Fewer repaints could make an allocation result look better while making a moving window look worse.

Each VM ran the WPF control, then the native timer, then both in reverse order. One VM measured the controller process with a separate target process. Each trial allowed 450 ms to settle before each measurement, recorded 32 seconds of stationary 125% content and used six seconds per other state. Paint frequency counts queued messages for the magnifier child. It cannot show when a displayed pixel changed. The second VM measured changing pixels and restores, and checked capture separately.

| 125% measurement, first / second pass | WPF | Win32 |
| --- | ---: | ---: |
| Managed bytes allocated per second | 13,087 / 13,061 | 2,002 / 2,001 |
| Magnifier paint messages per second | 21.13 / 21.09 | 21.16 / 21.21 |
| Longest interval without a paint message | 63.51 / 63.55 ms | 61.65 / 61.47 ms |
| CPU, percentage of one core | 1.37 / 0.98 | 0.83 / 1.42 |
| Stationary change to sampled color, median of 32 | 63.46 / 63.41 ms | 63.27 / 63.29 ms |
| Protected restore through DWM, median of 50 | 31.64 / 31.64 ms | 31.61 / 31.73 ms |
| Changed restore, first stripe incorrect | 16/30 and 12/30 | 16/30 and 5/30 |

**Keep the Win32 timer experimental.** It reduced the measured allocation rate by about 85% at a similar paint frequency. The CPU result changed direction between passes. The Win32 variant added 2,362 bytes of C# source and used one extra USER object during brightening. Neither implementation recorded a collection in the timed intervals. These short trials cannot predict private memory after four hours. They also leave the timer failure path untested. A failed periodic redraw could leave the previous image visible until the layer is checked again.

While minimized or hidden, both versions stopped sending paint messages to the magnifier. The Win32 layer received zero timer messages during those intervals and after reset. Both resumed at about 21 paints per second. All trials retained focus, passed their layer checks and reproduced the original text capture at five levels. Both versions passed all marked 50% and 100% restores. At 125%, both failed the first-color requirement in both orders.

## Memory, startup and panel choices

Private working set is resident memory unique to a process. The measurements sum the host and its WebView2 children. Private committed memory is tracked separately in the logs. Each memory value below is a snapshot. Startup is the median of three launches to a visible, enabled slider.

| [Packaged application](https://github.com/meow-at-me/window-dimmer/actions/runs/53091279867) | Tray | Panel open | Hidden 3 s | Hidden 50 s | Launch | Quick reopen |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 0.1.2 | 12.4 MiB | 103.7 MiB | 92.1 MiB | 24.4 MiB | 1,284 ms | 70 ms |
| Candidate | 11.9 MiB | 96.4 MiB | 96.8 MiB | 24.4 MiB | 1,309 ms | 69 ms |

Open-panel resident memory fell by 7.3 MiB. Three seconds after hiding, the candidate used 4.7 MiB more. After 50 seconds the readings were equal. The candidate took 654 ms to reopen then, compared with 598 ms for 0.1.2. The same job verified the recovery panel, text, capture checks, saved shortcuts, installer upgrade and removal. An [earlier pair](https://github.com/meow-at-me/window-dimmer/actions/runs/53089722157) saved 13.0 MiB while open. Neither comparison showed a clear startup improvement.

The [repeat after integrating the slider fix](https://github.com/meow-at-me/window-dimmer/actions/runs/53102128530) also passed installer and recovery checks. The panel used 11.8 MiB less while open and 5.6 MiB more three seconds after hiding. Launch was 70 ms slower in this sample. This comparison includes all host changes since 0.1.2.

| Build | Tray | Panel open | Hidden 3 s | Hidden 50 s | Launch | Quick reopen |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 0.1.2 | 12.2 MiB | 107.1 MiB | 92.8 MiB | 24.3 MiB | 1,321 ms | 72 ms |
| d726ddd | 11.9 MiB | 95.3 MiB | 98.4 MiB | 24.2 MiB | 1,391 ms | 73 ms |

### Two adjusted windows with the panel hidden

The [first comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53103778358) used two synthetic windows with text, one at 50% and one at 125%. The [repeat](https://github.com/meow-at-me/window-dimmer/actions/runs/53104078152) verified the foreground, window identity, layer class, bounds, opacity, direction and capture protection after every 5% adjustment. Each machine ran both packages. VM A ran 0.1.2 first, VM B ran the candidate first. The following readings are from the repeat and include all WebView2 child processes.

| VM and build | Tray, no panel yet | Two adjusted, no panel yet | Panel open | Hidden 3 s | Hidden 50 s |
| --- | ---: | ---: | ---: | ---: | ---: |
| A, 0.1.2 first | 12.3 MiB | 14.5 MiB | 114.5 MiB | 103.4 MiB | 31.7 MiB |
| A, candidate second | 11.9 MiB | 13.9 MiB | 99.6 MiB | 99.6 MiB | 26.3 MiB |
| B, candidate first | 11.9 MiB | 13.1 MiB | 108.4 MiB | 109.2 MiB | 36.3 MiB |
| B, 0.1.2 second | 12.3 MiB | 14.2 MiB | 105.3 MiB | 93.3 MiB | 26.4 MiB |

The candidate used 0.6–1.1 MiB less in the two-window scenario before opening the panel. The first package to open the panel on each machine used more memory after closing it. Both packages dropped from seven processes to one between the two hidden samples. The first package also took 7,395 ms on A and 10,932 ms on B to report both enabled sliders at their correct levels. The second took 765 and 1,013 ms, respectively. These times start at the tray activation signal and include UI Automation and 40 ms polling. A quick reopen took 68–91 ms across the four trials. After 50 seconds hidden, reopening took 512–721 ms. Keep these measurements separate from cold process launch and the time to change a brightness level.

### Where the first open stalled

[Instrumented copies of both builds](https://github.com/meow-at-me/window-dimmer/actions/runs/53105122186) ran on separate new Windows VMs, with the 50% and 125% fixtures already active. Each machine ran its package twice. The host recorded timestamps in memory until exit. The controller column measures the asynchronous wait after the WebView2 controller request returned. The next two columns start at the host's tray activation callback. The final column comes from the external UI Automation observer, starting just before the signal.

| Build and process | Await controller | WPF show returned | First panel state posted | Both sliders available |
| --- | ---: | ---: | ---: | ---: |
| 0.1.2, first | 5,606 ms | 130 ms | 6,837 ms | 7,093 ms |
| 0.1.2, second | 250 ms | 145 ms | 609 ms | 793 ms |
| Candidate, first | 6,099 ms | 629 ms | 8,527 ms | 8,928 ms |
| Candidate, second | 437 ms | 252 ms | 1,025 ms | 1,208 ms |

Both builds spent several seconds awaiting the WebView2 controller on their first run. The candidate also spent 381 ms entering the WebView2 environment creation call before it showed the window. The older build made its first 401 ms environment request after showing the window. These observations locate delays in the application. They cannot isolate the effects of a new browser profile, virtualization and accessibility observation. A window becoming visible does not mean a slider is ready.

### Brightness input during the first panel open

The [startup comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53105808968) sent 40 alternating 125% and 130% requests to the active test window as the panel opened from the tray process. It directed hotkey messages to the listener, checked the applied layer and capture protection, and left UI Automation out of the first 12 seconds. The three builds ran on different fresh desktops.

| Environment creation | First change | Median | p95 | Slowest change | Private working set before adjusting |
| --- | ---: | ---: | ---: | ---: | ---: |
| At the first open, before showing | 421 ms | 13 ms | 122 ms | 421 ms | 12.1 MiB |
| After showing | 515 ms | 4 ms | 138 ms | 515 ms | 12.0 MiB |
| Prepare during tray startup | 40 ms | 13 ms | 47 ms | 266 ms | 13.3 MiB |

Starting earlier improved the first request on this desktop. It left a 266 ms stall near controller readiness. Delaying environment creation moved the work to a different point. Neither approach meets the responsiveness requirement. These timings measure the requested layer state. They exclude physical keyboard latency and display scanout.

### Running the controller on a separate thread

The [first comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53107161865) and [second comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53107899307) moved layer ownership and hotkeys to a dedicated Windows dispatcher in an experimental background build. The low-level mouse hook retained its own thread. Each entry represents the first launch on a fresh VM with the same 40 directed requests as above.

| Implementation | p95 delay | Worst delay | Two adjusted windows, panel unopened |
| --- | ---: | ---: | ---: |
| Current, run 1 | 138 ms | 612 ms | 13.1 MiB |
| Separate thread, run 1 | 25 ms | 30 ms | 14.1 MiB |
| Current, run 2 | 127 ms | 521 ms | 12.9 MiB |
| Separate thread, run 2 | 25 ms | 31 ms | 13.9 MiB |

Both packaged trials also passed ordered input with the two Ctrl/Shift orders and a disabled wheel. The [independent checks](https://github.com/meow-at-me/window-dimmer/actions/runs/53108112603) observed the actual native levels in order when a queued wheel event was followed by reset (95 → 100) or a slider assignment (95 → 125). The trial covered two simulated refusals after real capture protection on a hidden layer, shortcut settings, recovery, an adjustment while hidden, indicator protection and shutdown with a pending UI notification.

The cost test dispatched 10,000 changes in each of eight groups, half with repeated 16 ms UI stalls. All 80,000 reached the expected native level. With the UI responsive, the ordinary dispatcher used 1,145 and 1,146 managed bytes per operation at one and 50 targets. The separate thread used 2,404 and 3,754 bytes respectively. Process CPU for 50 targets rose from 1.44 to 2.94 seconds per 10,000 operations. This synthetic test includes the producer and observers. It measures owner dispatch and state copying, without a physical wheel or DWM completion. The prototype remains isolated.

A [stronger refusal test](https://github.com/meow-at-me/window-dimmer/actions/runs/53108705632) then found that the first prototype lost a notification. After a simulated capture refusal and immediate recovery before the UI processed messages, only the recovery arrived. The refused layer had been discarded. Both a subsequent success on the same window and a success on a different one reproduced the lost warning.

The [second prototype](https://github.com/meow-at-me/window-dimmer/actions/runs/53108741493) reuses two state dictionaries, exchanges them under a lock and no longer waits on the native thread to deliver a UI notification. It preserved refusal and recovery in order for both cases, passed both wheel-order checks and disposed the worker with a pending notification. It delivered every step of the synthetic cost test. With the UI responsive, it allocated 1,634 bytes per operation for either window count. This still exceeds the paired controls at 1,147 and 1,146 bytes. For 50 targets the application and harness used 1.81 seconds of CPU versus 1.17 seconds in the control.

A [packaged follow-up](https://github.com/meow-at-me/window-dimmer/actions/runs/53108747062) reached all 40 requested levels within 43 ms per step, then failed to verify two visible and enabled WebView2 sliders at the expected values within 25 seconds. The earlier trial did not log enough information to distinguish a recovery panel, a stale value or an accessibility failure. Counting the native steps alone would have hidden this result.

In the [next run](https://github.com/meow-at-me/window-dimmer/actions/runs/53109355706), the worker passed both launches. The original dispatcher failed the five-second check for the first 130% adjustment. This test cannot distinguish an undelivered message from a delayed callback or a layer that failed verification. The focus guard did not trip.

A [follow-up with extra value checks](https://github.com/meow-at-me/window-dimmer/actions/runs/53109630717) addressed an ambiguity in the 40-step test. Its last level equals its initial level. The new test then required the visible second slider and protected layer to follow 130%, 135%, 130% and 125% in sequence, with the first remaining at 50%. Both versions passed on both launches.

| First launch in the follow-up | First request | p95 | Maximum | Adjusted before opening | Hidden 50 seconds |
| --- | ---: | ---: | ---: | ---: | ---: |
| Current dispatcher | 488 ms | 107 ms | 1,312 ms | 13.2 MiB | 27.0 MiB |
| Second worker prototype | 2 ms | 31 ms | 35 ms | 14.1 MiB | 26.9 MiB |

Both trials started the app in the background. WebView2 was ready at different times on these machines. The delay measurements refer to active layer state, not the first correct displayed color. These successes do not resolve the earlier timeouts or establish the result for direct launches.

### Restoring a brightened window while opening the panel

The [initial trial](https://github.com/meow-at-me/window-dimmer/actions/runs/53109197162) lost the center hit check. In a [second trial](https://github.com/meow-at-me/window-dimmer/actions/runs/53109548974), the test found the WPF panel over the restored window. Both comparisons are incomplete. The next test placed the fixtures on the left, opposite the panel, and required the original frame and hit check through the composition wait.

The [unobstructed comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53109834140) restored the same 125% window 40 times per launch. Another window at 50% retained focus at each checkpoint. The first minimize happened before requesting the panel. Later requests maintained a visible interval after each restore. Each process opened the panel once and continued restoring after WebView2 became ready.

| Version and launch | First restore to alignment | Median time after observing the original frame until alignment | Median request through DWM and hit check | Longest request through DWM and hit check |
| --- | ---: | ---: | ---: | ---: |
| Current, first | 414 ms | 156 ms | 214 ms | 445 ms |
| Worker, first | 188 ms | 160 ms | 238 ms | 289 ms |
| Current, second | 139 ms | 160 ms | 215 ms | 347 ms |
| Worker, second | 180 ms | 162 ms | 240 ms | 286 ms |

These waits are much longer than the single-window restore test. The fixture here is a Windows Forms window. Its thread runs the message pump and samples the external app’s layer, including its handle, order, bounds, opacity, magnifier and capture protection. The source window returned to its original visible bounds in 1–2 ms at the median. These observations cannot tell when the first correctly colored frame reached a display. Even on this limited comparison, a second dispatcher alone did not remove the long waits.

An [independent observer on a second thread](https://github.com/meow-at-me/window-dimmer/actions/runs/53110402795) also saw long waits. On the first launch of the current build its alignment median was 163 ms and maximum was 695 ms. The source thread measured 162 ms and 708 ms. The slowest restore started 6,113 ms after the harness requested the panel. The app logged WebView2 controller readiness 6,675 ms after its activation callback. The two clocks started at different points, so these readings cannot establish overlap or causation. The second launch's observer median was 158 ms. The worker's first launch reached a 164 ms median, then failed the full-panel check. UI Automation found the native recovery view, three visible enabled sliders at 50%, 100% and 125%, and both expected layers intact. The second worker launch did not run. This establishes a recovery case for this trial only.

The [complete repeat](https://github.com/meow-at-me/window-dimmer/actions/runs/53110849543) used a separate VM for each implementation. Both threads measured the same 40 requests in each row. All three columns start at the restore request. The last includes the source thread's alignment wait, DWM synchronization and a center hit check. The observer checked the native layer without relying on the source window's message pump.

| Launch | Observer median / maximum | Source thread median / maximum | Through DWM and hit check, median / maximum |
| --- | ---: | ---: | ---: |
| Current, first | 163 / 453 ms | 162 / 453 ms | 212 / 470 ms |
| Current, second | 159 / 195 ms | 155 / 196 ms | 212 / 248 ms |
| Worker, first | 149 / 236 ms | 162 / 236 ms | 211 / 283 ms |
| Worker, second | 151 / 190 ms | 155 / 190 ms | 211 / 239 ms |

Both observers recorded similar delays. A separate worker still left a substantial wait. Each row covers a single panel opening. The test cannot identify exactly which requests overlapped startup. The results cover synthetic windows on a hosted desktop. They cannot establish a difference in physical display latency between implementations.

### Managed heap tuning

The [.NET memory conservation setting](https://learn.microsoft.com/en-us/dotnet/core/runtime-config/garbage-collector#conserve-memory) can trade smaller heaps for more collections and longer pauses. The [isolated comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53105499889) tested 0, 6 and 9 without changing the shipped configuration. Each input VM confirmed the selected runtime value, then completed 10,000 wheel callbacks, 1,000 foreground switches and 500 panel cycles. The packaged app ran separately in both orders.

| Setting | Managed heap after 500 cycles | Cumulative GC pause | Wheel callback p95 | 125% restore p95 | Packaged tray with two adjustments, forward / reverse |
| --- | ---: | ---: | ---: | ---: | ---: |
| 0, default | 35.5 MiB | 0 ms | 0.51 ms | 48.35 ms | 14.0 / 14.0 MiB |
| 6 | 19.9 MiB | 4.75 ms | 0.47 ms | 47.85 ms | 13.2 / 14.0 MiB |
| 9 | 2.1 MiB | 10.19 ms | 0.61 ms | 47.94 ms | 13.0 / 14.0 MiB |

The default process had yet to collect its heap at the last sample. The smallest reading followed a generation 2 collection. These snapshots include unreachable objects until the next collection. All three measured 1,730 allocated bytes per simulated notch including the test code. The comparison found no consistent reduction in packaged tray memory across both orders. Keep the default.

An [initial combined run](https://github.com/meow-at-me/window-dimmer/actions/runs/53104418207) timed out during foreground switching. A [diagnostic repeat](https://github.com/meow-at-me/window-dimmer/actions/runs/53104976321) completed the first workload in both orders. Subsequent processes in each VM failed on the second foreground switch. Windows declined the request and focus stayed on the source. The overlay never became the foreground window at that checkpoint. The final comparison used a fresh VM for each foreground test and kept all 1,000 switches.

### Panel alternatives

| [Panel-only experiment](https://github.com/meow-at-me/window-dimmer/actions/runs/53089537357) | Open | Hidden 50 s | Reopen after 50 s | Quick reopen | EXE size |
| --- | ---: | ---: | ---: | ---: | ---: |
| WebView2 | 96.4 MiB | 24.6 MiB | 747 ms | 79 ms | 167.67 MiB |
| Basic WPF controls | 35.4 MiB | 36.1 MiB | 80 ms | 82 ms | 167.67 MiB |
| Standalone WPF experiment with settings | 36.8 MiB | 37.2 MiB | 97 ms | 86 ms | 165.33 MiB |

These three builds ran on another shared runner. WebView2 used seven processes with the panel open and one after 50 seconds. Each WPF option used one. The basic panel lacks settings and still bundles WebView2. The [standalone experiment](../experiments/panel/README.md) passed slider changes at 50%, 125% and 100%, pause, resume, light and dark selection, shortcut selection, indicator persistence and return to the window list. An [earlier run](https://github.com/meow-at-me/window-dimmer/actions/runs/53088690422) caught a checkbox that failed to save via UI Automation. The corrected experiment listens to state changes. Drag behavior and screen reader announcements still need assessment. The standard panel remains WebView2.

A [later panel comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53107644644) measured WebView2 at 94.9 MiB open and 24.3 MiB after 50 seconds hidden. The standalone WPF panel measured 36.8 and 37.3 MiB, respectively. The native experiment needs less memory with the panel open. WebView2 still releases more when the panel stays hidden.

A [window lifetime experiment](https://github.com/meow-at-me/window-dimmer/actions/runs/53090960687) kept a sample window brightened to 125% while hiding the standalone WPF panel. After each of two 50-second waits, the retained panel used 41.0 and 46.4 MiB. Closing the panel after 45 seconds gave 40.7 and 38.3 MiB, with a different window handle on reopen. Both preserved the level and reset correctly. An [earlier pair of runs](https://github.com/meow-at-me/window-dimmer/actions/runs/53090315502) produced 40.8 and 37.1 MiB for retention versus 40.6 and 47.2 MiB for disposal. Recreating the window has no consistent memory advantage in these samples.

## CPU and virtual graphics

The [resource comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53090933339) used a small, static window on a Hyper-V desktop. Each build ran twice, in reverse order on the second pass. CPU time covers eight seconds per state, relative to one logical processor. For each of seven readings per state the test picked the busiest reported GPU engine for the process. The table gives the mean of those readings for each pass. DWM is the Windows compositor for the entire session, which includes other desktop activity.

| State | Test process CPU, 0.1.2 | Test process CPU, candidate | DWM virtual engine, 0.1.2 | DWM virtual engine, candidate |
| --- | ---: | ---: | ---: | ---: |
| Dimmed | 1.95 / 2.15% | 1.17 / 1.76% | 2.43 / 2.57% | 2.57 / 2.57% |
| Brightened | 0.98 / 1.56% | 2.74 / 1.17% | 36.57 / 32.71% | 38.43 / 36.86% |
| Minimized | — | — | 2.29 / 2.29% | 2.43 / 2.43% |

Brightening produced substantial work in the compositor even when the application showed zero in its own virtual GPU counters. The readings give no reliable evidence of a power saving. Minimizing stopped periodic repaints. The runner had no battery and no representative laptop GPU.

### Working in front of a brightened window

The [coverage experiment](https://github.com/meow-at-me/window-dimmer/actions/runs/53100378395) used a 960 × 600 window with another opaque window in front. It verified hit testing and stacking before and after each eight-second interval. The numbers are averages for the busiest virtual GPU engine attributed to DWM on the entire desktop, using the same method as above.

| Background level | Fully exposed | Half covered | Fully covered |
| --- | ---: | ---: | ---: |
| 100% | 2.40 / 2.57% | 2.57 / 2.57% | 2.57 / 3.43% |
| 50% | 2.57 / 2.57% | 2.57 / 3.43% | 2.57 / 3.43% |
| 125% | 36.71 / 38.86% | 37.00 / 34.86% | 6.57 / 5.00% |

A mostly visible brightened window remains costly in this environment. Even when fully covered, the application still requests repaints. Suspending them can leave stale content on reveal.

The [separate reveal test](https://github.com/meow-at-me/window-dimmer/actions/runs/53100974660) put the source, foreground window and controller in different processes. While covered, the source switched between grays 96 and 128 and flipped its marks. Moving the black foreground window, hiding it or sending it behind the source produced an incorrect first marked color in all 30 trials at 125%. Each matched a new source blended with black. Median time from the first wrong sample to the first correct one was 47.48–47.60 ms across the three actions. The maximum was 136.16 ms. At 100% and 50% all 30 local trials per level were correct. Twelve additional trials with capture exclusion enabled saw the original source, with no foreground changes detected at the checkpoints.

The [gray foreground experiment](https://github.com/meow-at-me/window-dimmer/actions/runs/53101570052) changed the foreground gray from 0 to 64. In 59/60 reveals at 125%, the wrong color matched a blend with doubled foreground gray. In 60/60 with a black foreground, it matched a blend with black. Applying a [black transparency key](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setlayeredwindowattributes) just to brightening produced the same counts. This suggests foreground content can contribute to the first **local** sample, and rules out a fixed black brush as the sole explanation. The test used solid colors. It cannot establish the visibility of readable text or a leak to a meeting participant.

The [paint trace](https://github.com/meow-at-me/window-dimmer/actions/runs/53102876089) recorded no background erase in the layer's parent from coverage through the first marked sample. The control still had 58 wrong first colors in 60 black-cover trials and 59 in 60 gray-cover trials. Clipping child windows or ignoring the parent's erase request left 58–60 errors per 60. Even suppressing all 558 observed periodic requests while covered produced 59/60 wrong first colors with black and 58/60 with gray. The test knew exactly when it had finished covering the source. A real application would also have to discover that interval.

The [fixed exclusion test](https://github.com/meow-at-me/window-dimmer/actions/runs/53102775554) gave the test magnifier the exact foreground window handle through [MagSetWindowFilterList](https://learn.microsoft.com/en-us/windows/win32/api/magnification/nf-magnification-magsetwindowfilterlist). This filter selects what the local brightness effect can sample. It is independent of the capture exclusion on the layer.

| First local color at 125% | Black cover, wrong | Gray cover, wrong |
| --- | ---: | ---: |
| No filter | 30/30 | 30/30 |
| Exclude the known cover before it appears | 0/30 | 0/30 |
| Exclude the known cover after 90 ms of coverage | 0/30 | 0/30 |

The cover stayed in place for another 100–132 ms after the source changed. This gives the magnifier time to refresh. The result does not establish that a real application can identify a changing set of covering windows quickly enough. No caller needs to modify a foreground app's capture settings.

### Discovering foreground windows

The [automatic filter comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53103651436) used two separate VMs with the same forward and reverse trials. One build looked for overlapping higher windows, the other included all visible higher windows before they moved across the target. Each tracked window reused two handle arrays. Both builds refused to install an incomplete filter. The source under test kept its own capture settings.

| Wrong first sample at 125% | Black cover | Gray cover | Changed source on restore, both machines |
| --- | ---: | ---: | ---: |
| Unfiltered | 59/60 | 59/60 | 49/120 |
| Overlapping windows | 0/60 | 0/60 | 44/120 |
| All visible higher windows | 0/60 | 0/60 | 48/120 |

The long reveal trials saw no incorrect colors in their 50% and 100% controls or in the protected capture readings. Both automatic policies failed changed-content restore. Their eight-second CPU samples varied enough that they do not support a claim of lower resource use.

The [first short-cover trial](https://github.com/meow-at-me/window-dimmer/actions/runs/53103674895) and [repeat with source paint acknowledgment](https://github.com/meow-at-me/window-dimmer/actions/runs/53104015916) failed their timing checks. A new foreground window was created after each level became active. It could appear above the source, enter from the side, or move from behind it. The test targeted 2 or 75 ms between first observing an opaque stripe and asking for the reveal. The timings include verifying the stripe a second time.

In a [third trial](https://github.com/meow-at-me/window-dimmer/actions/runs/53104780469) a separate worker owned the pixel reader throughout the transition so the controller could process events. The second observation alone took 33.44–93.54 ms in the short partial-cover tests at 125%. Only 1 of 64 met the 34 ms upper limit. Results below include late samples and cannot demonstrate reliable behavior at 2 ms. The measured hold is independent of physical screen refresh.

| Wrong initial sample at 125% | Short hold requested | Medium hold requested |
| --- | ---: | ---: |
| Unfiltered | 9/48 | 15/48 |
| Overlapping windows | 9/48 | 0/48 |
| All visible higher windows | 5/48 | 0/48 |
| Pre-register the new, still hidden cover | 12/48 | 14/48 |

A previously displayed window and a newly created one gave different results even with the exact handle. Timing and window styles also differed. Treat this as an unresolved local artifact. No automatic filter or extra polling ships in the candidate.

The [event-filter comparison](https://github.com/meow-at-me/window-dimmer/actions/runs/53107281742) reused one screen DC for both opaque checks and verified five exact pixels twice using CAPTUREBLT. It kept the 34 ms limit for a nominal 2 ms hold, and 150 ms for a 75 ms hold. Every pass collected all 30 groups. All 20 passes also had timing overruns, so the run failed. The figures below include late trials and cannot establish a reliable error rate.

| Filter strategy | Wrong first local color at 125%, both covers | 125% holds over budget |
| --- | ---: | ---: |
| No filter | 25/96 | 27/96 |
| Include all visible windows above the target in the exclusion list | 2/96 | 30/96 |
| Refresh exclusions on window events | 9/96 | 33/96 |
| Also repaint after a changed filter | 10/96 | 30/96 |
| Test harness supplies the exact cover after observing it | 1/96 | 31/96 |

Even the reference with a known handle showed a blend on gray. The 480 protected observations recorded no adjusted first sample. None of the automatic filters qualified for use.

## Measurement limits

The hosted machines use virtual graphics. They cannot establish physical display latency, high-refresh performance, GPU energy usage or battery drain. CPU samples cover the harness process over eight seconds, expressed relative to one logical processor. A zero means the counter was below its resolution during that interval. The desktop compositor runs in a different process.

The [initial visual probe](https://github.com/meow-at-me/window-dimmer/actions/runs/53085148954) could mistake a changing desktop background for a window pixel. Two follow-up runs correctly failed calibration when the system-colored markers did not match. The current fixture paints fixed black and white marks alongside the gray patch. Only marked samples count. The [forced synchronous repaint experiment](https://github.com/meow-at-me/window-dimmer/actions/runs/53086334979) still produced transient colors and was dropped.

## Application checks

The [application repeat](https://github.com/meow-at-me/window-dimmer/actions/runs/53109108030) passed Chrome, Edge, the Edge PDF viewer, video playback, VS Code and Obsidian. PowerPoint, Word and Excel reported a skip because no available, unused instance was found. The Office checks below are historical.

In the [application run](https://github.com/meow-at-me/window-dimmer/actions/runs/53086788897), Chrome, Edge, the Edge PDF reader and a local video stream kept their levels, click-through behavior and capture exclusion. The video continued presenting frames at 125%. Two VS Code editors accepted edits and saved changes at different levels. Obsidian kept the main note and pop-out independent. Both editors passed minimize, restore, pause and resume checks.

One [later run](https://github.com/meow-at-me/window-dimmer/actions/runs/53087823927) saw no change in the Edge video title over 650 ms. Title delivery alone cannot distinguish a stopped video from a delayed report. The [revised check](https://github.com/meow-at-me/window-dimmer/actions/runs/53088498619) and [three further trials](https://github.com/meow-at-me/window-dimmer/actions/runs/53088944276) followed the canvas, video callbacks, media clock, page visibility and submitted frames at 100%, 50%, 125% and 100% again. All four passed. This was a local, silent stream. The original failure remains unexplained.

The [stricter Edge playback run](https://github.com/meow-at-me/window-dimmer/actions/runs/53093291580) included the brightness change in each initial 650 ms observation. It required a fresh submission after the change, then later advances in frame count, callback count and media time, with a submission in the last 325 ms. All three sequences passed across 24 initial and steady intervals. Applying 125% took 41.7–46.0 ms in these three trials. This checks playback progress. The sampling interval is too long to exclude a brief hitch.

The [integrated application run](https://github.com/meow-at-me/window-dimmer/actions/runs/53091295339) passed three video sequences using the earlier criteria. The table shows that run's first set of timings per application.

| Window | Median visible to aligned at 50% | At 125% |
| --- | ---: | ---: |
| Chrome | 3.81 ms | 4.04 ms |
| Edge | 4.67 ms | 4.69 ms |
| Edge PDF | 4.56 ms | 5.31 ms |
| Edge local video | 5.38 ms | 6.05 ms |
| VS Code | 1.95 ms | 2.02 ms |
| Obsidian | 1.82 ms | 2.99 ms |

Each cell represents four trials. The live application tests check geometry and protection. First-color sampling is confined to the synthetic fixture. Office was unavailable on the hosted runner, so the Office tests printed `SKIP`. The [earlier Windows 11 results](verification.md#everyday-apps) are specific to the older build. Individual KakaoTalk chats, a live Zoom or Meet audience, sleep and resume and physical multi-monitor configurations remain unverified on this candidate.

## What Chrome captured

The [isolated sharing test](https://github.com/meow-at-me/window-dimmer/actions/runs/53093246429) ran Chrome on two separate machines. A local page used `getDisplayMedia` with [Chromium's test selectors](https://chromium.googlesource.com/chromium/src/+/lkgr/chrome/common/chrome_switches.h#138). The page confirmed the selected surface on the video track. It sampled eight points on a synthetic window without recording or transmitting media. The app's normal capture exclusion remained enabled throughout.

| Chrome surface | Baseline at 100% | 50% | 125% | Back at 100% |
| --- | --- | --- | --- | --- |
| Application window | 97 and 128 | 97 and 128 | 97 and 128 | 97 and 128 |
| Entire monitor | 97 and 128 | 97 and 128 | 97 and 128 | 97 and 128 |

The source grays were 96 and 128. The captured baseline differed by one unit on the first gray. The grays traded places with every new four-bit marker, three times per level. Both runs returned the same pair as the baseline for all 12 markers. Each checked the layer before and after every marker, including visibility of the magnifier at 125% and removal or hiding on reset. A [video callback](https://developer.mozilla.org/en-US/docs/Web/API/HTMLVideoElement/requestVideoFrameCallback) gap after calibration or a muted track makes the run inconclusive. An [earlier attempt](https://github.com/meow-at-me/window-dimmer/actions/runs/53092964653) could not confirm that the pointer reached the second test button on a shared machine. It never started the monitor stream. A [repeat on separate machines](https://github.com/meow-at-me/window-dimmer/actions/runs/53093451863) passed window capture and could not identify the monitor test page within 15 seconds. The monitor result was unverified.

The [final run](https://github.com/meow-at-me/window-dimmer/actions/runs/53093780982) used the browser integration suite's 30-second startup allowance. The window and monitor pages started in 5.77 and 5.87 seconds respectively. Both returned 97 and 128 in every reading, including the initial calibration. The longer startup allowance leaves the 2.5-second deadline for each subsequent marker unchanged.

This test checks the frames submitted to a local Chrome video element. It cannot establish what a remote participant receives through Meet, Zoom or a different capture method, or rule out changes between sampled frames. The [separate Windows capture tests](https://github.com/meow-at-me/window-dimmer/actions/runs/53091279867) also exercise the temporary indicator and refusal to display an unprotected layer. When presenting, share one window or tab and check the receiving device. **Pause** temporarily removes the effects while keeping the selected levels.

An [additional capture test](https://github.com/meow-at-me/window-dimmer/actions/runs/53109102027) sent three more markers through each local stream. The dark percentage indicator covered both sampled gray patches at 50%, 125% and 100%. Its bounds, visibility, stacking and exclusion were checked before and after each response. Both window and monitor capture retained the original 97/128 readings on all three markers. The [repeat with the region and warning fixes](https://github.com/meow-at-me/window-dimmer/actions/runs/53110136409) also passed on both surfaces. These samples do not certify other capture engines or a remote participant’s screen.

## What each number means

- **Visible to aligned** starts when the test observes a restored window that is visible and no longer minimized. It ends when its original brightness layer is visible, immediately above it and the same size as the visible frame. A ready window handle does not guarantee that the pixels have reached the display.
- **Restore through DWM** starts at the request to restore. It includes time spent restoring the source app, delivering events, aligning the layer and waiting for a Windows composition boundary.
- **First sampled color** uses a separate process drawing text, two reference marks and a gray patch. A reader thread samples one 18-pixel scanline in memory. No image is written. The first 30 restores keep the same content. The next 30 vary the patch across five calibrated gray levels. The reader checks the marks before classifying the patch. After a correct sample it watches at least three more samples over at least 50 ms. An early wrong color, later regression or lost marker fails the strict test. Sampling can miss a short flash.
- **Wheel to callback completion** exercises hit testing, dispatch, adjustment and the indicator. It excludes hardware mouse polling and display refresh. The separate wheel-through-DWM test includes a composition wait.

Ordinary recordings can omit the very layer we want to measure. The pixel probe therefore uses a separate controller on the synthetic window with capture exclusion disabled in the test only. The probe ignores unmarked samples until the first identifiable patch. Missing marks after that point fail the strict check. Three samples need not represent three distinct display frames.

The protected `--restore` test checks the same handle, requested level and exclusion on every restore, with opacity checks before and after the series. The separate `--observe` test also checks opacity on each restore from a second thread. It uses 80 trials per level with an 85 ms pause between them. The color probe runs separately. None of the software tests certifies zero flicker on a physical display.

## Reproduce on a separate desktop

Run the suite on a disposable desktop. To start [Windows checks](https://github.com/meow-at-me/window-dimmer/actions/workflows/windows.yml) from GitHub CLI in this repository, use the experimental branch and leave draft publication off. Replace `compare` with any suite in the table.

```powershell
gh workflow run windows.yml --ref perf/restore -f suite=compare -f benchmark=false -f draft=false
```

| Suite | What it runs |
| --- | --- |
| `checks` | Full panel and recovery controls, shortcut conflicts, focus and indicator visibility, capture exclusion, text rendering, window edges, idle cleanup, installer upgrade and removal. Enable the benchmark option for time to an enabled slider and memory across the app and its WebView2 children. |
| `compare` | Runs the same harness against version 0.1.2 and the candidate in the same VM. Includes restoration, adjustment, movement, pixel sampling, CPU time, marked restores and both cover colors. |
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
| `cover` | Compare compositor work with a fully exposed, half-covered or fully covered source at 100%, 50% and 125%. |
| `stamp` | Flip a pair of marks while minimized to distinguish changed source content from an earlier brightened copy. Compare two early repaint schedules and the candidate. |
| `present` | Retain the source and compare three extra repaint requests at show time, including synchronous and queued variants. |
| `uncover` | Move, hide or lower a separate opaque foreground window. Check the first marked sample, the stable tail, stacking and protection on black and gray test desktops. |
| `reapply` | Compare returning to the same source and switching between sources with a bounded surface cache. |
| `keys` | Check WebView2 key bursts, simultaneous row edits, external changes, stale row IDs and denied capture protection. |
| `keyed` | Apply a black transparency key only on brightened layers, then repeat reveal, text and marked restore checks. |
| `sliders` | Compare the panel before and after acknowledgment handling. Require all 7 keyboard, 11 gesture and 7 delayed response cases on each side. |
| `filter` | Exclude a known opaque window before or during coverage and compare with an unfiltered reference. |
| `paint` | Trace parent paint, background erase and refresh requests around a reveal in four disposable builds. |
| `dynamic` | Compare unfiltered magnification with two temporary builds that discover higher windows. Repeat the long reveal, text, marked restore and CPU checks in reverse order. |
| `fastfilter` | Test filters driven by window events and a reference that excludes a cover after its pixels become visible. Retain both layered pixel checks and the same timing limits. |
| `quick` | Exercise short and partial cover transitions in four builds, including a control that knows the covering window. |
| `pair` | Keep two windows adjusted to 50% and 125%. Measure the packaged host and its WebView2 children, then time both rows becoming available on first use and after hiding. |
| `startup` | On independent desktops, trace the first and second tray activations of each build, separating WebView2 environment creation, controller creation, page readiness and delivery of the first state. |
| `loading` | Apply 40 directed brightness steps while opening a panel. Compare environment creation before and after showing, plus a separate build that prepares it on background startup. |
| `typing` | Send ordered text to another editor before, during and after opening the panel from the tray process. Use Ctrl + Shift and repeat with the wheel disabled. |
| `trayfocus` | Switch editors during first panel creation, compare the old and corrected tray activation paths, and require ordinary activation with no switch. |
| `worker` | Compare the current tray process with an isolated native dispatcher while WebView2 loads, then test the packaged experiment with both modifier orders and the wheel disabled. |
| `restoreload` | Restore a 125% test window 40 times as the first panel opens, while another test window retains focus. Compare the host and the isolated worker across two launches. Trace the triggering WinEvent, follow calls and mode of recovery with a shared performance counter. |
| `workerqa` | Check the native worker’s command order, capture refusal, cleanup, allocations and dispatch latency with one and 50 targets. |
| `idlecost` | Compare allocation per wheel packet, paused controller cost, destruction while paused, resumption and delivered panel rows in both orders against 8331565. |
| `history` | Verify both foreground paint colors before moving the cover. Distinguish the old cover from the last confirmed color at three requested dwell times. |
| `coldstart` | Compare the original UI dispatcher, an early version lookup, the worker and a shorter emergency retry. Run a separate series of 40 directed hotkeys during panel creation. |
| `backdrop` | Calibrate two public compositor brushes and check fixed positive controls. Only the test project builds the C++ helper. |
| `atpaint` | Compare unfiltered, scheduled and paint-time filters during quick reveals, changing covers, text capture and restore. Inspect each job for dwell timing misses. |
| `cycles` | Run 2,880 rapid adjustments and 480 pause/resume transitions per VM. This accelerated test has no eight-hour duration claim. |
| `shiftpaint` | Move the first redraw on an unchanged restore. Compare marked content before and after a synthetic paint acknowledgment and check protected timing separately. |
| `multiclock` | Inspect clock ownership and per-window paint gaps for one, two and eight brightened windows. Remove one test layer and check recovery, then measure pixels in a separate VM. |
| `nativeclock` | Compare WPF and Win32 repaint timers in both orders. One VM records allocations, paint activity and resource use. Another checks changing content, restoration, marked colors and capture. |
| `indicator` | Compare indicator pixel checksums across two themes and three scales. Test hide timing, focus, click-through, capture exclusion, resource lifetime and 10,000 updates. |
| `heap` | Test .NET memory conservation at settings 0, 6 and 9 with two active windows, panel cycles, input bursts and restore timings. |
| `sharing` | Check fresh synthetic color markers in Chrome window and monitor capture on separate Windows VMs. No media is saved or transmitted. Exit code 77 means the path could not be verified. |
| `apps` | Chrome, Edge, a generated PDF, a local video stream, VS Code, Obsidian and installed Office applications. Missing applications print `SKIP`. No personal documents or accounts are used. |
| `soak` | Two concurrent four-hour sessions on separate runners. One varies dimming and one varies brightening. Both track two windows, pause and resume, and monitor capture protection, handles, memory and graphics objects. |

GitHub [limits hosted jobs to six hours](https://docs.github.com/en/actions/reference/limits). The two endurance runs cover different workloads and cannot demonstrate eight continuous hours in one process. On a dedicated Windows test machine, `dotnet run --project tests -c Release -- --soak --boost` defaults to a single eight-hour session. Do not use an interactive work desktop for these tests.

## Release criteria

A reduction in memory does not justify a visible brightness jump, a stale frame or lost focus. Compare medians, 95th and 99th percentiles and individual exceptions. Check changed content as well as an unchanged window. In comparison mode the `PROBE` lines report transient errors even for a successful job. Candidate experiments keep going after an individual rejection so all candidates get measured. Check each `RESULT` and `VERDICT` line. The backlog experiment treats the diagnostic exit code 72 as an observed stall in the old loop. The renderer comparison fails if a build or trial is incomplete. A completed comparison can still report a veto. A draft must pass the ordinary and marked restore probes and strict long and short reveal tests with both black and gray covers before packaging. Any incorrect first color in those tests blocks the draft.
