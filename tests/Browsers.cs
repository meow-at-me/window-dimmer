using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Forms = System.Windows.Forms;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    // Optional integration check. Only touches a local file opened with a disposable browser profile.
    private static void Browser(string name, string executable, string? media = null)
    {
        if (!File.Exists(executable))
        {
            Console.WriteLine($"SKIP {name}: browser not installed at the default location.");
            return;
        }

        string marker = "DimmerTest-" + Guid.NewGuid().ToString("N");
        var folder = Directory.CreateTempSubdirectory("WindowDimmer-");
        string page = Path.Combine(folder.FullName, marker + (media == "PDF" ? ".pdf" : ".html"));
        if (media == "PDF") WriteTestPdf(page);
        else if (media == "video")
            File.WriteAllText(page, $$"""
                <!doctype html><title>{{marker}} loading</title><video autoplay muted playsinline></video>
                <script>
                const c = document.createElement('canvas'), v = document.querySelector('video')
                c.width = 480; c.height = 240
                const g = c.getContext('2d')
                v.srcObject = c.captureStream(30)
                let n = 0, callbacks = 0, presented = 0, submittedAt = 0, mediaMs = 0, stalls = 0
                setInterval(() => {
                  g.fillStyle = '#767676'; g.fillRect(0, 0, 480, 240)
                  g.fillStyle = '#fff'; g.font = '22px sans-serif'; g.fillText('Sample frame ' + n++, 50, 90)
                }, 33)
                function sample(_, frame) {
                  const stamp = Math.round(performance.timeOrigin + frame.presentationTime)
                  if (submittedAt && stamp - submittedAt >= 650) stalls++
                  submittedAt = stamp
                  callbacks++
                  presented = frame.presentedFrames
                  mediaMs = Math.round(frame.mediaTime * 1000)
                  v.requestVideoFrameCallback(sample)
                }
                v.requestVideoFrameCallback(sample)
                // A live page can still report a stopped video. Title delivery
                // alone cannot count as a new submission to the compositor.
                setInterval(() => {
                  const q = v.getVideoPlaybackQuality()
                  document.title = '{{marker}}|' + [Date.now(), n, callbacks, presented, submittedAt,
                    mediaMs, q.totalVideoFrames, q.droppedVideoFrames, +document.hidden,
                    +v.paused, v.readyState, stalls].join('|') + '|'
                }, 50)
                </script>
                """);
        else File.WriteAllText(page, $"<!doctype html><title>{marker}</title><h1>Window Dimmer</h1><p>Testing {name}</p>");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden,
            ArgumentList =
            {
                $"--user-data-dir={Path.Combine(folder.FullName, "profile")}",
                "--no-first-run", "--no-default-browser-check", "--disable-background-networking",
                "--disable-background-mode", "--disable-sync", "--disable-extensions",
                "--window-position=120,110", "--window-size=520,350", "--app=" + new Uri(page).AbsoluteUri
            }
        };
        using var browser = Process.Start(start) ?? throw new InvalidOperationException("Browser launch failed");
        try
        {
            WindowItem? item = null;
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed < TimeSpan.FromSeconds(30) && item == null)
            {
                Pump(220);
                // Reveal only our matching test page, without stealing the user's keyboard focus.
                EnumWindows((hwnd, state) =>
                {
                    GetWindowThreadProcessId(hwnd, out uint pid);
                    if (pid != browser.Id) return true;
                    var title = new StringBuilder(512);
                    GetWindowText(hwnd, title, title.Capacity);
                    if (!title.ToString().Contains(marker, StringComparison.Ordinal)) return true;
                    if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) ShowWindow(hwnd, 4);
                    SetWindowPos(hwnd, Top, 0, 0, 0, 0, NoSize | NoMove | NoActivate);
                    return false;
                }, 0);
                item = WindowCatalog.List().FirstOrDefault(w => w.App == name && w.Title.Contains(marker, StringComparison.Ordinal));
            }
            Check(item != null, name + " test window discovered");
            var target = item!.Target;
            if (media != null) name += " " + media;
            // Keep other desktop windows away from the hit-test point of the temporary page.
            SetWindowPos(target.Hwnd, Topmost, 160, 180, 760, 540, NoActivate);
            Pump(400);
            var before = Frame(target.Hwnd);
            var center = new Point((before.Left + before.Right) / 2, (before.Top + before.Bottom) / 2);
            bool PointerHitsTarget()
            {
                nint hit = GetAncestor(WindowFromPoint(center), 2);
                if (hit == target.Hwnd) return true;
                var hitClass = new StringBuilder(128);
                GetClassName(hit, hitClass, hitClass.Capacity);
                Console.WriteLine($"Test point covered by window class {hitClass} at {center}.");
                return false;
            }
            Check(PointerHitsTarget(), name + " reference point visible");
            using var controller = new Brightness();
            if (media == "video") VideoProgress(controller, target, marker);
            controller.Set(target, 55);
            Pump(500);
            var shade = controller.Overlay(target);
            Check(shade != 0 && GetWindow(target.Hwnd, Prev) == shade && IsWindowVisible(shade), name + " overlay placement");
            GetWindowRect(shade, out var bounds);
            Check(bounds == Frame(target.Hwnd), name + " exact frame match");
            Check(PointerHitsTarget(), name + " passes pointer input");
            controller.Set(target, 125);
            Pump(400);
            CheckLayer(controller.Overlay(target), 125, name + " brightening");
            Check(PointerHitsTarget(), name + " pointer passes through brightening layer");
            Console.WriteLine($"TEST {name} restore");
            RestoreTrials(controller, target, 4);
            controller.Set(target, 55);
            Pump(240);
            CheckLayer(controller.Overlay(target), 55, name + " dimming");
            var indicator = new LevelPopup();
            using var shortcuts = new Shortcuts((window, delta) =>
            {
                if (window != target) return;
                controller.Set(window, delta == 0 ? 100 : controller.Level(window) + delta);
                indicator.Display(window, controller.Level(window));
            });
            shortcuts.AdjustAt(center, -120);
            Pump(230);
            Check(controller.Level(target) == 50 && indicator.IsVisible, name + " wheel step and popup");
            Check(PointerHitsTarget(), name + " popup passes pointer input");
            shortcuts.AdjustAt(center, -120);
            shortcuts.Configure(new Settings { Keys = Mods.None, Wheel = Mods.None }, true);
            Check(!shortcuts.AdjustAt(center, -120), name + " paused input passes through");
            shortcuts.Configure(new Settings { Keys = Mods.None, Wheel = Mods.None }, false);
            Pump(140);
            Check(controller.Level(target) == 50, name + " pending wheel event ignored across pause and resume");
            nint toReset = controller.Overlay(target);
            shortcuts.AdjustAt(center, 0);
            Pump(150);
            indicator.Dismiss();
            indicator.Close();
            Check(toReset != 0 && !IsWindow(toReset) && controller.Overlay(target) == 0 && controller.Level(target) == 100,
                name + " restores original brightness");
        }
        finally
        {
            if (!browser.HasExited) browser.CloseMainWindow();
            WaitForTestApp(browser);
            RemoveProfile(folder);
        }
    }

    private readonly record struct VideoSample(long At, long Drawn, long Callbacks, long Presented,
        long SubmittedAt, long MediaMs, long Total, long Dropped, long Hidden, long Paused, long Ready, long Stalls);

    private static void VideoProgress(Brightness controller, Target target, string marker)
    {
        const int budget = 650;
        var title = new StringBuilder(512);
        string prefix = marker + "|";
        VideoSample Read()
        {
            title.Clear();
            GetWindowText(target.Hwnd, title, title.Capacity);
            string text = title.ToString();
            int start = text.IndexOf(prefix, StringComparison.Ordinal);
            if (start < 0) return default;
            var fields = text[(start + prefix.Length)..].Split('|');
            Span<long> a = stackalloc long[12];
            if (fields.Length <= a.Length) return default;
            for (int i = 0; i < a.Length; i++)
                if (!long.TryParse(fields[i], out a[i])) return default;
            return new(a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7], a[8], a[9], a[10], a[11]);
        }

        // The marker is visible even before playback, so the initially hidden
        // browser can be shown without first needing a video frame.
        var warm = Stopwatch.StartNew();
        VideoSample sample;
        do
        {
            Pump(40);
            sample = Read();
        } while ((sample.Presented < 10 || sample.Hidden != 0 || sample.Paused != 0) &&
                 warm.Elapsed.TotalSeconds < 10);
        Check(sample.Presented >= 10 && sample.Hidden == 0 && sample.Paused == 0,
            $"visible canvas video ready, draws={sample.Drawn} callbacks={sample.Callbacks} " +
            $"hidden={sample.Hidden} paused={sample.Paused} readyState={sample.Ready}");

        var failures = new List<string>();
        long initialStalls = sample.Stalls;
        long maxStalls = initialStalls;
        void Observe(int level, bool apply)
        {
            var before = Read();
            string phase = apply ? "initial" : "steady";
            // Include Set in the transition budget. A pre-application submission
            // delivered late through the title does not count as a new frame.
            long begin = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var clock = Stopwatch.StartNew();
            if (apply)
            {
                controller.Set(target, level);
                Console.WriteLine($"VIDEO apply={level}% elapsed={clock.Elapsed.TotalMilliseconds:F1}ms");
            }
            long applied = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (level == 100) Check(controller.Overlay(target) == 0, "unadjusted video control");
            else CheckLayer(controller.Overlay(target), level, $"video at {level}%");

            var last = before;
            var first = before;
            int reports = 0;
            bool hidden = before.Hidden != 0, paused = before.Paused != 0;
            double firstMs = -1;
            while (clock.ElapsedMilliseconds < budget)
            {
                Forms.Application.DoEvents();
                var next = Read();
                double elapsed = clock.Elapsed.TotalMilliseconds;
                if (elapsed > budget) break;
                if (next.At >= begin && next.At > last.At)
                {
                    last = next;
                    reports++;
                    maxStalls = Math.Max(maxStalls, next.Stalls);
                    hidden |= next.Hidden != 0;
                    paused |= next.Paused != 0;
                    if (firstMs < 0 && next.SubmittedAt >= applied && next.SubmittedAt <= begin + budget &&
                        next.Presented > before.Presented && next.Callbacks > before.Callbacks &&
                        next.MediaMs > before.MediaMs)
                    {
                        first = next;
                        firstMs = elapsed;
                    }
                }
                Thread.Sleep(5);
            }
            long age = begin + budget - last.SubmittedAt;
            string status = before.At == 0 || reports == 0 ? "missing-telemetry" :
                hidden ? "hidden" : paused ? "paused" :
                last.Drawn <= before.Drawn ? "canvas-stalled" :
                last.Callbacks == before.Callbacks && last.Total > before.Total ? "frames-without-callback" :
                firstMs < 0 ? "no-fresh-video-frame" :
                age < -5 || age > budget / 2 || last.SubmittedAt <= first.SubmittedAt ||
                last.Presented <= first.Presented || last.Callbacks <= first.Callbacks ||
                last.MediaMs <= first.MediaMs ? "no-late-video-progress" : "progress";
            Console.WriteLine($"VIDEO {level}% {phase} window={budget}ms reports={reports} " +
                $"draws={last.Drawn - before.Drawn} callbacks={last.Callbacks - before.Callbacks} " +
                $"presented={last.Presented - before.Presented} mediaDelta={last.MediaMs - before.MediaMs}ms " +
                $"total={last.Total - before.Total} dropped={last.Dropped - before.Dropped} " +
                $"firstObserved={firstMs:F1}ms lastAge={age}ms hidden={hidden} paused={paused} readyState={last.Ready} " +
                $"stallsSinceWarmup={maxStalls - initialStalls} status={status}");
            if (status != "progress") failures.Add($"{level}% {phase} {status}");
        }
        foreach (int level in new[] { 100, 50, 125, 100 })
        {
            Observe(level, apply: true);
            Observe(level, apply: false);
        }
        // Keep the final unadjusted control even after a stall. Later recovery
        // can diagnose a regression but cannot turn a missed deadline into a pass.
        if (maxStalls > initialStalls) failures.Add("inter-frame gap >= 650ms");
        Check(failures.Count == 0, "video progress at 100/50/125/100% within 650ms " + string.Join(", ", failures));
    }

    private static void WriteTestPdf(string path)
    {
        const string stream = "BT /F1 16 Tf 60 700 Td (Window Dimmer reading sample 0123456789) Tj ET\n";
        string[] objects = [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            $"<< /Length {stream.Length} >>\nstream\n{stream}endstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"
        ];
        var pdf = new StringBuilder("%PDF-1.4\n");
        var table = new StringBuilder("xref\n0 6\n0000000000 65535 f \n");
        for (int i = 0; i < objects.Length; i++)
        {
            table.Append($"{pdf.Length:0000000000} 00000 n \n");
            pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        int offset = pdf.Length;
        pdf.Append(table).Append($"trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n{offset}\n%%EOF\n");
        File.WriteAllText(path, pdf.ToString(), Encoding.ASCII);
    }
}
