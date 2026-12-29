# Window Dimmer

Dim a bright PDF to 60%, keep a video at 100%, and turn down a chat window to 40%. Even two windows of the same app can have different brightness levels.

**[Download the Windows installer](https://github.com/meow-at-me/window-dimmer/releases/latest/download/WindowDimmer-Setup-x64.msi)** · [Portable EXE](https://github.com/meow-at-me/window-dimmer/releases/latest/download/WindowDimmer.exe) · [Release notes and checksums](https://github.com/meow-at-me/window-dimmer/releases/latest)

![Window Dimmer in Light and Dark modes. Two Chrome windows have independent levels, alongside KakaoTalk and Edge.](docs/preview.png)

Windows x64 only. The screenshots show the actual controls with sample window titles.

## Try it in a minute

1. **Choose one download.** For a regular installation, open `WindowDimmer-Setup-x64.msi` and launch **Window Dimmer** from the Start menu. To try it without installing, save `WindowDimmer.exe` in a folder you plan to keep and run it there.
2. **Open two windows.** In Chrome or Edge, press `Ctrl + N` to open a separate window. Place the two windows side by side.
3. **Dim just one.** Point at the first window. Hold `Alt + Shift` and scroll down. Each notch lowers its level by 5 percentage points. The other window stays at 100%.
4. **Restore it.** Hold the same keys and press the mouse wheel like a button. You can also click the percentage next to the window in the panel.

If you use a trackpad or a mouse without a middle button, open the panel and drag a slider. The app icon is in the notification area near the clock, sometimes under **Show hidden icons** (`^`). Running the EXE again also reopens the panel.

> The app adds a translucent black layer to each dimmed window. **100%** is the original picture and **10%** is the minimum. These percentages describe the software dimming level. Your monitor's backlight setting stays the same.

## Controls

| What you want to do | Default control | Which window changes |
| --- | --- | --- |
| Make it darker | `Alt + Shift` + scroll down | The window under the pointer |
| Make it brighter | `Alt + Shift` + scroll up | The window under the pointer |
| Restore the original level | `Alt + Shift` + middle-click | The window under the pointer |
| Make it darker or brighter | `Ctrl + Alt + Page Down` or `Ctrl + Alt + Page Up` | The active window |
| Restore the original level | `Ctrl + Alt + Home` | The active window |
| Pick a level from the panel | Drag a slider, or focus it with `Tab` and use the arrow keys | The window on that row |

- **Pause** temporarily clears the dimming and releases the shortcuts. **Resume** brings the previous levels back.
- **Reset all** clears every level, including paused ones.
- **×** or **Esc** hides the main panel. Dimming stays on. From Settings, **Esc** returns to the list first.
- The **power icon** quits Window Dimmer. You can also right-click the tray icon and select **Quit Window Dimmer**. Quitting restores every window.

### How windows are identified

Each top-level window gets its own level. Switching browser tabs, moving the window, or minimizing and restoring it keeps the level. For separate brightness on two tabs, drag one tab into a new window. A newly opened window starts at 100%. Closing a window clears its level when Windows destroys that window. Some messaging apps hide their windows instead, so the old level can return when you reopen them.

## Make it yours

Open the panel and select **Settings** in the upper right.

<img src="docs/settings.png" width="410" alt="Appearance, mouse wheel, keyboard and startup preferences in Window Dimmer">

| Setting | What it changes |
| --- | --- |
| **Appearance** | Choose **System**, **Light**, or **Dark**. System follows your Windows app theme when you open the panel. |
| **Mouse wheel** | Pick the keys to hold while scrolling or middle-clicking. If `Alt + Shift` changes your input language, try `Ctrl + Alt`. |
| **Keyboard** | Choose a modifier pair for Page Up, Page Down and Home. Set either shortcut group to **Off** to free those keys. |
| **Show brightness indicator** | Show the level briefly over the target when you use a shortcut. |
| **Launch at sign-in** | Start in the tray when you sign in. This is off by default. For the portable version, keep the EXE at the same path after turning this on. |

Changes save immediately. Appearance and control preferences live in `%LOCALAPPDATA%\WindowDimmer\settings.json`. The optional sign-in shortcut lives in `shell:startup`. Dimming levels last only for the current windows.

## Installation, updates and removal

The downloads include the .NET runtime. The panel uses [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/en-us/microsoft-edge/webview2/#download). If the panel asks for it, install the Evergreen Runtime and reopen Window Dimmer. You don't need Node.js, Git or a development environment to run the app.

The early builds are unsigned. If Windows shows an unfamiliar publisher warning, verify the download before deciding whether to run it. In PowerShell, from the download folder, run the command for your file and compare its hash with [SHA256SUMS.txt](https://github.com/meow-at-me/window-dimmer/releases/latest/download/SHA256SUMS.txt) from the same release.

```powershell
Get-FileHash .\WindowDimmer-Setup-x64.msi -Algorithm SHA256
Get-FileHash .\WindowDimmer.exe -Algorithm SHA256
```

- **Update** — Quit the running copy, then run the new MSI or replace the portable EXE. Use one distribution at a time.
- **Remove an installed copy** — Quit the app. Open **Windows Settings → Apps → Installed apps**, find **Window Dimmer**, and choose **Uninstall**.
- **Remove a portable copy** — Turn off **Launch at sign-in**, quit the app, and delete the EXE.
- **Forget preferences** — After removing the app, you can delete the remaining `%LOCALAPPDATA%\WindowDimmer` folder to clear preferences and the WebView2 profile.

## Troubleshooting

| Symptom | Try this |
| --- | --- |
| The wheel scrolls the page instead | Check that dimming is active, the wheel shortcut is enabled, and you are holding only the selected pair of keys. Try the slider to check whether the window is supported. |
| The wrong window changes | Mouse shortcuts follow the pointer. Keyboard shortcuts follow the active window. Click the intended window before using the keyboard. |
| A window is missing | Open it on the current desktop, then reopen the panel. Background processes, most floating tools, shell surfaces and windows without a title are filtered out. |
| A keyboard shortcut is unavailable | Choose another keyboard combination in Settings. Another application may already own the current one. |
| A dark patch gets out of place | Pause and resume, or choose **Reset all** from the tray. If needed, quit Window Dimmer. Closing the process removes its overlays. |
| It looks different on a recording | A screen capture can include the overlay while an individual app capture can omit it. Check your recording preview. |

## What works and what needs more testing

The first release targets everyday desktop windows. Tests on Windows 11 x64 covered overlapping windows of the same process, pointer pass-through, moving, resizing, minimizing, restoring, closing, pause and reset. Separate Chrome and Edge test profiles were used to check the overlay bounds, pointer target, indicator and reset. KakaoTalk was detected in the window list. Individual chat windows still need hands-on testing.

The next round of testing focuses on four areas.

1. **Mixed display scaling.** Move a dimmed window between displays at different scales, then maximize it. Check all four edges and watch for a delay during fast movement.
2. **Messaging and special windows.** Test separate chats, always-on-top tools, menus, and custom window shapes. Report any dark area that remains after its window is hidden.
3. **Full-screen and protected surfaces.** Check browser full-screen video, games, elevated apps and virtual desktop changes. Exclusive full-screen and protected content may bypass the overlay.
4. **Long sessions.** Check responsiveness and memory use with many dimmed windows, particularly after sleep and resume.

[Report a problem](https://github.com/meow-at-me/window-dimmer/issues/new) with your Windows version, display scaling, app name, shortcut and the shortest steps that reproduce it. Remove personal titles, messages and URLs from screenshots.

## How it works

A C# desktop process tracks native window handles. It positions a click-through, non-activating layered window immediately above each target and follows changes in position and stacking order. Setting a window to 100% removes its layer. No screen capture or browser extension is needed for dimming.

The tray panel uses React, TypeScript, Tailwind CSS and [shadcn/ui](https://ui.shadcn.com/). Its [Slider](ui/components/ui/slider.tsx), [Switch](ui/components/ui/switch.tsx), buttons, tabs, tooltips, separators and key labels come from the shadcn registry. The build embeds the panel, fonts and styles into the EXE. WebView2 displays the local page. Window titles and icons are used to populate the list in memory. Window Dimmer does not upload window contents or store a browsing history.

The panel releases its WebView after 45 seconds in the tray. The dimming engine and shortcuts keep running. Opening the panel again can take a moment.

<details>
<summary><strong>Build from source and run tests</strong></summary>

Use Windows x64, the .NET 10 SDK and Node.js 24 with npm. The first build downloads dependencies from npm and NuGet. WiX builds the per-user installer.

```powershell
git clone https://github.com/meow-at-me/window-dimmer.git
Set-Location window-dimmer
.\build.ps1
```

Find the EXE, MSI and checksums in `artifacts\release`. For a portable build only, run `.\build.ps1 -SkipInstaller`.

For development, build the embedded UI first.

```powershell
npm.cmd --prefix ui ci
npm.cmd --prefix ui run build
dotnet run --project src
```

Edit [the panel](ui/main.tsx) and [its theme](ui/styles.css), then rebuild the UI before restarting the app. The components use the [New York v4 registry](https://ui.shadcn.com/r/styles/new-york-v4/slider.json). Local changes point the `cn` import at [the shared helper](ui/lib/utils.ts) and label each slider thumb for screen readers. [DimmerPanel.cs](src/DimmerPanel.cs) handles the messages between the panel and Windows.

Quit the running app before testing its global hotkeys. Run screen tests on an unlocked desktop. Keep the test windows unobstructed.

```powershell
dotnet run --project tests -c Release
dotnet run --project tests -c Release -- --desktop --input --preview --catalog
dotnet run --project tests -c Release -- --browsers
```

The desktop test samples a few pixels inside temporary windows. The preview test renders sample titles and writes PNG files to `artifacts`. The browser check opens a local HTML file in temporary profiles for Chrome and Edge when installed at their default paths. The optional UI test uses Python Playwright and an installed Edge browser.

```powershell
python -m pip install playwright
python tests\test_panel.py
```

</details>

The shadcn components carry their [MIT license](ui/components/ui/LICENSE.md). The application also embeds dependency notices for the UI bundle, [.NET](docs/runtime-notices.txt) and [WebView2](docs/webview2-notices.txt).
