# Window Dimmer 0.1.1 verification

Tested on a Windows 11 x64 desktop with one display at 200% scaling. The checks below use the Windows dimming code and the embedded panel. A separate Playwright test exercises the bundled HTML with sample data.

## Everyday apps

| App | What passed |
| --- | --- |
| Visual Studio Code 1.151.1 | Two windows in the same process held 60% and 35%. A temporary extension edited and saved both test files. Minimizing, restoring, pausing, resuming, closing one window and resetting the other all worked. |
| Obsidian 1.12.7 | A main window at 60% and a pop-out note at 35% in the same temporary vault each received the correct wheel adjustment. Pointer hit testing, minimizing, restoring, pause and resume passed. Closing the pop-out preserved the main window's level. |
| PowerPoint editor | Two blank presentations held 60% and 35% independently. Changing slides, minimizing, restoring and closing the second editor preserved the first editor's 60% setting. |
| PowerPoint slide show | Windowed and full-screen playback each opened a new window at 100%. At 75%, a white slide's red channel measured 191 out of 255 in both modes before capture exclusion was added. Changing slides preserved the level. Ending the show removed the visible layer and the editor stayed at 60%. |
| Word and Excel | A new document and workbook were dimmed to 45%. Word accepted and returned new text. Excel accepted and returned a cell value. Pause, resume and reset worked. |
| Chrome and Edge | Each browser opened a local page in a temporary profile. Its layer matched the window frame, pointer hit testing reached the browser and a simulated wheel step changed 55% to 50%. Reset removed the layer. |

The Office tests use the desktop automation interfaces. The VS Code test creates its own profile, extension directory and files. The extension edits only the temporary sample files. It is part of the test suite and is never installed by Window Dimmer.

The checks compare Windows' pointer target before and after dimming. They pass wheel deltas to the app's normal target-selection and dispatch code. The tests register actual global shortcuts separately. Physical key and mouse hardware, alternate keyboard layouts and third-party mouse utilities can behave differently.

## Failure and recovery checks

| Suite | Result |
| --- | --- |
| [Edge cases](../tests/Edges.cs) | **57 of 57 passed.** The suite includes settings, positioning, invalid windows, shape changes, stacking, pause and reset. |
| [WebView2 recovery](../tests/Fallback.cs) | **18 of 18 recovery checks passed.** Tests inject a failed or delayed initialization, cancel a real WebView2 navigation and retry using a working runtime. They exercise native sliders, individual and global resets, a 16-window list with long titles, pause, resume, hiding, retry, late completions and closing during startup. |
| [Input and panel](../tests/Interface.cs) | Keyboard registration conflicts, rollback after a partial registration, a locked settings file, old slider messages, missing shortcuts, themes and real WebView2 controls passed. |
| [Desktop](../tests/Program.cs) | With capture exclusion enabled, the white sample stayed at 255 in a desktop capture of two overlapping windows adjusted to 50% and 80%. The test also checks the actual opacity and stacking of both layers. |
| [Panel layout](../tests/test_panel.py) | Headless Edge passed the 4 px track, 14 px thumb, 24 px interaction area, empty list, 80 rows, long Unicode titles, reordered rows, window removal during dragging, arrow keys and narrow widths. |

### What changed after the first run

Nine of the first 46 assertions failed. Several failures had the same cause. One assertion expected a tool window to enter always-on-top mode even though Windows had left the target in its original stacking order. The revised test checks the actual state of that window and uses a separate native popup to exercise promotion and demotion.

- **Damaged preferences.** A bad field now falls back independently. For example, an invalid theme leaves disabled shortcuts off. An unreadable or malformed file uses defaults. A failed write leaves the last saved file intact and cleans up the temporary file.
- **Destroyed windows.** Targets need a valid process and thread. The panel discards messages for removed rows. A lost dimming layer is recreated at the previous level if its target still exists.
- **Window shape.** The layer follows a changed or empty window region even when the frame size stays constant. Repeated creation and reset of 120 layers left no extra USER or GDI objects in the measured run.
- **Unavailable panel.** Native controls keep the current levels. Retrying returns to the full panel when WebView2 is available. The loading deadline is 12 seconds. The automated timeout test uses a shorter deadline.
- **Input conflicts.** If Windows rejects one of the three keyboard shortcuts, the others in that group are released. The panel stops suggesting unavailable shortcuts. Wheel input queued before a pause cannot change a window after resume.

## Screen sharing and recording

The [capture test](../tests/Capture.cs) compares the same pixel in a desktop capture with layered windows included (`BitBlt`) and an individual window capture (`PrintWindow`). The table gives red-channel values out of 255 for a mid-gray window. For the local reference only, the test disables exclusion on its own sample layer so the measurements include the effect. The release always requests exclusion.

| Slider | Local reference | Desktop capture with exclusion | Individual window |
| --- | ---: | ---: | ---: |
| 50% | 64 | 128 | 128 |
| 100% | 128 | 128 | 128 |
| 120% | 153 | 128 | 128 |
| 150% | 192 | 128 | 128 |

The capture remained unchanged while the percentage indicator was visible, after pause and resume, and after destroying and recreating a layer. Simulating a denied or lost exclusion removed the adjustment and reported a warning. The underlying app's window remained capturable.

The [text test](../tests/TextTest.cs) compares 191,360 pixels per frame with a known sample of English and Korean text, dark and light backgrounds, small type and color swatches. The largest channel difference in the local comparison was one step out of 255, including after changing the text at 150%. With exclusion enabled, every channel matched the original exactly at 10%, 50%, 100%, 130% and 150%.

![Local text and swatches at three levels](brightness-test.png)

No live Zoom or Google Meet call was used. The receiver's view depends on the sharing app and capture source. See [screen sharing advice](../README.md#sharing-your-screen).

## Timing on the test laptop

The [latency harness](../tests/Latency.cs) opens a temporary window in a separate process and sends wheel deltas through the app's target selection and dispatcher. It drains UI work and waits for Windows desktop composition with `DwmFlush`. This measures software response through a composition boundary on the 60 Hz desktop. It excludes physical mouse polling, monitor response and video conferencing latency.

| Action | Initial run | With preparation at startup | 95th percentile after preparation |
| --- | ---: | ---: | ---: |
| First wheel input, one sample per build | 601 ms | 101 ms | — |
| Show the indicator again, 20 trials | 33 ms | 33 ms | 34 ms |
| Continuous adjustments, 20 trials | 18 ms | 18 ms | 18 ms |
| Move the test window, 20 trials | 35 ms | 35 ms | 50 ms |
| Reapply 125% after reset, 11 trials | 266 ms | 84 ms | 85 ms |

Values for repeated trials are medians. In the measured run the hidden indicator and a spare color control took about 1.22 seconds to prepare at startup. Input during that work can still be slower. Additional simultaneous brightened windows may need new controls. The indicator stays visible for about 950 ms after the last input.

Run `dotnet run --project tests -c Release -- --latency` on an unlocked desktop. Add `--cold` to skip preparation in the current build. Timing varies with system load, display refresh rate and graphics drivers.

## Packaging and restarts

- Installed the published 0.1.0 MSI and upgraded to a 0.1.1 test build. Windows Installer spent about 2 minutes 42 seconds in its validation step in this run, then finished successfully. The installed EXE matched the portable file by SHA-256. The Start menu shortcut opened the correct file and automatic launch remained off.
- Started the installed app in the background, launched a second copy to reopen the panel, opened Settings and quit from the panel. Uninstall removed the executable, shortcut and installation registry entry.
- Launched the portable EXE with an invalid WebView2 runtime path scoped to its test process. Native controls appeared and remained usable after a failed retry. Quit closed the process cleanly.
- Hiding and quickly reopening the full panel reused WebView2. Leaving it hidden for 45 seconds released WebView2. The next open showed the latest brightness.

## Scope and remaining checks

- Real display testing used one monitor. Negative coordinates, a detached screen, invalid monitor information, limited work areas and scaling up to 300% were tested through placement calculations. Mixed-DPI hardware, docking and dual-screen PowerPoint Presenter View still need a physical setup.
- Individual KakaoTalk chat windows, elevated applications, protected video, exclusive full-screen games, virtual desktop switching and sleep or resume were outside this run.
- A window hidden beneath another app can prevent a direct pointer check. The harness reports this as a skip. During one PowerPoint run another app covered the first editor. The direct check passed on an earlier unobstructed run. Both slide shows and the second editor passed pointer and simulated wheel tests.
- One early VS Code check sampled immediately after startup and missed a wheel update. The current test waits for the window to settle and for the queued callback, then verifies the recipient and resulting level. Behavior during the first moments of startup remains timing-sensitive.
- The Office test relies on the desktop automation interfaces. On this machine, PowerPoint occasionally left an empty automation session open after the temporary presentations closed. Check that the app is closed before repeating that test.
- These checks exercise a single Windows installation. If you see a difference, [report it](https://github.com/meow-at-me/window-dimmer/issues/new) with the application, Windows version, scaling and reproduction steps. Omit private titles and file contents.

See the [build and test instructions](../README.md#how-it-works) to reproduce the checks. Read the output for `SKIP` lines when apps are unavailable or already open.
