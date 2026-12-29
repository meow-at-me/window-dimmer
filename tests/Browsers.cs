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
    private static void Browser(string name, string executable)
    {
        if (!File.Exists(executable))
        {
            Console.WriteLine($"SKIP {name}: browser not installed at the default location.");
            return;
        }

        string marker = "DimmerTest-" + Guid.NewGuid().ToString("N");
        var folder = Directory.CreateTempSubdirectory("WindowDimmer-");
        string page = Path.Combine(folder.FullName, "test.html");
        File.WriteAllText(page, $"<!doctype html><title>{marker}</title><h1>Window Dimmer</h1><p>Testing {name}</p>");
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
            shortcuts.AdjustAt(center, 0);
            Pump(150);
            indicator.Dismiss();
            indicator.Close();
            Check(!IsWindow(shade), name + " restores original brightness");
        }
        finally
        {
            if (!browser.HasExited)
            {
                browser.CloseMainWindow();
                if (!browser.WaitForExit(4000))
                {
                    browser.Kill(entireProcessTree: true);
                    browser.WaitForExit(3000);
                }
            }
            if (folder.Parent?.FullName.TrimEnd(Path.DirectorySeparatorChar) ==
                Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)
                && folder.Name.StartsWith("WindowDimmer-", StringComparison.Ordinal))
            {
                try { folder.Delete(recursive: true); }
                catch (IOException) { Console.WriteLine("The temporary profile is still in use."); }
            }
        }
    }
}
