using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    // No existing Office file is opened, saved, or closed. Run on an unlocked test
    // desktop. Only the new, unsaved documents below are under test.
    private static void Office(bool slidesOnly)
    {
        var failures = new List<string>();
        void Run(string name, string process, Action<object> test)
        {
            var type = Type.GetTypeFromProgID(name + ".Application");
            if (type == null || Process.GetProcessesByName(process).Length > 0)
            {
                Console.WriteLine($"SKIP {name} (unavailable or already open)");
                return;
            }
            object? app = null;
            try
            {
                app = Activator.CreateInstance(type)!;
                test(app);
            }
            catch (Exception error)
            {
                failures.Add(name);
                Console.WriteLine($"FAIL {name}: {error.GetType().Name} {error.Message}");
            }
            finally
            {
                if (app != null) Marshal.ReleaseComObject(app);
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }

        Run("PowerPoint", "POWERPNT", PowerPoint);
        if (!slidesOnly)
        {
            Run("Word", "WINWORD", session => DocumentWindow(session, false));
            Run("Excel", "EXCEL", session => DocumentWindow(session, true));
        }
        if (failures.Count != 0) throw new InvalidOperationException("Office failures: " + string.Join(", ", failures));
    }

    private static Target OfficeTarget(int window, string label)
    {
        Pump(350);
        nint top = GetAncestor(window, 2);
        var name = new StringBuilder(256);
        GetClassName(top, name, 256);
        Console.WriteLine($"{label} class {name}, style {ExStyle(top):X}, visible={IsWindowVisible(top)}, cloaked={Cloaked(top)}, titled={GetWindowTextLength(top) > 0}");
        var item = WindowCatalog.List().FirstOrDefault(i => i.Target.Hwnd == top);
        Check(item != null, label + " is listed");
        Check(label.StartsWith(item!.App, StringComparison.Ordinal), label + " has a friendly app name");
        return item!.Target;
    }

    private static string ClassOf(nint hwnd)
    {
        var name = new StringBuilder(256);
        GetClassName(hwnd, name, name.Capacity);
        return name.ToString();
    }

    private static int PresentationHandle(bool show, nint exclude = 0, bool windowed = false)
    {
        var timer = Stopwatch.StartNew();
        do
        {
            Pump(180);
            var pids = Process.GetProcessesByName("POWERPNT").Select(p => (uint)p.Id).ToHashSet();
            var candidates = new List<nint>();
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out var pid);
                if (pids.Contains(pid) && h != exclude && IsWindowVisible(h) && !Cloaked(h))
                    candidates.Add(h);
                return true;
            }, 0);
            var found = candidates.FirstOrDefault(h => show
                ? ClassOf(h).Equals("screenClass", StringComparison.OrdinalIgnoreCase) ||
                    (windowed && ClassOf(h).Equals("PPTFrameClass", StringComparison.OrdinalIgnoreCase))
                : ClassOf(h).Equals("PPTFrameClass", StringComparison.OrdinalIgnoreCase));
            if (found != 0) return (int)found;
            if (timer.ElapsedMilliseconds > 4000)
                throw new InvalidOperationException("PowerPoint windows: " + string.Join(", ", candidates.Select(ClassOf)));
        } while (true);
    }

    private static void CheckLiveWindow(Brightness controller, Target target, int level, string label)
    {
        SetForegroundWindow(target.Hwnd);
        Pump(250);
        // Check a visible client point first. A modal prompt or another app over the
        // center would otherwise look like an input interception by the overlay.
        var frame = Frame(target.Hwnd);
        var area = frame.Intersect(Monitor(MonitorFromWindow(target.Hwnd, 2)).Bounds);
        var pt = new Point(area.Left + area.Width / 2, area.Top + area.Height / 2);
        nint Hit() => GetAncestor(WindowFromPoint(pt), 2);
        bool FindVisiblePoint()
        {
            foreach (int dx in new[] { 5, 3, 7, 2, 8 })
            foreach (int dy in new[] { 5, 4, 8, 6, 2 })
            {
                pt = new Point(area.Left + area.Width * dx / 10, area.Top + area.Height * dy / 10);
                if (Hit() == target.Hwnd) return true;
            }
            return false;
        }
        // Let PowerPoint manage its own full-screen playback window.
        bool raised = (ExStyle(target.Hwnd) & ExTopmost) == 0 && !label.EndsWith("show", StringComparison.Ordinal);
        if (raised)
        {
            if (!SetWindowPos(target.Hwnd, Topmost, 0, 0, 0, 0, NoMove | NoSize | NoActivate))
                Console.WriteLine($"Test window position change failed: {Marshal.GetLastWin32Error()}");
            Pump(550);
        }
        if (!FindVisiblePoint()) Console.WriteLine($"Covered by {ClassOf(Hit())} at {pt}, frame {frame}, top={ExStyle(target.Hwnd):X}, iconic={IsIconic(target.Hwnd)}");
        bool unobstructed = Hit() == target.Hwnd;
        nint reference = Hit();
        // Only read the blank presentation that this test created. The rendering
        // can differ between editing, windowed playback and full-screen playback.
        bool sample = unobstructed && label.EndsWith("show", StringComparison.Ordinal);
        int before = sample ? Red(pt.X, pt.Y) : 0;
        controller.Set(target, level);
        Pump(410);
        var overlay = controller.Overlay(target);
        Check(controller.Level(target) == level && overlay != 0 && IsWindowVisible(overlay), label + " applies the requested level");
        CheckLayer(overlay, level, label);
        Check(GetWindow(target.Hwnd, Prev) == overlay, label + " stacking order");
        GetWindowRect(overlay, out var rect);
        Check(rect == Frame(target.Hwnd), label + " overlay matches frame");
        if (unobstructed || FindVisiblePoint())
        {
            Check(Hit() == target.Hwnd, label + " pointer reaches the document");
            if (sample && before > 150)
                Pixel(pt.X, pt.Y, before, label + " capture preserves the original slide brightness");
            else if (label.EndsWith("show", StringComparison.Ordinal))
                Console.WriteLine("SKIP " + label + " reference pixel unavailable");
            Target delivered = default;
            using var input = new Shortcuts((window, delta) =>
            {
                delivered = window;
                if (window == target) controller.Set(window, controller.Level(window) + delta);
            });
            void Wheel(int steps, int expected)
            {
                delivered = default;
                // A foreground change between hit testing and dispatch is possible
                // while another application is starting. Reacquire a visible point.
                if (Hit() != target.Hwnd && !FindVisiblePoint())
                    throw new InvalidOperationException(label + " became covered before the wheel check");
                bool accepted = input.AdjustAt(pt, steps * 120);
                var timer = Stopwatch.StartNew();
                while (delivered == default && timer.ElapsedMilliseconds < 2000 && accepted) Pump(30);
                if (!accepted || delivered != target || controller.Level(target) != expected)
                    Console.WriteLine($"Wheel diagnostics accepted={accepted}, hit={ClassOf(Hit())}, " +
                        $"same={Hit() == target.Hwnd}, actual={controller.Level(target)}, delivered={delivered == target}");
                Check(accepted && delivered == target && controller.Level(target) == expected,
                    label + (steps < 0 ? " simulated wheel down selects the correct window" : " simulated wheel up restores the level"));
            }
            if (Hit() == target.Hwnd || FindVisiblePoint())
            {
                Wheel(-1, level - 5);
                Wheel(1, level);
            }
            else Console.WriteLine("SKIP " + label + " wheel check because the reference points are now covered");
        }
        else
        {
            Check(Hit() == reference, label + " covered portion stays behind foreground application");
            Console.WriteLine("SKIP " + label + " direct pointer check because another window covers the reference points");
        }
        controller.Set(target, 125);
        Pump(330);
        CheckLayer(controller.Overlay(target), 125, label + " brightening");
        if (sample && before > 150 && Hit() == target.Hwnd)
            Pixel(pt.X, pt.Y, before, label + " capture also unchanged after brightening");
        controller.Set(target, level);
        Pump(180);
        CheckLayer(controller.Overlay(target), level, label + " back to dimming");
        if (raised)
        {
            SetWindowPos(target.Hwnd, NotTopmost, 0, 0, 0, 0, NoMove | NoSize | NoActivate);
            for (int i = 0; i < 24; i++)
            {
                Pump(100);
                if ((ExStyle(overlay) & ExTopmost) == 0 && GetWindow(target.Hwnd, Prev) == overlay) break;
            }
            Check((ExStyle(overlay) & ExTopmost) == 0 && GetWindow(target.Hwnd, Prev) == overlay,
                label + " returns to ordinary stacking");
        }
    }

    private static void PowerPoint(object session)
    {
        dynamic app = session;
        if (app.Presentations.Count != 0) throw new InvalidOperationException("PowerPoint already in use.");
        using var controller = new Brightness();
        dynamic? a = null, b = null, show = null;
        try
        {
            app.Visible = -1;
            a = app.Presentations.Add(-1);
            a.Slides.Add(1, 12); // ppLayoutBlank
            a.Slides.Add(2, 12);
            dynamic first = a.Windows[1];
            first.WindowState = 1;
            first.Activate();
            Pump(700);
            var main = OfficeTarget(PresentationHandle(false), "PowerPoint editor");
            CheckLiveWindow(controller, main, 60, "PowerPoint editor");
            first.View.GotoSlide(2);
            Pump(300);
            Check((int)first.View.Slide.SlideIndex == 2 && controller.Level(main) == 60, "PowerPoint changes slide while dimmed");
            b = app.Presentations.Add(-1);
            b.Slides.Add(1, 12);
            dynamic second = b.Windows[1];
            second.WindowState = 1;
            second.Activate();
            var other = OfficeTarget(PresentationHandle(false, main.Hwnd), "PowerPoint second editor");
            Check(main != other && controller.Level(other) == 100, "PowerPoint separate windows have independent defaults");
            CheckLiveWindow(controller, other, 35, "PowerPoint second editor");
            Check(controller.Level(main) == 60 && controller.Count == 2, "PowerPoint independent levels");
            second.WindowState = 2; // ppWindowMinimized
            Pump(480);
            Check(!IsWindowVisible(controller.Overlay(other)), "PowerPoint minimize hides overlay");
            second.WindowState = 1; // ppWindowNormal
            second.Activate();
            Pump(480);
            Check(IsWindowVisible(controller.Overlay(other)) && controller.Level(other) == 35, "PowerPoint restore");
            b.Saved = -1;
            b.Close();
            b = null;
            Pump(550);
            Check(controller.Count == 1 && controller.Level(main) == 60, "PowerPoint closing one editor preserves the other");
            first.Activate();
            foreach (int mode in new[] { 2, 1 })
            {
                string label = mode == 2 ? "PowerPoint windowed show" : "PowerPoint full-screen show";
                a.SlideShowSettings.ShowType = mode;
                show = a.SlideShowSettings.Run();
                Pump(650);
                var slide = OfficeTarget(PresentationHandle(true, main.Hwnd, mode == 2), label);
                Check(slide != main && controller.Level(slide) == 100, label + " starts at original brightness");
                CheckLiveWindow(controller, slide, 75, label);
                show.Activate();
                show.View.GotoSlide(2);
                // PowerPoint can momentarily have no Slide object while transitioning.
                bool onSecond = false;
                for (int i = 0; i < 30 && !onSecond; i++)
                {
                    Pump(100);
                    onSecond = (int)show.View.CurrentShowPosition == 2;
                }
                Check(onSecond && controller.Level(slide) == 75 && IsWindowVisible(controller.Overlay(slide)),
                    label + " slide navigation");
                nint old = controller.Overlay(slide);
                show.View.Exit();
                show = null;
                Pump(600);
                Check(!IsWindowVisible(old) && controller.Level(main) == 60, label + " exit leaves no visible overlay");
            }
            controller.Reset();
            Check(controller.Count == 0, "PowerPoint restore all");
        }
        finally
        {
            controller.Reset();
            if (show != null) try { show.View.Exit(); } catch (COMException) { }
            if (b != null) { b.Saved = -1; b.Close(); }
            if (a != null) { a.Saved = -1; a.Close(); }
            if (app.Presentations.Count == 0 && app.ProtectedViewWindows.Count == 0) app.Quit();
        }
    }

    private static void DocumentWindow(object session, bool excel)
    {
        dynamic app = session;
        dynamic files = excel ? app.Workbooks : app.Documents;
        if (files.Count != 0) throw new InvalidOperationException("Office application already in use.");
        string label = excel ? "Excel" : "Word";
        using var controller = new Brightness();
        dynamic? document = null;
        try
        {
            document = files.Add();
            app.Visible = true;
            Pump(430);
            int window = excel ? (int)document.Windows[1].Hwnd : (int)document.ActiveWindow.Hwnd;
            var target = OfficeTarget(window, label);
            CheckLiveWindow(controller, target, 45, label);
            if (excel)
            {
                dynamic cell = document.Worksheets[1].Cells[1, 1];
                cell.Value2 = "Window Dimmer";
                Check((string)cell.Value2 == "Window Dimmer", "Excel cell edit while dimmed");
            }
            else
            {
                document.Content.Text = "Window Dimmer";
                Check(((string)document.Content.Text).Contains("Window Dimmer"), "Word text edit while dimmed");
            }
            controller.SetPaused(true);
            Check(!IsWindowVisible(controller.Overlay(target)), label + " pause");
            controller.SetPaused(false);
            Check(IsWindowVisible(controller.Overlay(target)), label + " resume");
            nint old = controller.Overlay(target);
            controller.Set(target, 100);
            Check(!IsWindow(old), label + " reset");
        }
        finally
        {
            controller.Reset();
            if (document != null)
            {
                if (excel) document.Close(false);
                else document.Close(0);
            }
            if (files.Count == 0) app.Quit();
        }
    }
}
