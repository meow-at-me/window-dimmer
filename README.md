# Window Dimmer

> **Experimental branch.** The main download buttons install **0.1.2**. See [installing the experimental build](#installing-the-experimental-build) for **0.1.4**. A brightened window can briefly show old content when you restore it. In 0.1.2 you may also see the color of a window that just moved away. For sensitive content, keep the level at **100% or lower**. Click a window’s percentage to return to **100%**. See [the restore measurements](docs/optimization/startup.md) for details and limitations.
>
> If a menu opens after you use the wheel, release both keys and press `Esc` to close the menu. In **Settings → Mouse wheel**, choose **Ctrl + Shift** or **Off**. Pressing Shift before Alt can open a Windows menu even with the wheel shortcut off. Version 0.1.2 starts with **Alt + Shift**. The experimental build defaults to **Ctrl + Shift** and keeps any saved choice.

Dim a bright PDF to 60%, leave a video at 100%, and brighten a dark editor to 125%. Even two windows of the same app can have different levels. Your laptop's display brightness stays where you set it.

**[Download the 0.1.2 Windows installer](https://github.com/meow-at-me/window-dimmer/releases/latest/download/WindowDimmer-Setup-x64.msi)** · [0.1.2 portable EXE](https://github.com/meow-at-me/window-dimmer/releases/latest/download/WindowDimmer.exe) · [Release notes and checksums](https://github.com/meow-at-me/window-dimmer/releases/latest)

![Window Dimmer in Light and Dark modes. Two Chrome windows have independent levels, alongside KakaoTalk and Edge.](docs/preview.png)

For 64-bit Windows 11 or Windows 10 version 2004 and later. Tested on Windows 11. The screenshots show the actual controls with sample titles.

## Try it in a minute

1. **Open Window Dimmer.** If it is already installed, search for **Window Dimmer** in Start. For a new installation, open `WindowDimmer-Setup-x64.msi` and launch **Window Dimmer** from the Start menu. To try it without installing, save `WindowDimmer.exe` in a folder you plan to keep and run it there.
2. **Open two windows.** In Chrome or Edge, press `Ctrl + N` to open a separate window. Place the two windows side by side.
3. **Dim just one.** In **Settings → Mouse wheel**, choose **Ctrl + Shift**. Point at the first window, hold `Ctrl + Shift` and scroll down. Each notch lowers its level by 5 percentage points. The other window stays at 100%.
4. **Restore it.** Hold the same keys and press the mouse wheel like a button. You can also click the percentage next to the window in the panel.
5. **Optional, try brightening.** Drag a slider past the small vertical mark on a test window. Start at **110%**. If you see a flash or an earlier image when switching windows, click the percentage to return to **100%**.

If you use a trackpad or a mouse without a middle button, open the panel and drag a slider. The app icon is in the notification area near the clock, sometimes under **Show hidden icons** (`^`). Running the EXE again also reopens the panel.

**While you're typing**, opening the EXE leaves keyboard focus in your current app. Click the panel or open it from the tray before using `Tab`, the arrow keys or `Esc` there. The temporary percentage indicator ignores clicks and never asks for focus.

### What the numbers mean

| Slider | Effect |
| --- | --- |
| **10–95%** | Darkens just that window. |
| **100%** | Original colors. The adjustment layer is removed. |
| **105–150%** | Lifts dark and middle tones. Pure black and pure white stay unchanged. |

If your laptop brightness is 30%, it stays at 30%. The slider adjusts the image in one window. It cannot make pure white brighter than the screen can display at that setting. A high setting can reduce contrast between white text and a gray background. Try 110–120% first.

![A live window with English and Korean text, small type and color swatches at 50%, 100% and 130%](docs/brightness-test.png)

## Controls

These examples assume **Ctrl + Shift** in **Settings → Mouse wheel**. Use your own modifier pair if you chose a different one.

| What you want to do | Control | Which window changes |
| --- | --- | --- |
| Make it darker | `Ctrl + Shift` + scroll down | The window under the pointer |
| Make it brighter | `Ctrl + Shift` + scroll up | The window under the pointer |
| Restore the original level | `Ctrl + Shift` + middle-click | The window under the pointer |
| Make it darker or brighter | `Ctrl + Alt + Page Down` or `Ctrl + Alt + Page Up` | The active window |
| Restore the original level | `Ctrl + Alt + Home` | The active window |
| Pick a level from the panel | Drag a slider, or focus it with `Tab` and use the arrow keys | The window on that row |

- **Pause** temporarily clears both effects and releases the shortcuts. **Resume** brings the previous levels back.
- **Reset all** clears every level, including paused ones.
- **×** or **Esc** hides the main panel. Dimming stays on. From Settings, **Esc** returns to the list first.
- The **power icon** quits Window Dimmer. You can also right-click the tray icon and select **Quit Window Dimmer**. Quitting restores every window.

### How windows are identified

Each top-level window gets its own level. Switching browser tabs, moving the window, or minimizing and restoring it keeps the level. For separate brightness on two tabs, drag one tab into a new window. A newly opened window starts at 100%. Closing a window clears its level when Windows destroys that window. Some messaging apps hide their windows instead, so the old level can return when you reopen them.

### Using it with Media Player, VS Code, Obsidian and Office

| App | How to use it |
| --- | --- |
| **VS Code** | Choose **File → New Window** or press `Ctrl + Shift + N`. Open a file in each window. Find each file title in Window Dimmer and set its slider. All tabs, split editors and the terminal inside one window share its level. |
| **Obsidian** | Move a note to a new window. The main window and the pop-out each get a slider, even within the same vault. Tabs or split panes within one window share a level. |
| **Media Player** | In 0.1.4, look for **Media Player** beside the original window title. The panel uses the installed app icon when available. To adjust a video with the wheel, point at the visible part of its window. If another app covers the video, use the slider. |
| **PowerPoint** | Dim one presentation to 60% and leave another bright. Starting a slide show opens a separate window at 100%. During the show, point at the slide and use your mouse wheel shortcut. Press `Esc` to end the show. Your editing window keeps its previous level. |
| **Word and Excel** | Use the row for the document or workbook you want to dim. You can keep editing while the window is dimmed. Click its percentage in Window Dimmer to restore 100%. |

[Earlier tests](docs/verification.md) covered PowerPoint's windowed and full-screen shows on one display. The [recent application tests](docs/restore-tests.md#media-player-in-014) verified VS Code and Obsidian but skipped Office. If you use Presenter View or screen sharing, check what the audience sees before presenting.

### Sharing your screen

The [Chrome capture tests on this branch](docs/restore-tests.md#what-chrome-captured) found the same gray values at 50%, 100% and 125% for both a single window and the entire desktop. These were local video streams on test machines. A live Zoom or Meet call still needs an audience check.

**Capture exclusion is automatic from version 0.1.1 onward.** Window Dimmer asks Windows to leave both the dimming and brightening layers and the temporary percentage indicator out of supported captures. It applies this rule at all times, so you do not have to tell the app when a meeting starts. If Windows cannot confirm exclusion for an adjustment layer, that window returns to 100% and the panel shows a warning.

The [Windows capture setting](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowdisplayaffinity) works with supported capture methods. Other recording methods and external capture devices can still show the local effect. The controls panel itself may appear in a desktop share. Hide it before presenting.

- In [Google Meet](https://support.google.com/meet/answer/9308856?co=GENIE.Platform%3DDesktop&hl=en), share the specific Chrome tab when presenting a web page. For a desktop app, select its window.
- In [Zoom](https://support.zoom.com/hc/en/article?id=zm_kb&sysparm_article=KB0063824), share the specific application window. Capture behavior varies with the selected sharing mode.
- Check the audience view from another device if you need to keep dimming on. For a predictable result, click **Pause** before sharing and **Resume** afterward. This temporarily removes all dimming and preserves your levels. To restore only the shared window, set it to **100%**.

## Make it yours

Open the panel and select **Settings** in the upper right.

<img src="docs/settings.png" width="410" alt="Appearance, mouse wheel, keyboard and startup preferences in Window Dimmer">

| Setting | What it changes |
| --- | --- |
| **Appearance** | Choose **System**, **Light**, or **Dark**. System follows your Windows app theme when you open the panel. |
| **Mouse wheel** | Pick the keys to hold while scrolling or middle-clicking. If a pair changes your input language or opens a menu, choose another pair or select **Off**. |
| **Keyboard** | Choose a modifier pair for Page Up, Page Down and Home. Set either shortcut group to **Off** to free those keys. |
| **Show brightness indicator** | Show the level briefly over the target when you use a shortcut. The background is 10% transparent. |
| **Launch at sign-in** | Start in the tray when you sign in. This is off by default. For the portable version, keep the EXE at the same path after turning this on. |

Changes save immediately. Appearance and control preferences live in `%LOCALAPPDATA%\WindowDimmer\settings.json`. The optional sign-in shortcut lives in `shell:startup`. Dimming levels last only for the current windows.

## Installation, updates and removal

The downloads include the .NET runtime. The full panel uses [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/en-us/microsoft-edge/webview2/#download). You don't need Node.js, Git or a development environment to run the app.

If the full panel fails to start or takes longer than 12 seconds, **Basic controls** lets you adjust individual windows, pause, resume, reset and quit. Select **Retry panel** to return to the full interface without resetting your windows. If the problem repeats, install or repair the Evergreen WebView2 Runtime. Settings are available in the full interface.

<details>
<summary>See Basic controls in Light and Dark mode</summary>

<img src="docs/basic-light.png" width="45%" alt="Light recovery panel with two PowerPoint windows at 60% and 125%"> <img src="docs/basic-dark.png" width="45%" alt="Dark recovery panel with a Retry panel button and independent sliders">

</details>

The early builds are unsigned. If Windows shows an unfamiliar publisher warning, verify the download before deciding whether to run it. In PowerShell, from the download folder, run the command for your file and compare its hash with [SHA256SUMS.txt](https://github.com/meow-at-me/window-dimmer/releases/latest/download/SHA256SUMS.txt) from the same release.

```powershell
Get-FileHash .\WindowDimmer-Setup-x64.msi -Algorithm SHA256
Get-FileHash .\WindowDimmer.exe -Algorithm SHA256
```

- **Update** — Quit the running copy, then run the new MSI or replace the portable EXE. Use one distribution at a time.
- **Remove an installed copy** — Quit the app. Open **Windows Settings → Apps → Installed apps**, find **Window Dimmer**, and choose **Uninstall**.
- **Remove a portable copy** — Turn off **Launch at sign-in**, quit the app, and delete the EXE.
- **Forget preferences** — After removing the app, you can delete the remaining `%LOCALAPPDATA%\WindowDimmer` folder to clear preferences and the WebView2 profile.

### Installing the experimental build

If you already installed the test build, open **Window Dimmer → Settings** and look for **Window Dimmer 0.1.4** at the bottom. [Try the controls](#try-it-in-a-minute).

The 0.1.4 installer upgrades 0.1.2 and 0.1.3 in place. Quit Window Dimmer from the tray first. This resets current window levels and keeps your settings. To keep an older installation, run the extracted `WindowDimmer.exe` instead. Both versions share preferences.

1. Sign in to GitHub and download the [windows-x64 ZIP for 0.1.4](https://github.com/meow-at-me/window-dimmer/actions/runs/53273735953/artifacts/18456032771). You can also find it [under **Artifacts**](https://docs.github.com/en/actions/managing-workflow-runs-and-deployments/managing-workflow-runs/downloading-workflow-artifacts) in the [Windows build for `65389ca`](https://github.com/meow-at-me/window-dimmer/actions/runs/53273735953). The download expires on January 5, 2027 at 08:48 UTC. Installed copies keep working.
2. Select **Extract All**. The archive contains an installer, a standalone EXE and a checksum file. Use the MSI for a Start menu shortcut. You only need to install once.
3. The files are unsigned. Open PowerShell in the extracted folder and run `(Get-FileHash .\WindowDimmer-Setup-x64.msi -Algorithm SHA256).Hash`. Match the result to the MSI row below, ignoring letter case. If you chose the portable EXE, use its file name and row. Stop if the hash differs.
4. Quit any running copy. Double-click **WindowDimmer-Setup-x64.msi**. Search for **Window Dimmer** in Start and open it. The installer does not start the app or enable sign-in launch.
5. Check the version in the app’s **Settings**. To remove it, quit from the tray, open **Windows Settings → Apps**, find **Window Dimmer** and select **Uninstall**. Remove 0.1.4 before reinstalling an older version.

| File in the ZIP | SHA-256 from the build log |
| --- | --- |
| `WindowDimmer-Setup-x64.msi` | `cb6715da3b5a8105c37037d66d3da78cb64e270c98b342d095863a8fdf15169d` |
| `WindowDimmer.exe` | `bc4b8a9b215a5bc2f0c9beaaaf74b86a40607bd79d103e88bdab3c4b85ed9c4d` |

After the archive expires, the [tested source revision](https://github.com/meow-at-me/window-dimmer/tree/65389ca8805607153569151bd2e8b3282b6358fe) remains available. To build it, follow **Build from source and run tests** below and run `git switch --detach 65389ca8805607153569151bd2e8b3282b6358fe` in the new clone before running `.\build.ps1`. A local rebuild can have different file hashes.

## Troubleshooting

| Symptom | Try this |
| --- | --- |
| The wheel scrolls the page instead | Check that dimming is active, the wheel shortcut is enabled, and you are holding only the selected pair of keys. Try the slider to check whether the window is supported. |
| The wrong window changes | Mouse shortcuts follow the pointer. Keyboard shortcuts follow the active window. Click the intended window before using the keyboard. |
| Media Player appears as Windows | Check the title next to **Windows**. Earlier versions show this name for apps that share a Windows host. In 0.1.4 it can still appear while the player starts or if Windows hides its app identity. Keep the panel open for the next refresh (about two seconds). You can still adjust that row. |
| A window is missing | Open it on the current desktop, then reopen the panel. Background processes, most floating tools, shell surfaces and windows without a title are filtered out. |
| A keyboard shortcut is unavailable | Choose another keyboard combination in Settings. Another application may already own the current one. |
| Typing pauses or the screen flashes | Right-click the tray icon and choose **Pause dimming**. This hides adjustments and releases shortcuts. If it continues, choose **Quit Window Dimmer**. Note which app had focus and whether a percentage indicator or the main panel appeared. A screen recording can miss effects that Windows excludes from capture. |
| Neither shortcut works | Use the sliders. Look for a warning in the panel and check that dimming is active. If the shortcuts are set to **Off**, choose a key pair in Settings. |
| The settings could not be saved | Current changes work until you quit. Check that you can write to `%LOCALAPPDATA%\WindowDimmer`, then change a preference to retry. |
| The panel moved off screen | Click the tray icon or run Window Dimmer again. It checks the available work area when reopened. |
| The panel and tray both stop responding | Open Task Manager with `Ctrl + Shift + Esc`. Under **Details**, select `WindowDimmer.exe` and choose **End task**. The adjustments disappear when the app closes. Saved preferences stay on disk. |
| A dark patch gets out of place | Pause and resume, or choose **Reset all** from the tray. If needed, quit Window Dimmer. Closing the process removes its overlays. |
| A brightened window briefly shows an old color | Return it to **100%**. To make it stand out, try dimming the surrounding windows instead. This also reduces the work Windows does while other apps overlap it. |
| The number jumps back after dragging or holding an arrow key | Check the final percentage. On this experimental branch the panel keeps the requested value visible until the app replies with the applied level. The published installer does not include that change. |
| The recording shows the adjustment | Check that you are using 0.1.1 or later. Share a single app or tab and check the audience view. Use **Pause** if the recorder still includes the effect. |
| A layer could not be excluded from capture | Leave the window at 100%. Check that your version of Windows supports capture exclusion, then try again. |

## What works and what needs more testing

Version 0.1.2 adds a test for keyboard focus while a panel loads or a shortcut shows the level. The [Windows workflow](https://github.com/meow-at-me/window-dimmer/actions/workflows/windows.yml) also checks capture exclusion, fallback controls, overlapping windows and the installer upgrade.

Version 0.1.1 was tested on Windows 11 x64 with real VS Code, Obsidian, PowerPoint, Word, Excel, Chrome and Edge windows. Tests also covered overlapping windows, changed window shapes, shortcut conflicts, damaged settings and recovery when the full panel fails. See [what was measured, simulated and left untested](docs/verification.md).

In [0.1.3 tests](docs/optimization/startup.md), the first brightness command during panel startup took 14 ms on the new worker. A window at 125% still showed a stale image on 17 of 30 first readings after its content changed while minimized. At 50% and 100%, all 30 first readings per level were correct.

Four other areas need more testing.

1. **Mixed display scaling.** Move a dimmed window between displays at different scales, then maximize it. Check all four edges and watch for a delay during fast movement.
2. **Messaging and special windows.** Test individual KakaoTalk chats, floating tools and menus. Report any dark area that remains after its window is hidden.
3. **Full-screen and protected surfaces.** Check browser full-screen video, games, elevated apps and virtual desktop changes. Exclusive full-screen and protected content may bypass the overlay.
4. **Long sessions.** Check responsiveness and memory use with many dimmed windows, particularly after sleep and resume.

[Report a problem](https://github.com/meow-at-me/window-dimmer/issues/new) with your Windows version, display scaling, app name, shortcut and the shortest steps that reproduce it. Remove personal titles, messages and URLs from screenshots.

## How it works

A C# desktop process tracks native window handles. The development build uses a dedicated thread to process brightness shortcuts and window events while the panel loads. It positions a click-through, non-activating layer immediately above each target and follows changes in position and stacking order. Dimming uses translucent black. Brightening uses a [Windows magnifier control](https://learn.microsoft.com/en-us/windows/win32/winauto/magapi/magapi-intro) at 1:1 scale to blend a color-adjusted view of the window's screen region with the original. This uses more graphics resources than dimming. The app never saves or uploads those frames. In the development build, a paint filter excludes windows above the source so their colors are less likely to linger.

The tray panel uses React, TypeScript, Tailwind CSS and [shadcn/ui](https://ui.shadcn.com/). Its [Slider](ui/components/ui/slider.tsx), [Switch](ui/components/ui/switch.tsx), buttons, tabs, tooltips, separators and key labels come from the shadcn registry. The build embeds the panel, fonts and styles into the EXE. WebView2 displays the local page. Window titles and icons are used to populate the list in memory. Window Dimmer does not upload window contents or store a browsing history.

### Memory and startup

See [startup, memory and remaining issues](docs/optimization/startup.md#cost-and-limits) for the current development build. The following figures are from the earlier baseline.

In the earlier build, keeping two windows at 50% and 125% used about **13–14 MiB** of private working set before the panel had ever opened. Opening the panel raised the total to about **100–108 MiB**. With both windows still adjusted, it fell to **26–36 MiB** after the panel had been hidden for 50 seconds. These [two Windows VM measurements](docs/restore-tests.md#two-adjusted-windows-with-the-panel-hidden) include the app and its WebView2 children. They exclude Windows compositor memory and GPU surfaces.

For longer sessions, the [four-hour brightening test](docs/restore-tests.md#what-the-long-sessions-cover) reached **96.1 MiB** of private committed memory. That figure includes the test windows and counts memory Windows has committed even if it is no longer resident. We have yet to measure four hours of resident memory in the packaged app.

For the lightest start, enable **Launch at sign-in** and use the shortcuts. The app starts in the tray without loading the browser. For a manual tray-only start, run `.\WindowDimmer.exe --background` in PowerShell.

Opening the full panel starts WebView2. When you hide it, Window Dimmer clears the list of titles and icons and asks WebView2 to sleep. Reopen it within 45 seconds to reuse the panel. After that, the app releases WebView2. The next open needs to start the browser again. On a fresh Windows test desktop the 0.1.3 slider was ready in a median of 1.43 seconds. Your existing levels stay applied. This build handles shortcuts while the panel loads.

The indicator uses a small native bitmap. Shortcuts and the indicator work without opening the panel. Windows loads code directly from the portable file to reduce private memory. The installer compresses the same EXE for download. See [memory and launch measurements](docs/verification.md) for results and limitations.

To check memory while working, run `.\tests\Measure-Memory.ps1` from the repository in PowerShell. It reads the running app and its WebView2 processes without launching a panel, changing brightness or closing anything.

<details>
<summary><strong>Build from source and run tests</strong></summary>

Use Windows x64, the .NET 10 SDK and Node.js 24 with npm. The first build downloads dependencies from npm and NuGet. WiX builds the per-user installer.

```powershell
git clone https://github.com/meow-at-me/window-dimmer.git
Set-Location window-dimmer
.\build.ps1
```

These commands build the default branch. To reproduce the experiments, switch to `perf/restore` before building. Find the EXE, MSI and checksums in `artifacts\release`. For a portable build only, run `.\build.ps1 -SkipInstaller`. Run [interactive measurements](docs/restore-tests.md#reproduce-on-a-separate-desktop) on a separate test desktop.

For development, build the embedded UI first.

```powershell
npm.cmd --prefix ui ci
npm.cmd --prefix ui run build
dotnet run --project src
```

Edit [the panel](ui/main.tsx) and [its theme](ui/styles.css), then rebuild the UI before restarting the app. The components use the [New York v4 registry](https://ui.shadcn.com/r/styles/new-york-v4/slider.json). Local changes point the `cn` import at [the shared helper](ui/lib/utils.ts) and label each slider thumb for screen readers. [DimmerPanel.cs](src/DimmerPanel.cs) handles the messages between the panel and Windows.

**Use the [Windows checks workflow](https://github.com/meow-at-me/window-dimmer/actions/workflows/windows.yml) or a dedicated test desktop.** The interactive tests below open windows, register shortcuts and can interrupt typing or cause visible changes. The optional benchmark repeatedly opens and closes the panel. The first command runs just the basic checks. For interactive runs, quit the app first and leave the test desktop unlocked and unobstructed.

```powershell
dotnet run --project tests -c Release
dotnet run --project tests -c Release -- --edges --desktop --input --catalog
dotnet run --project tests -c Release -- --capture --text
dotnet run --project tests -c Release -- --focus
dotnet run --project tests -c Release -- --latency
dotnet run --project tests -c Release -- --fallback --preview --idle
dotnet run --project tests -c Release -- --browsers
dotnet run --project tests -c Release -- --vscode
dotnet run --project tests -c Release -- --obsidian
dotnet run --project tests -c Release -- --office
```

The desktop test samples a few pixels inside temporary windows. The text test writes a verified comparison to `artifacts\brightness-test.png`. The timing test measures the first adjustment, repeated adjustments and window tracking. The preview and recovery tests render sample titles and write PNG files to `artifacts`. The browser check opens a local HTML file in temporary profiles for Chrome and Edge when installed at their default paths. The optional UI test uses Python Playwright and an installed Edge browser.

The VS Code test opens two temporary files with a test profile and a local editing extension. The Obsidian test uses a temporary vault, profile and pop-out window. The Office test opens blank documents and plays a full-screen slide show. Run it when you can spare the desktop. Tests skip Obsidian and Office apps that are already open. Use `--ppt` for PowerPoint alone. The idle test waits for the normal 45-second timer.

```powershell
python -m pip install playwright
python tests\test_panel.py
```

</details>

The shadcn components carry their [MIT license](ui/components/ui/LICENSE.md). The application also embeds dependency notices for the UI bundle, [.NET](docs/runtime-notices.txt) and [WebView2](docs/webview2-notices.txt).
