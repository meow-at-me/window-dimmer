using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    private static void Resources(string phase)
    {
        using var p = Process.GetCurrentProcess();
        Console.WriteLine($"RESOURCES {phase} commit={p.PrivateMemorySize64 / 1048576d:F1} MiB " +
            $"handles={p.HandleCount} GDI={GetGuiResources(p.Handle, 0)} USER={GetGuiResources(p.Handle, 1)} " +
            $"managed={GC.GetTotalMemory(false) / 1048576d:F1} MiB " +
            $"collections={GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)} " +
            $"pause={GC.GetTotalPauseDuration().TotalMilliseconds:F2}ms");
    }

    // Leave the dispatcher asleep between real messages. The ordinary test
    // pump wakes up every 4 ms and would distort the idle CPU measurements.
    private static void DispatchFor(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var end = new DispatcherTimer(DispatcherPriority.Normal) { Interval = duration };
        end.Tick += (_, _) => { end.Stop(); frame.Continue = false; };
        end.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void Power(bool cover, bool reverse)
    {
        using var controller = new Brightness();
        using var fixture = new Sample(120, 80, "Idle CPU");
        using var p = Process.GetCurrentProcess();
        using var compositor = DesktopCompositor(p.SessionId);
        TimeSpan? CompositorCpu()
        {
            try
            {
                compositor?.Refresh();
                return compositor?.TotalProcessorTime;
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            { return null; }
        }
        var target = new Target(fixture.Handle, (uint)p.Id, GetWindowThreadProcessId(fixture.Handle, out _));
        controller.Prepare();
        void Measure(string state)
        {
            Pump(250);
            Console.WriteLine($"MEASURE {state}");
            p.Refresh();
            var dwmBefore = CompositorCpu();
            var cpu = p.TotalProcessorTime;
            long bytes = GC.GetTotalAllocatedBytes(true);
            var start = Stopwatch.StartNew();
            DispatchFor(TimeSpan.FromSeconds(8));
            double seconds = start.Elapsed.TotalSeconds;
            p.Refresh();
            var delta = (p.TotalProcessorTime - cpu).TotalMilliseconds;
            long allocated = GC.GetTotalAllocatedBytes(true) - bytes;
            var dwmDelta = CompositorCpu() - dwmBefore;
            string usage = dwmDelta is { } value ? $"{value.TotalMilliseconds / seconds / 10:F2}%" : "unavailable";
            Console.WriteLine($"CPU {state} cpu={delta:F1} ms over {seconds:F2} s one-core={delta / seconds / 10:F2}% allocated={allocated} bytes session-dwm={usage}");
        }
        if (cover)
        {
            CoverLoad(controller, target, Measure, reverse);
            return;
        }
        Measure("ready");
        controller.Set(target, 50);
        Measure("dim");
        controller.Set(target, 125);
        Check(controller.Level(target) == 125, "power fixture boosted");
        Measure("boost");
        ShowWindow(target.Hwnd, 6);
        controller.Refresh();
        Check(!IsWindowVisible(controller.Overlay(target)), "power fixture minimized");
        Measure("minimized");
        ShowWindow(target.Hwnd, 4);
        controller.SetPaused(true);
        Measure("paused");
        controller.Reset();
        Measure("reset");
    }

    // A covered window can remain visible to USER32 and retain its live surface.
    // Compare identical layouts with adjustment off, dimmed and brightened.
    private static void CoverLoad(Brightness controller, Target target, Action<string> measure, bool reverse)
    {
        if (Environment.GetEnvironmentVariable("DIMMER_RUNNER") != "github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
            throw new InvalidOperationException("Requires a disposable Windows runner");
        using var front = new Sample(0, 0, "Opaque foreground sample");
        var area = Monitor(MonitorFromPoint(new Point(0, 0), 2)).Work;
        int x = area.Left + 24, y = area.Top + 24;
        int width = Math.Min(960, area.Width - 48), height = Math.Min(600, area.Height - 48);
        Check(width >= 320 && height >= 240 &&
            SetWindowPos(target.Hwnd, Topmost, x, y, width, height, NoActivate | Show),
            $"protected load fixture {width}x{height}");
        var cases = new[] { (100, 0), (50, 0), (125, 0), (125, 50), (50, 50), (100, 50),
                            (100, 100), (50, 100), (125, 100) };
        if (reverse) Array.Reverse(cases);
        foreach (var (level, covered) in cases)
        {
            if (covered == 0) ShowWindow(front.Handle, 0);
            else if (!SetWindowPos(front.Handle, Topmost, x - 4, y - 4,
                width * covered / 100 + 8, height + 8, NoActivate | Show))
                throw new InvalidOperationException("Failed to position foreground sample");
            controller.Set(target, level);
            Pump(300);
            void Verify()
            {
                bool Hit(int offset, nint expected) =>
                    WindowFromPoint(new Point(x + offset, y + height / 2)) == expected;
                var layer = controller.Overlay(target);
                Check(Hit(width / 4, covered == 0 ? target.Hwnd : front.Handle) &&
                    Hit(width * 3 / 4, covered == 100 ? front.Handle : target.Hwnd) &&
                    !IsIconic(target.Hwnd) && controller.Level(target) == level &&
                    (level == 100 ? layer == 0 : GetWindow(target.Hwnd, Prev) == layer),
                    $"coverage={covered} level={level} hit test and stacking");
                if (level != 100) CheckLayer(layer, level, "background layer");
            }
            Verify();
            measure($"level{level}-cover{covered}");
            Verify();
        }
    }

    private static Process? DesktopCompositor(int session)
    {
        Process? selected = null;
        foreach (var process in Process.GetProcessesByName("dwm"))
        {
            try
            {
                if (selected == null && process.SessionId == session) selected = process;
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            { /* The runner may not expose a desktop compositor process. */ }
            if (selected != process) process.Dispose();
        }
        return selected;
    }

    private static void Soak(bool boost, bool rapid)
    {
        // Equal counts exercise transitions, not hours of timer or memory pressure.
        const int transitions = 2880;
        if (rapid && (Environment.GetEnvironmentVariable("DIMMER_RUNNER") != "github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true"))
            throw new InvalidOperationException("Rapid cycles require a disposable hosted runner");
        int minutes = int.TryParse(Environment.GetEnvironmentVariable("DIMMER_TEST_MINUTES"), out int requested)
            ? Math.Clamp(requested, 1, 480) : 480;
        using var p = Process.GetCurrentProcess();
        using var controller = new Brightness();
        using var a = new Sample(70, 80, "Long session A");
        using var b = new Sample(360, 80, "Long session B");
        var first = new Target(a.Handle, (uint)p.Id, GetWindowThreadProcessId(a.Handle, out _));
        var second = new Target(b.Handle, (uint)p.Id, GetWindowThreadProcessId(b.Handle, out _));
        controller.Prepare();
        controller.Set(first, boost ? 125 : 50);
        controller.Set(second, 75);
        Pump(500);
        var initial = controller.Overlay(first);
        var other = controller.Overlay(second);
        bool Valid(Target target, nint layer, int expected) =>
            controller.Overlay(target) == layer && controller.Level(target) == expected &&
            IsWindowVisible(layer) && GetWindow(target.Hwnd, Prev) == layer &&
            GetWindowRect(layer, out var bounds) && bounds == Frame(target.Hwnd) &&
            GetLayeredWindowAttributes(layer, out _, out var alpha, out var flags) &&
            (flags & 2) != 0 && alpha == Shade.Alpha(expected) &&
            GetWindowDisplayAffinity(layer, out var affinity) && affinity == ExcludeFromCapture;
        Check(initial != other && Valid(first, initial, boost ? 125 : 50) && Valid(second, other, 75),
            "two independent, protected layers at startup");
        var timer = Stopwatch.StartNew();
        int cycles = 0;
        long gdi = GetGuiResources(p.Handle, 0), user = GetGuiResources(p.Handle, 1);
        Resources("start");
        while (rapid ? cycles < transitions : timer.Elapsed < TimeSpan.FromMinutes(minutes))
        {
            DispatchFor(rapid ? TimeSpan.FromMilliseconds(55) : TimeSpan.FromSeconds(10));
            cycles++;
            int expected = (boost ? 125 : 50) + cycles % 2 * 5;
            controller.Set(first, expected);
            if (cycles % 6 == 0)
            {
                controller.SetPaused(true);
                if (IsWindowVisible(initial) || IsWindowVisible(other))
                    throw new InvalidOperationException("One or both layers visible while paused");
                DispatchFor(rapid ? TimeSpan.FromMilliseconds(20) : TimeSpan.FromSeconds(1));
                controller.SetPaused(false);
            }
            if (controller.Count != 2 || !Valid(first, initial, expected) || !Valid(second, other, 75) ||
                controller.Warning.Length != 0)
                throw new InvalidOperationException("Long session lost a layer or its capture exclusion");
            if (cycles == 1 || cycles % 30 == 0)
            {
                Resources(rapid ? $"cycle {cycles}" : $"minute {timer.Elapsed.TotalMinutes:F1}");
                if (GetGuiResources(p.Handle, 0) > gdi + 20 || GetGuiResources(p.Handle, 1) > user + 20)
                    throw new InvalidOperationException("Native resource growth");
            }
        }
        Resources("finish");
        controller.Reset();
        DispatchFor(TimeSpan.FromMilliseconds(300));
        Check(controller.Count == 0 && !IsWindowVisible(initial) && !IsWindowVisible(other),
            "both long-session layers hidden on reset");
        Resources("endurance reset");
        if (rapid)
            Check(cycles == transitions, $"{cycles} rapid cycles, {cycles / 6} resumes, boost={boost}, seconds={timer.Elapsed.TotalSeconds:F1}");
        else
            Check(timer.Elapsed.TotalMinutes >= minutes, $"{minutes} minutes, {cycles} cycles, boost={boost}");
    }

    private static void Stress(Brightness controller, Target target, Point point)
    {
        if (Environment.GetEnvironmentVariable("DOTNET_GCConserveMemory") is string requested)
        {
            var value = GC.GetConfigurationVariables().FirstOrDefault(pair =>
                pair.Key.Contains("ConserveMem", StringComparison.OrdinalIgnoreCase));
            Console.WriteLine($"HEAP requested={requested} actual={value.Key ?? "unreported"}:{value.Value}");
        }
        _ = System.Windows.Application.Current ?? new System.Windows.Application
            { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
        controller.Prepare();
        var popup = new LevelPopup();
        int applied = 0;
        controller.Set(target, 60);
        using var keys = new Shortcuts((window, delta) =>
        {
            if (window != target) throw new InvalidOperationException("Wrong wheel recipient");
            controller.Set(window, controller.Level(window) + delta);
            popup.Display(window, controller.Level(window));
            applied++;
        });
        try
        {
            popup.Prepare(Appearance.System);
            Pump();
            Resources("wheel start");
            long bytes = GC.GetTotalAllocatedBytes(true);
            List<double> times = [];
            for (int i = 1; i <= 10000; i++)
            {
                var clock = Stopwatch.StartNew();
                if (!keys.AdjustAt(point, i % 2 == 1 ? 120 : -120)) throw new InvalidOperationException("Input missed");
                SpinUntil(() => applied == i, "wheel callback");
                times.Add(clock.Elapsed.TotalMilliseconds);
                if (controller.Level(target) != (i % 2 == 1 ? 65 : 60) || !popup.IsVisible)
                    throw new InvalidOperationException("Unexpected level");
                if (i % 2500 == 0) Resources($"wheel {i}");
            }
            Console.WriteLine($"METRIC wheel allocated {(GC.GetTotalAllocatedBytes(true) - bytes) / applied} bytes/input including harness");
            Report("wheel to callback completion", times);
            Check(applied == 10000, "10000 wheel callbacks and correct levels");
        }
        finally { popup.Close(); controller.Reset(); }

        using var editor = new Forms.Form { Text = "Test editor" };
        editor.Show();
        int switches = 0;
        controller.Set(target, 55);
        for (int i = 0; i < 1000; i++)
        {
            nint next = i % 2 == 0 ? target.Hwnd : editor.Handle;
            bool accepted = SetForegroundWindow(next);
            try { SpinUntil(() => GetForegroundWindow() == next, "foreground switch"); }
            catch (TimeoutException)
            {
                nint active = GetForegroundWindow();
                Console.WriteLine($"SWITCH failed index={i} accepted={accepted} target={next == target.Hwnd} " +
                    $"activeTarget={active == target.Hwnd} activeEditor={active == editor.Handle} " +
                    $"activeLayer={active == controller.Overlay(target)} noForeground={active == 0}");
                throw;
            }
            Forms.Application.DoEvents();
            if (GetForegroundWindow() == next && controller.Level(target) == 55) switches++;
        }
        Check(switches == 1000, "1000 foreground switches without focus loss");
        var panel = new DimmerPanel(controller, new Settings(),
            () => [new WindowItem(target, "Sample", "Editor", null)]);
        try
        {
            panel.Open();
            var until = DateTime.UtcNow.AddSeconds(20);
            while (!panel.Ready && DateTime.UtcNow < until) Pump(30);
            Check(panel.Ready, "stress panel ready");
            panel.Hide();
            Pump(250);
            var first = panel.Web;
            Resources("panel warm");
            for (int i = 1; i <= 500; i++)
            {
                panel.Open();
                Pump(20);
                if (!panel.IsVisible || !panel.Ready || !ReferenceEquals(first, panel.Web) || panel.IsActive)
                    throw new InvalidOperationException("Panel was replaced or activated");
                panel.Hide();
                Pump(20);
                if (i % 100 == 0) Resources($"panel {i}");
            }
            Check(!panel.IsVisible && controller.Level(target) == 55, "500 rapid WebView2 panel reopen cycles");
        }
        finally { panel.Close(); controller.Reset(); }
        editor.Hide();
        Pump(500);
        var windows = new List<Sample>();
        try
        {
            using var p = Process.GetCurrentProcess();
            foreach (int count in new[] { 1, 5, 10, 20, 50 })
            {
                while (windows.Count < count)
                {
                    int i = windows.Count;
                    var w = new Sample(10 + i * 5, 20 + i * 3, $"Window {i}");
                    windows.Add(w);
                    controller.Set(new Target(w.Handle, (uint)p.Id, GetWindowThreadProcessId(w.Handle, out _)), 50);
                }
                Pump(250);
                Check(controller.Count == count && windows.All(w => IsWindowVisible(controller.Overlay(
                    new Target(w.Handle, (uint)p.Id, GetWindowThreadProcessId(w.Handle, out _))))), $"{count} live layers");
                Resources($"layers {count}");
                TimeSpan cpu = p.TotalProcessorTime;
                long alloc = GC.GetTotalAllocatedBytes(true);
                var watch = Stopwatch.StartNew();
                for (int i = 0; i < 200; i++) controller.Refresh();
                double duration = watch.Elapsed.TotalMilliseconds;
                long used = GC.GetTotalAllocatedBytes(true) - alloc;
                p.Refresh();
                Console.WriteLine($"METRIC {count} layers x200 repair wall={duration:F1} ms cpu={(p.TotalProcessorTime - cpu).TotalMilliseconds:F1} ms allocated={used} bytes");
            }
        }
        finally
        {
            controller.Reset();
            foreach (var w in windows) w.Dispose();
        }
        Pump(300);
        Resources("after reset");
    }

    private static void MultiBoost()
    {
        using var a = new Sample(45, 100, "Boost A");
        using var b = new Sample(350, 100, "Boost B");
        using var c = new Sample(45, 320, "Boost C");
        using var controller = new Brightness();
        controller.Prepare();
        var adjusted = new[] { a, b, c }.Select(w =>
            new Target(w.Handle, (uint)Environment.ProcessId, GetWindowThreadProcessId(w.Handle, out _))).ToArray();
        foreach (bool overlap in new[] { false, true })
        {
            if (overlap)
            {
                b.SetBounds(60, 115, 270, 160);
                c.SetBounds(75, 130, 270, 160);
            }
            Console.WriteLine($"TEST three simultaneous boosts overlap={overlap}");
            foreach (var window in adjusted)
            {
                controller.Set(window, 95);
                CheckLayer(controller.Overlay(window), 95, "just below original");
                controller.Set(window, 100);
                Check(controller.Overlay(window) == 0, "no layer at 100%");
                var watch = Stopwatch.StartNew();
                controller.Set(window, 105);
                if (DwmFlush() != 0) throw new InvalidOperationException("Composition failed");
                Console.WriteLine($"METRIC boost {controller.Count} at 105% through DWM {watch.Elapsed.TotalMilliseconds:F2} ms");
                CheckLayer(controller.Overlay(window), 105, "just above original");
            }
            List<double> responsiveness = [];
            for (int i = 0; i < 50; i++)
            {
                DispatchFor(TimeSpan.FromMilliseconds(20));
                var watch = Stopwatch.StartNew();
                var frame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Input, () =>
                {
                    controller.Set(adjusted[i % 3], i % 2 == 0 ? 125 : 105);
                    frame.Continue = false;
                });
                Dispatcher.PushFrame(frame);
                responsiveness.Add(watch.Elapsed.TotalMilliseconds);
            }
            Report("three boosted windows, input to level change", responsiveness);
            foreach (var t in adjusted) controller.Set(t, 105);
            controller.SetPaused(true);
            Check(adjusted.All(t => !IsWindowVisible(controller.Overlay(t))), "pause all three boosted windows");
            controller.SetPaused(false);
            DispatchFor(TimeSpan.FromMilliseconds(200));
            Check(adjusted.All(t => IsWindowVisible(controller.Overlay(t)) && controller.Level(t) == 105),
                "resume all three boosted windows");
            Resources("three boosted windows");
            controller.Reset();
        }
    }
}
