using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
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
                <!doctype html><title>Loading video</title><video autoplay muted playsinline></video>
                <script>
                const c = document.createElement('canvas'), v = document.querySelector('video')
                c.width = 480; c.height = 240
                const g = c.getContext('2d')
                v.srcObject = c.captureStream(30)
                let n = 0
                setInterval(() => {
                  g.fillStyle = '#767676'; g.fillRect(0, 0, 480, 240)
                  g.fillStyle = '#fff'; g.font = '22px sans-serif'; g.fillText('Sample frame ' + n++, 50, 90)
                }, 33)
                function sample(_, frame) {
                  if (frame.presentedFrames >= 10) document.title = '{{marker}} ' + frame.presentedFrames
                  v.requestVideoFrameCallback(sample)
                }
                v.requestVideoFrameCallback(sample)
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
            if (media == "video")
            {
                string Title()
                {
                    var title = new StringBuilder(256);
                    GetWindowText(target.Hwnd, title, title.Capacity);
                    return title.ToString();
                }
                var beforeFrame = Title();
                Pump(650);
                Check(beforeFrame.Contains(marker) && Title() != beforeFrame, "video continues to present frames while brightened");
            }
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
