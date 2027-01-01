using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Forms = System.Windows.Forms;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    private sealed class CaptureUnavailable(string reason) : Exception(reason) { }

    private sealed class CaptureMarks : Forms.Form
    {
        internal int Sequence;
        protected override bool ShowWithoutActivation => true;

        public CaptureMarks()
        {
            Text = "DimmerSource" + Guid.NewGuid().ToString("N");
            AutoScaleMode = Forms.AutoScaleMode.None;
            FormBorderStyle = Forms.FormBorderStyle.None;
            DoubleBuffered = true;
            TopMost = true;
        }

        protected override void OnPaint(Forms.PaintEventArgs e)
        {
            // Two guard stripes, two independent midtones and a four-bit
            // challenge. A frozen stream cannot confirm a new challenge.
            for (int i = 0; i < 8; i++)
            {
                int value = i switch
                {
                    0 => 0, 1 => 255, 2 or 3 => ((i + Sequence) & 1) == 0 ? 96 : 128,
                    _ => ((Sequence >> (i - 4)) & 1) * 255
                };
                using var brush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(value, value, value));
                e.Graphics.FillRectangle(brush, i * ClientSize.Width / 8, 0, ClientSize.Width / 8, ClientSize.Height);
            }
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct CaptureClick
    {
        [FieldOffset(8)] public int Dx;
        [FieldOffset(20)] public uint MouseFlags;
    }

    [DllImport("user32.dll", EntryPoint = "SendInput", SetLastError = true)]
    private static extern uint StartCaptureClick(uint count, [In] CaptureClick[] clicks, int size);
    [DllImport("user32.dll", EntryPoint = "FindWindowExW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint CaptureChild(nint parent, nint after, string name, string? caption);

    // CI entry point: return BrowserCapture(). Exit 77 is an unverified
    // environment, never a successful test. Each surface runs on its own VM.
    private static int BrowserCapture()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("DIMMER_RUNNER") != "github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS") != "Windows" ||
            !OperatingSystem.IsWindows() || !Environment.Is64BitProcess || !Environment.UserInteractive)
            throw new InvalidOperationException("Browser capture is restricted to an interactive GitHub-hosted Windows VM.");

        string chrome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            @"Google\Chrome\Application\chrome.exe");
        if (!File.Exists(chrome) || Forms.Screen.AllScreens.Length != 1)
        {
            Console.WriteLine("UNVERIFIED Chrome and a single isolated monitor are required");
            return 77;
        }
        string? surface = Environment.GetEnvironmentVariable("DIMMER_SURFACE");
        if (surface is not ("window" or "monitor"))
            throw new InvalidOperationException("Expected exactly one capture surface.");
        var folder = Directory.CreateTempSubdirectory("WindowDimmer-");
        try
        {
            MeasureBrowserCapture(chrome, surface, folder);
            Console.WriteLine($"PASS Chrome {surface} capture retained both source grays at 100/50/125/100%");
            return 0;
        }
        catch (CaptureUnavailable e)
        {
            Console.WriteLine($"UNVERIFIED Chrome {surface} capture {e.Message}");
            return 77;
        }
        catch (Exception e)
        {
            Console.WriteLine($"FAIL Chrome {surface} capture {e.GetType().Name} {e.Message}");
            return 1;
        }
        finally { RemoveProfile(folder); }
    }

    private static void MeasureBrowserCapture(string chrome, string surface, DirectoryInfo folder)
    {
        var screen = Monitor(MonitorFromPoint(new Point(0, 0), 2)).Bounds;
        if (screen.Width < 900 || screen.Height < 500)
            throw new CaptureUnavailable("insufficient room for two disjoint windows");
        using var backdrop = new Sample(screen.Left, screen.Top, "Synthetic background");
        using var marks = new CaptureMarks();
        using var controller = new Brightness();
        if (!SetWindowPos(backdrop.Handle, Topmost, screen.Left, screen.Top, screen.Width, screen.Height, NoActivate))
            throw new CaptureUnavailable("synthetic background could not be positioned");
        marks.Show();
        if (!SetWindowPos(marks.Handle, Topmost, screen.Left + 32, screen.Top + 110, 320, 176, NoActivate))
            throw new CaptureUnavailable("source could not be positioned");
        Forms.Cursor.Position = new System.Drawing.Point(screen.Left + 60, screen.Top + 150);
        Pump(150);
        var area = Frame(marks.Handle);
        var target = new Target(marks.Handle, (uint)Environment.ProcessId, GetWindowThreadProcessId(marks.Handle, out _));
        string token = "DimmerProbe" + Guid.NewGuid().ToString("N");
        string page = Path.Combine(folder.FullName, "probe.html");
        bool indicators = Environment.GetEnvironmentVariable("DIMMER_CAPTURE_INDICATOR") == "true";
        File.WriteAllText(page, CapturePage(token, surface, area, screen, indicators ? 15 : 12));
        int x = screen.Left + 390, y = screen.Top + 40;
        int width = Math.Min(640, screen.Width - 410), height = Math.Min(420, screen.Height - 100);
        // Chromium's test-only picker switches are defined in
        // https://chromium.googlesource.com/chromium/src/+/lkgr/chrome/common/chrome_switches.h#138
        // Keep transient activation, origin checks, the sandbox and display affinity intact.
        var start = new ProcessStartInfo(chrome)
        {
            UseShellExecute = false,
            ArgumentList =
            {
                "--user-data-dir=" + Path.Combine(folder.FullName, "profile"),
                "--no-first-run", "--no-default-browser-check", "--disable-background-networking",
                "--disable-background-mode", "--disable-sync", "--disable-extensions",
                $"--window-position={x},{y}", $"--window-size={width},{height}",
                surface == "window" ? "--auto-select-window-capture-source-by-title=" + marks.Text
                    : "--auto-select-screen-capture-source",
                "--app=" + new Uri(page).AbsoluteUri
            }
        };
        using var browser = Process.Start(start) ?? throw new CaptureUnavailable("Chrome did not start");
        nint host = 0;
        try
        {
            string[] Read(nint h)
            {
                GetWindowThreadProcessId(h, out var pid);
                if (pid != browser.Id) return [];
                var title = new StringBuilder(256);
                GetWindowText(h, title, title.Capacity);
                string text = title.ToString();
                int at = text.IndexOf(token + "|", StringComparison.Ordinal);
                return at < 0 ? [] : text[(at + token.Length + 1)..].Split('|');
            }
            bool Wait(Func<bool> condition, int milliseconds)
            {
                var timer = Stopwatch.StartNew();
                do
                {
                    if (browser.HasExited) return false;
                    Pump(20);
                    if (condition()) return true;
                } while (timer.ElapsedMilliseconds < milliseconds);
                return false;
            }
            // Allow the same cold start period as the browser integration tests.
            // Never send input unless this process exposes the unique page token.
            var launch = Stopwatch.StartNew();
            if (!Wait(() =>
            {
                EnumWindows((h, _) =>
                {
                    if (Read(h).Length == 0) return true;
                    host = h;
                    return false;
                }, 0);
                return host != 0;
            }, 30000))
                throw new CaptureUnavailable($"local probe page unavailable after {launch.ElapsedMilliseconds}ms, browser exited={browser.HasExited}");
            Console.WriteLine($"STREAM {surface} local page ready in {launch.ElapsedMilliseconds}ms");

            SetWindowPos(host, Topmost, x, y, width, height, NoActivate | Show);
            SetForegroundWindow(host);
            Point Stripe(int i) => new(area.Left + (2 * i + 1) * area.Width / 16, area.Top + area.Height / 2);
            bool Uncovered()
            {
                if (Forms.Screen.AllScreens.Length != 1 || !target.Alive || Frame(marks.Handle) != area ||
                    Frame(host).Left <= area.Right) return false;
                for (int i = 0; i < 8; i++)
                    if (WindowFromPoint(Stripe(i)) != marks.Handle) return false;
                return true;
            }
            // Activate only our freshly loaded local page's focused button. No
            // clicks or keystrokes are sent to a browser picker or permission UI.
            if (!Wait(() => Read(host) is ["ready" or "hover", ..] && GetForegroundWindow() == host, 6000) ||
                !Uncovered())
                throw new CaptureUnavailable("focused local button or unobstructed markers unavailable");
            Pump(650);
            var rect = Frame(host);
            for (int attempt = 0; attempt < 5; attempt++)
            {
                Forms.Cursor.Position = new System.Drawing.Point(rect.Left + rect.Width / 2 + attempt * 8, rect.Top + rect.Height / 2);
                Pump(100);
                if (GetForegroundWindow() != host || !GetCursorPos(out var here) ||
                    GetAncestor(WindowFromPoint(here), 2) != host) break;
                StartCaptureClick(1, [new() { MouseFlags = 1, Dx = 3 }], Marshal.SizeOf<CaptureClick>());
                if (Wait(() => Read(host) is ["hover", ..], 800)) break;
            }
            if (Read(host) is not ["hover", ..] ||
                !Uncovered() || !GetCursorPos(out var p) || GetAncestor(WindowFromPoint(p), 2) != host ||
                GetForegroundWindow() != host)
            {
                GetCursorPos(out var point);
                var hit = WindowFromPoint(point);
                Console.WriteLine($"STREAM {surface} host={Frame(host)} point={point} class={ClassOf(hit)} " +
                    $"hit={GetAncestor(hit, 2) == host} focus={GetForegroundWindow() == host} clear={Uncovered()} " +
                    $"state={Read(host) switch { [var state, ..] => state, _ => "no marker" }}");
                throw new CaptureUnavailable("pointer did not reach the synthetic test button");
            }
            if (StartCaptureClick(2, [new() { MouseFlags = 2 }, new() { MouseFlags = 4 }],
                Marshal.SizeOf<CaptureClick>()) != 2) throw new CaptureUnavailable("button activation unavailable");

            int referenceA = 0, referenceB = 0;
            void Observe(int level, int sequence)
            {
                marks.Sequence = sequence;
                marks.Refresh();
                string phase = "";
                bool received = Wait(() =>
                {
                    string[] status = Read(host);
                    if (status.Length != 0 && status[0] != phase)
                    {
                        phase = status[0];
                        Console.WriteLine($"STREAM {surface} phase={phase}");
                        if (phase == "calibrating" && status.Length >= 7)
                            Console.WriteLine($"STREAM {surface} dimensions={status[1]}x{status[2]} guard={status[3]}/{status[4]} reference={status[5]}/{status[6]}");
                    }
                    if (status is ["unavailable", ..])
                        throw new CaptureUnavailable("picker, secure context or requested display surface unavailable");
                    if (status is ["gap", ..]) throw new CaptureUnavailable("muted track or missing video callback");
                    if (status is ["error", ..]) throw new InvalidOperationException("Captured marker changed or stream stopped");
                    if (status is not ["sample", var tag, var first, var second, ..] ||
                        !int.TryParse(tag, out int current) || current != sequence ||
                        !int.TryParse(first, out int a) || !int.TryParse(second, out int b)) return false;
                    if (!Uncovered()) throw new CaptureUnavailable("source geometry or visibility changed");
                    if ((sequence & 1) != 0) (a, b) = (b, a);
                    if (sequence == 0) (referenceA, referenceB) = (a, b);
                    if (Math.Abs(a - 96) > 4 || Math.Abs(b - 128) > 4 ||
                        Math.Abs(a - referenceA) > 4 || Math.Abs(b - referenceB) > 4)
                        throw new InvalidOperationException($"Wrong captured grays at {level}% challenge {sequence}");
                    Console.WriteLine($"CAPTURE {surface} level={level}% challenge={sequence} gray96={a} gray128={b}");
                    return true;
                }, sequence == 0 ? 12000 : 2500);
                if (!received && sequence == 0) throw new CaptureUnavailable($"no verified initial marker, phase={phase}");
                if (!received) throw new TimeoutException($"Stale {surface} capture at {level}% challenge {sequence}");
            }
            Observe(100, 0);
            controller.Prepare();
            int sequence = 0;
            nint prior = 0;
            void MeasureLevel(int level, bool showIndicator)
            {
                controller.Set(target, level);
                Pump(200);
                var layer = controller.Overlay(target);
                void VerifyLayer()
                {
                    if (controller.Overlay(target) != layer || controller.Level(target) != level)
                        throw new InvalidOperationException("Layer or target level changed during capture");
                    if (level == 100) Check(layer == 0 && (prior == 0 || !IsWindowVisible(prior)), "unadjusted source");
                    else
                    {
                        CheckLayer(layer, level, "protected source overlay");
                        if (GetWindow(marks.Handle, Prev) != layer || !GetWindowRect(layer, out var bounds) ||
                            bounds != area || (level > 100) != IsWindowVisible(CaptureChild(layer, 0, "Magnifier", null)))
                            throw new InvalidOperationException("Wrong overlay placement or local brightness mode");
                    }
                    Check(GetWindowDisplayAffinity(marks.Handle, out var mode) && mode == 0,
                        "the synthetic source remains capturable");
                }
                if (showIndicator)
                {
                    var popup = new LevelPopup();
                    try
                    {
                        popup.Display(target, level, Appearance.Dark);
                        WaitForComposition();
                        void VerifyPopup()
                        {
                            VerifyLayer();
                            nint h = popup.Handle;
                            if (!popup.IsVisible || IsIconic(h) || Cloaked(h) || !GetWindowRect(h, out var r) ||
                                !GetWindowDisplayAffinity(h, out var mode) || mode != ExcludeFromCapture)
                                throw new InvalidOperationException("Indicator hidden or missing capture protection");
                            // Hit testing skips the click-through popup. Verify stacking separately.
                            nint above = layer == 0 ? marks.Handle : layer;
                            for (int i = 0; i < 256 && above != 0 && above != h; i++) above = GetWindow(above, Prev);
                            // Both grays must be inside the painted center, away from rounded corners.
                            int margin = Math.Max(4, r.Height / 4);
                            if (above != h || !Uncovered() || Stripe(2).X < r.Left + margin ||
                                Stripe(3).X >= r.Right - margin || Stripe(2).Y < r.Top + margin ||
                                Stripe(2).Y >= r.Bottom - margin)
                                throw new CaptureUnavailable("indicator did not cover both synthetic gray samples");
                        }
                        VerifyPopup();
                        Observe(level, ++sequence);
                        VerifyPopup();
                        Console.WriteLine($"INDICATOR-CAPTURE {surface} level={level}% challenge={sequence} verified");
                    }
                    finally { popup.Close(); }
                }
                else
                    for (int i = 0; i < 3; i++)
                    {
                        VerifyLayer();
                        Observe(level, ++sequence);
                        VerifyLayer();
                    }
                prior = layer;
            }
            foreach (int level in new[] { 100, 50, 125, 100 }) MeasureLevel(level, false);
            // The remaining four-bit tags require new frames after the popup is visible.
            if (indicators)
                foreach (int level in new[] { 50, 125, 100 }) MeasureLevel(level, true);
        }
        finally
        {
            if (host != 0 && GetWindowThreadProcessId(host, out var pid) != 0 && pid == browser.Id)
                PostMessage(host, 0x10, 0, 0);
            WaitForTestApp(browser);
        }
    }

    private static string CapturePage(string token, string surface, Rect area, Rect screen, int lastChallenge)
    {
        Rect source = surface == "window" ? area : screen;
        string nonce = Guid.NewGuid().ToString("N");
        return $$$"""
            <!doctype html><meta charset="utf-8">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'nonce-{{{nonce}}}'; style-src 'nonce-{{{nonce}}}'; media-src blob:; connect-src 'none'; form-action 'none'; base-uri 'none'">
            <style nonce="{{{nonce}}}">button {position:fixed; inset:0; width:100%; height:100%}</style>
            <title>{{{token}}}|loading|</title>
            <button autofocus>Check synthetic markers</button>
            <script nonce="{{{nonce}}}">
            const button = document.querySelector('button')
            const report = (...parts) => document.title = '{{{token}}}|' + parts.join('|') + '|'
            let started = false, stream, armed = false, done = false, lastTag = 0, presented = 0
            function stop(reason) {
              if (done) return
              done = true
              if (stream) for (const t of stream.getTracks()) t.stop()
              if (reason) report(reason)
            }
            function ready() {
              if (started) return
              const focused = document.hasFocus() && document.activeElement === button
              report(focused ? (button.matches(':hover') ? 'hover' : 'ready') : 'loading', Date.now())
            }
            addEventListener('focus', () => { if (!started) {button.focus(); ready()} })
            button.addEventListener('pointermove', ready)
            button.addEventListener('pointerleave', () => {if (!started) report('ready')})
            addEventListener('pagehide', () => stop())
            button.focus()
            const refresh = setInterval(ready, 100)
            ready()
            button.addEventListener('click', async event => {
              started = true
              clearInterval(refresh)
              report('selecting')
              const surface = '{{{surface}}}'
              try {
                if (!event.isTrusted || !navigator.userActivation.isActive || !isSecureContext ||
                    !navigator.mediaDevices?.getDisplayMedia) return stop('unavailable')
                stream = await navigator.mediaDevices.getDisplayMedia({
                  audio: false, video: {displaySurface: surface}, selfBrowserSurface: 'exclude',
                  monitorTypeSurfaces: surface === 'window' ? 'exclude' : 'include', surfaceSwitching: 'exclude'
                })
                const [track] = stream.getVideoTracks()
                report('track')
                if (!track || track.getSettings().displaySurface !== surface || stream.getAudioTracks().length)
                  return stop('unavailable')
                track.onended = () => stop(armed ? 'error' : 'unavailable')
                track.onmute = () => { if (armed) stop('gap') }
                const v = document.createElement('video')
                v.muted = true
                v.srcObject = stream
                report('connecting')
                await v.play()
                report('playing')
                // Read only eight individual points in the synthetic stripes.
                // Never insert video into the document, retain frames or transmit media.
                const c = document.createElement('canvas')
                c.width = 8
                c.height = 1
                const g = c.getContext('2d', {willReadFrequently:true})
                const sample = (_, frame) => {
                  try {
                    if (done) return
                    if (armed && (track.muted || v.readyState < 2 || frame.presentedFrames !== presented + 1))
                      return stop('gap')
                    presented = frame.presentedFrames
                    v.requestVideoFrameCallback(sample)
                    if (track.muted || v.readyState < 2) return
                    if (track.getSettings().displaySurface !== surface) return stop('error')
                    const sx = v.videoWidth / {{{source.Width}}}, sy = v.videoHeight / {{{source.Height}}}
                    if (Math.abs(sx / sy - 1) > .02) return stop(armed ? 'error' : 'unavailable')
                    for (let i = 0; i < 8; i++) {
                      const x = {{{area.Left - source.Left}}} + (i + .5) * {{{area.Width}}} / 8
                      const y = {{{area.Top - source.Top}}} + {{{area.Height}}} / 2
                      g.drawImage(v, Math.floor(x*sx), Math.floor(y*sy), 1, 1, i, 0, 1, 1)
                    }
                    const pixels = g.getImageData(0,0,8,1).data
                    let ok = true, tag = 0
                    for (let i = 0; i < 8; i++) {
                      const r = pixels[4*i]
                      if (Math.abs(r-pixels[4*i+1]) > 4 || Math.abs(r-pixels[4*i+2]) > 4) ok = false
                      if (i === 0 && r > 4 || i === 1 && r < 251) ok = false
                      if (i >= 4) {
                        if (r >= 251) tag |= 1 << (i-4)
                        else if (r > 4) ok = false
                      }
                    }
                    const a = pixels[8], b = pixels[12]
                    const odd = tag & 1
                    if (Math.abs(a - (odd ? 128 : 96)) > 4 || Math.abs(b - (odd ? 96 : 128)) > 4) ok = false
                    if (!ok || !armed && tag !== 0) {
                      if (armed) stop('error')
                      else report('calibrating', v.videoWidth, v.videoHeight, pixels[0], pixels[4], a, b)
                      return
                    }
                    armed = true
                    if (tag < lastTag || tag > lastTag + 1) return stop('error')
                    lastTag = tag
                    report('sample', tag, a, b)
                    if (tag === {{{lastChallenge}}}) stop()
                  } catch { stop(armed ? 'error' : 'unavailable') }
                }
                v.requestVideoFrameCallback(sample)
              } catch { stop('unavailable') }
            }, {once:true})
            </script>
            """;
    }
}
