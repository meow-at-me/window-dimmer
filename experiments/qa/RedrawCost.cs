using System;
using System.Diagnostics;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    private static void RedrawCost()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("DIMMER_RUNNER") != "github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS") != "Windows" || !Environment.UserInteractive)
            throw new InvalidOperationException("A disposable hosted Windows desktop is required.");

        // Keep source-window work out of process and exercise the real WinEvent path.
        string file = Environment.ProcessPath!;
        var start = new ProcessStartInfo(file) { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden };
        if (file.EndsWith("dotnet.exe", StringComparison.OrdinalIgnoreCase)) start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add("--latency-target");
        using var fixture = Process.Start(start)!;
        Target target = default;
        try
        {
            var startup = Stopwatch.StartNew();
            while (!fixture.HasExited && target == default && startup.Elapsed.TotalSeconds < 10)
            {
                Pump(60);
                EnumWindows((h, _) =>
                {
                    GetWindowThreadProcessId(h, out uint pid);
                    if (pid == fixture.Id && ClassOf(h) == "WindowDimmer.LatencyFixture")
                        target = WindowCatalog.Identify(h);
                    return target == default;
                }, 0);
            }
            Check(target.Alive && target.Pid == fixture.Id, "isolated redraw fixture");
            using var focus = new Forms.Form { Text = "Redraw focus", ShowInTaskbar = false, Width = 180, Height = 90 };
            focus.Show();
            focus.Activate();
            Pump();
            Check(GetForegroundWindow() == focus.Handle, "redraw focus established");
            int lost = 0;
            focus.Deactivate += (_, _) => lost++;
            using var engine = new Brightness();
            using var process = Process.GetCurrentProcess();
            engine.Prepare();
            nint hwnd = target.Hwnd, boost = 0, child = 0;
            var bounds = Frame(hwnd);
            var point = new Point(bounds.Left + 40, bounds.Top + 40);
            void ShowSource(int command)
            {
                if (fixture.HasExited || !target.Alive) throw new InvalidOperationException("Lost redraw fixture");
                RequestShow(hwnd, command);
            }

            // Observe queued messages without subclassing, polling or changing the timer.
            // WM_TIMER counts the entire dispatcher. Only the owned Magnifier contributes
            // WM_PAINT. The separate --redraw probe checks actual composed colors.
            int paints = 0, timers = 0, boostTimers = 0;
            long last = 0, maxGap = 0;
            void Observe(ref MSG msg, ref bool handled)
            {
                if (msg.message == 0x113)
                {
                    timers++;
                    if (boost != 0 && msg.hwnd == boost) boostTimers++;
                }
                if (msg.message != 15 || child == 0 || msg.hwnd != child) return;
                long now = Stopwatch.GetTimestamp();
                maxGap = Math.Max(maxGap, now - last);
                last = now;
                paints++;
            }

            void Measure(string phase, int level, int seconds = 6, bool minimized = false, bool hidden = false)
            {
                nint layer = engine.Overlay(target);
                bool visible = !minimized && !hidden;
                bool painting = visible && level == 125;
                bool Valid()
                {
                    if (!target.Alive || fixture.HasExited || lost != 0 || GetForegroundWindow() != focus.Handle ||
                        engine.Warning.Length != 0 || engine.Level(target) != level || engine.Overlay(target) != layer ||
                        IsIconic(hwnd) != minimized || IsWindowVisible(hwnd) == hidden ||
                        !GetWindowDisplayAffinity(hwnd, out uint source) || source != 0 ||
                        (visible && (Frame(hwnd) != bounds || WindowFromPoint(point) != hwnd))) return false;
                    if (level == 100) return engine.Count == 0 && layer == 0 &&
                        (boost == 0 || !IsWindow(boost) || !IsWindowVisible(boost));
                    return engine.Count == 1 && IsWindowVisible(layer) == visible &&
                        GetWindowDisplayAffinity(layer, out uint mask) && mask == ExcludeFromCapture &&
                        GetLayeredWindowAttributes(layer, out _, out byte alpha, out uint flags) &&
                        (flags & 2) != 0 && alpha == Shade.Alpha(level) &&
                        (!visible || (GetWindow(hwnd, Prev) == layer && GetWindowRect(layer, out var r) && r == bounds)) &&
                        ChildOfLayer(layer, 0, "Magnifier", null) == child &&
                        (level != 125 || (layer == boost && child != 0 && IsWindowVisible(child) == visible));
                }

                // Calibrate the observer once, before resetting the timed counters.
                if (phase == "boost" && !InvalidateRect(child, 0, false))
                    throw new InvalidOperationException("UNVERIFIED magnifier invalidation");
                DispatchFor(TimeSpan.FromMilliseconds(450));
                if (phase == "boost" && paints == 0)
                    throw new InvalidOperationException("UNVERIFIED magnifier WM_PAINT observer");
                Check(Valid(), $"redraw {phase} initial focus, bounds and protection");
                var frame = new DispatcherFrame();
                var end = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(seconds) };
                end.Tick += (_, _) => { end.Stop(); frame.Continue = false; };
                process.Refresh();
                int handles = process.HandleCount;
                uint gdi = GetGuiResources(process.Handle, 0), user = GetGuiResources(process.Handle, 1);
                var cpu = process.TotalProcessorTime;
                paints = timers = boostTimers = 0;
                maxGap = 0;
                end.Start();
                int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
                var pause = GC.GetTotalPauseDuration();
                long allocated = GC.GetTotalAllocatedBytes(true), ui = GC.GetAllocatedBytesForCurrentThread();
                long begin = last = Stopwatch.GetTimestamp();
                Dispatcher.PushFrame(frame);
                long finish = Stopwatch.GetTimestamp();
                ui = GC.GetAllocatedBytesForCurrentThread() - ui;
                allocated = GC.GetTotalAllocatedBytes(true) - allocated;
                pause = GC.GetTotalPauseDuration() - pause;
                g0 = GC.CollectionCount(0) - g0;
                g1 = GC.CollectionCount(1) - g1;
                g2 = GC.CollectionCount(2) - g2;
                process.Refresh();
                double cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
                double wall = (finish - begin) / (double)Stopwatch.Frequency;
                double gap = Math.Max(maxGap, finish - last) * 1000d / Stopwatch.Frequency;
                Console.WriteLine($"REDRAW-COST phase={phase} level={level} seconds={wall:F3} bytes={allocated} " +
                    $"bytes_s={allocated / wall:F1} ui_bytes_s={ui / wall:F1} collections={g0}/{g1}/{g2} pause_ms={pause.TotalMilliseconds:F3} " +
                    $"cpu_ms={cpuMs:F1} one_core_pct={cpuMs / wall / 10:F3} handles={handles}->{process.HandleCount} " +
                    $"gdi={gdi}->{GetGuiResources(process.Handle, 0)} user={user}->{GetGuiResources(process.Handle, 1)} " +
                    $"timer_msgs={timers} timer_hz={timers / wall:F2} boost_timer_msgs={boostTimers} " +
                    $"paints={paints} paint_hz={paints / wall:F2} " +
                    $"max_silence_ms={(painting ? gap : 0):F2}");
                Check(Valid() && wall >= seconds - .05, $"redraw {phase} final focus, bounds, duration and protection");
                Check(painting ? paints > 0 && gap < 1000 : paints == 0, $"redraw {phase} paint liveness");
            }

            ComponentDispatcher.ThreadFilterMessage += Observe;
            try
            {
                Measure("original", 100);
                engine.Set(target, 50);
                Measure("dim", 50);
                engine.Set(target, 125);
                boost = engine.Overlay(target);
                Check(boost != 0 && (child = ChildOfLayer(boost, 0, "Magnifier", null)) != 0 &&
                    GetWindowThreadProcessId(child, out uint pid) != 0 && pid == process.Id, "owned magnifier child");
                Measure("boost", 125, 32);
                ShowSource(7); // SW_SHOWMINNOACTIVE
                Measure("minimized", 125, minimized: true);
                ShowSource(4);
                Measure("restored", 125);
                ShowSource(0);
                Measure("hidden", 125, hidden: true);
                ShowSource(4);
                Measure("reshown", 125);
                engine.Reset();
                Measure("reset", 100);
            }
            finally { ComponentDispatcher.ThreadFilterMessage -= Observe; }
        }
        finally
        {
            if (!fixture.HasExited && target.Alive) PostMessage(target.Hwnd, 0x10, 0, 0);
            WaitForTestApp(fixture);
        }
        Check(fixture.HasExited && fixture.ExitCode == 0, "redraw fixture exited normally");
        Console.WriteLine("REDRAW-COST COMPLETE");
    }
}
