# Restore and input experiments

These tests run on disposable Windows desktops. The production executable never records a screen or disables capture exclusion for a timing test. The synthetic test windows, counters and test-only controller live in the test project.

## What each number means

- **Visible to aligned** starts when the test observes a restored window that is visible and no longer minimized. It ends when its original brightness layer is visible, immediately above it and the same size as the visible frame. A ready window handle does not guarantee that the pixels have reached the display.
- **Restore through DWM** starts at the request to restore. It includes time spent restoring the source app, delivering events, aligning the layer and waiting for a Windows composition boundary.
- **First sampled color** uses a separate process drawing text, two reference marks and a gray patch. A reader thread samples one 18-pixel scanline in memory. No image is written. The first 30 restores keep the same content. The next 30 alternate gray levels while minimized. The reader checks both marks before classifying the patch. An original-brightness or unexpected sample counts even if the correct color follows immediately.
- **Wheel to callback completion** exercises hit testing, dispatch, adjustment and the indicator. It excludes hardware mouse polling and display refresh. The separate wheel-through-DWM test includes a composition wait.

Ordinary recordings can omit the very layer we want to measure. The pixel probe therefore uses a separate controller on the synthetic window with capture exclusion disabled in the test only. A second test keeps the shipping protection enabled and verifies the same handle, opacity and exclusion across restores. The two timings have different sampling costs. Neither a successful probe nor a call to `DwmFlush` certifies zero flicker on a physical display.

## Reproduce on a separate desktop

In [Windows checks](https://github.com/meow-at-me/window-dimmer/actions/workflows/windows.yml), select **Run workflow**, choose the branch under test and select a suite. Leave the draft option off.

| Suite | What it runs |
| --- | --- |
| `checks` | Full panel and recovery controls, shortcut conflicts, focus and indicator visibility, capture exclusion, text rendering, window edges, idle cleanup, installer upgrade and removal. Enable the benchmark option for time to an enabled slider and memory across the app and its WebView2 children. |
| `compare` | Runs the same harness against version 0.1.2 and the candidate in the same VM. Includes restoration, adjustment, movement, pixel sampling and CPU time. |
| `frames` | Repeats the timing and pixel tests on the candidate alone. |
| `stress` | 500 restores each at 50% and 125%. Then 10,000 synthetic wheel adjustments, 1,000 foreground changes, 500 rapid panel opens and 1, 5, 10, 20 and 50 concurrent dimmed windows. The latter tests cap the .NET heap at 32 MiB. This does not cap WebView2, graphics memory or the whole OS. |
| `apps` | Chrome, Edge, a generated PDF, a local video stream, VS Code, Obsidian and installed Office applications. Missing applications print `SKIP`. No personal documents or accounts are used. |
| `soak` | Two concurrent four-hour sessions on separate runners. One varies dimming and one varies brightening. Both track two windows, pause and resume, and monitor capture protection, handles, memory and graphics objects. |

GitHub [limits hosted jobs to six hours](https://docs.github.com/en/actions/reference/limits). The two endurance runs cover different workloads and cannot demonstrate eight continuous hours in one process. On a dedicated Windows test machine, `dotnet run --project tests -c Release -- --soak --boost` defaults to a single eight-hour session. Do not use an interactive work desktop for these tests.

## Release criteria

A reduction in memory does not justify a visible brightness jump, a stale frame or lost focus. Compare medians, 95th and 99th percentiles and individual exceptions. Check changed content as well as an unchanged window. In comparison mode the `PROBE` lines report transient errors even for a successful job. Requesting a draft runs `--probe --strict` on the candidate and blocks packaging if the reader observes even one early original or unexpected color.
