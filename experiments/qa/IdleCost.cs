using System;
using System.Diagnostics;
using System.Reflection;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    private static void IdleCost()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("DIMMER_RUNNER") != "github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS") != "Windows" || !Environment.UserInteractive)
            throw new InvalidOperationException("Requires a disposable hosted Windows desktop.");

        var work = Monitor(MonitorFromPoint(new Point(0, 0), 2)).Work;
        using var focus = new Forms.Form { Text = "Idle focus", ShowInTaskbar = false, Width = 180, Height = 80,
            StartPosition = Forms.FormStartPosition.Manual, Left = work.Left + 8, Top = work.Bottom - 100 };
        focus.Show();
        focus.Activate();
        Pump(180);
        int lost = 0;
        focus.Deactivate += (_, _) => lost++;
        bool Focused() => lost == 0 && GetForegroundWindow() == focus.Handle;
        Check(Focused(), "idle focus established");

        // Use the ordinary external fixture so AdjustAt performs real hit testing.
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
            Check(target.Alive && target.Pid == fixture.Id && Focused(), "idle external wheel fixture");
            Wheel();
        }
        finally
        {
            if (!fixture.HasExited && target.Alive) PostMessage(target.Hwnd, 0x10, 0, 0);
            WaitForTestApp(fixture);
        }
        Check(fixture.HasExited && fixture.ExitCode == 0, "wheel fixture exited");
        Pause(1);
        Pause(50);
        Check(Focused(), "idle focus retained through cleanup");
        Console.WriteLine("IDLE-COST COMPLETE");

        void Wheel()
        {
            const int calls = 8192, batch = 128;
            var r = Frame(target.Hwnd);
            var point = new Point(r.Left + 40, r.Top + 40);
            var ui = Dispatcher.CurrentDispatcher;
            int[] seen = new int[calls];
            int received = 0;
            bool apply = false;
            using var engine = new Brightness();
            using var input = new Shortcuts((t, delta) =>
            {
                ui.VerifyAccess();
                if (t != target || received >= seen.Length) throw new InvalidOperationException("Wrong or extra wheel recipient.");
                seen[received++] = delta;
                if (apply) engine.Set(t, delta == 0 ? 100 : engine.Level(t) + delta);
            });
            // No hooks or injected input. Run the same method on its native mouse
            // dispatcher, then drain the queued changes on the owning STA.
            var mouse = (Dispatcher)(typeof(Shortcuts).GetField("_mouse", BindingFlags.NonPublic | BindingFlags.Instance)
                ?.GetValue(input) ?? throw new MissingFieldException("Shortcuts._mouse"));
            void Drain() => ui.Invoke(DispatcherPriority.Background, new Action(() => { }));
            void Step(int delta)
            {
                if (!input.AdjustAt(point, delta)) throw new InvalidOperationException("Rejected wheel packet.");
            }
            void Measure(int magnitude, int n)
            {
                int parts = 120 / magnitude;
                received = 0;
                long fragments = 0, complete = 0;
                Action send = () =>
                {
                    for (int i = 0; i < batch; i++)
                    {
                        int delta = (i / parts % 2 == 0) ? magnitude : -magnitude;
                        long before = GC.GetAllocatedBytesForCurrentThread();
                        Step(delta);
                        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                        if ((i + 1) % parts == 0) complete += bytes;
                        else fragments += bytes;
                    }
                };
                long allocated = GC.GetTotalAllocatedBytes(true), startTick = Stopwatch.GetTimestamp();
                for (int i = 0; i < n; i += batch)
                {
                    mouse.Invoke(send);
                    Drain();
                    if (received != (i + batch) / parts || !Focused())
                        throw new InvalidOperationException($"Wheel dispatch mismatch at {i + batch} packets: {received}");
                }
                double ms = Stopwatch.GetElapsedTime(startTick).TotalMilliseconds;
                allocated = GC.GetTotalAllocatedBytes(true) - allocated;
                for (int i = 0; i < received; i++)
                    if (seen[i] != (i % 2 == 0 ? 5 : -5)) throw new InvalidOperationException($"Wheel order at {i}");
                if (n != calls) return;
                string partial = parts == 1 ? "na" : $"{(double)fragments / (n - received):F2}";
                Console.WriteLine($"IDLE-COST wheel delta={magnitude} calls={n} callbacks={received} " +
                    $"mouse_bytes_call={(fragments + complete) / (double)n:F2} partial_bytes_call={partial} " +
                    $"complete_bytes_call={complete / (double)received:F2} process_bytes_call={allocated / (double)n:F2} wall_ms={ms:F2}");
            }
            Check(mouse != ui && WindowFromPoint(point) == target.Hwnd, "wheel dispatchers and hit target");
            Measure(15, 512);
            Measure(120, 512);
            Measure(15, calls);
            Measure(120, calls);
            received = 0;
            apply = true;
            // Reverse a partial notch, clear a 7/8 remainder on middle click,
            // then split a notch in halves and apply a two-notch packet.
            int[] packets = [105, -15, -105, 105, 0, 15, -120, 60, 60, 0, -240];
            int[] expected = [-5, 0, -5, 5, 0, -10];
            mouse.Invoke(() => { foreach (int delta in packets) Step(delta); });
            Drain();
            Check(seen.AsSpan(0, received).SequenceEqual(expected) && engine.Level(target) == 90 &&
                engine.Count == 1 && engine.Warning.Length == 0 && Focused(), "split, reversal and middle reset order");
            CheckLayer(engine.Overlay(target), 90, "wheel order");
            engine.Reset();
        }

        void Pause(int n)
        {
            using var p = Process.GetCurrentProcess();
            using var engine = new Brightness();
            var forms = new Sample[n];
            var targets = new Target[n];
            var layers = new nint[n];
            int width = Math.Min(104, work.Width / 10 - 8), height = Math.Min(74, (work.Height - 110) / 5 - 8);
            Check(width >= 40 && height >= 32, "idle fixture grid");
            void Verify(int count, bool paused)
            {
                if (!Focused() || engine.Paused != paused || engine.Count != count || engine.Warning.Length != 0)
                    throw new InvalidOperationException($"Pause state count={engine.Count}/{count} paused={engine.Paused}");
                for (int i = 0; i < count; i++)
                {
                    var t = targets[i];
                    nint h = layers[i];
                    if (!t.Alive || engine.Level(t) != 50 || engine.Overlay(t) != h || IsWindowVisible(h) == paused ||
                        !GetWindowDisplayAffinity(t.Hwnd, out uint source) || source != 0 ||
                        !GetWindowDisplayAffinity(h, out uint mode) || mode != ExcludeFromCapture ||
                        !GetLayeredWindowAttributes(h, out _, out byte alpha, out uint flags) ||
                        (flags & 2) == 0 || alpha != Shade.Alpha(50) ||
                        (!paused && (GetWindow(t.Hwnd, Prev) != h || !GetWindowRect(h, out var r) || r != Frame(t.Hwnd))))
                        throw new InvalidOperationException($"Pause geometry, level or protection row={i} paused={paused}");
                }
            }
            try
            {
                for (int i = 0; i < n; i++)
                {
                    int x = work.Left + 4 + i % 10 * (width + 8), y = work.Top + 4 + i / 10 * (height + 8);
                    var w = forms[i] = new Sample(x, y, $"Paused {i}");
                    if (!SetWindowPos(w.Handle, Topmost, x, y, width, height, Show | NoActivate))
                        throw new InvalidOperationException("Cannot position idle source.");
                    targets[i] = new Target(w.Handle, (uint)p.Id, GetWindowThreadProcessId(w.Handle, out _));
                }
                for (int i = 0; i < n; i++)
                {
                    engine.Set(targets[i], 50);
                    layers[i] = engine.Overlay(targets[i]);
                }
                DispatchFor(TimeSpan.FromMilliseconds(400));
                Verify(n, false);
                engine.SetPaused(true);
                DispatchFor(TimeSpan.FromMilliseconds(400));
                Verify(n, true);
                var frame = new DispatcherFrame();
                var end = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(6) };
                end.Tick += (_, _) => { end.Stop(); frame.Continue = false; };
                p.Refresh();
                var cpu = p.TotalProcessorTime;
                end.Start();
                int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
                long bytes = GC.GetTotalAllocatedBytes(true), sta = GC.GetAllocatedBytesForCurrentThread();
                long tick = Stopwatch.GetTimestamp();
                Dispatcher.PushFrame(frame);
                double seconds = Stopwatch.GetElapsedTime(tick).TotalSeconds;
                sta = GC.GetAllocatedBytesForCurrentThread() - sta;
                bytes = GC.GetTotalAllocatedBytes(true) - bytes;
                g0 = GC.CollectionCount(0) - g0;
                g1 = GC.CollectionCount(1) - g1;
                g2 = GC.CollectionCount(2) - g2;
                p.Refresh();
                double cpuMs = (p.TotalProcessorTime - cpu).TotalMilliseconds;
                Console.WriteLine($"IDLE-COST pause n={n} seconds={seconds:F3} bytes_s={bytes / seconds:F1} sta_bytes_s={sta / seconds:F1} " +
                    $"cpu_ms={cpuMs:F1} one_core_pct={cpuMs / seconds / 10:F3} collections={g0}/{g1}/{g2}");
                Check(seconds >= 5.95, "full pause interval");
                Verify(n, true);
                engine.SetPaused(false);
                Verify(n, false); // Before pumping even one repair tick.
                engine.SetPaused(true);
                Verify(n, true);

                // WinEvent hooks skip this process. Only the real maintenance
                // path can remove this target, with no explicit Refresh call.
                var wait = new DispatcherFrame();
                var timeout = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(2500) };
                timeout.Tick += (_, _) => wait.Continue = false;
                void Removed() { if (engine.Count == n - 1) wait.Continue = false; }
                engine.Changed += Removed;
                tick = Stopwatch.GetTimestamp();
                forms[^1].Dispose();
                timeout.Start();
                try { Dispatcher.PushFrame(wait); }
                finally { timeout.Stop(); engine.Changed -= Removed; }
                double elapsed = Stopwatch.GetElapsedTime(tick).TotalMilliseconds;
                Console.WriteLine($"IDLE-COST closed n={n} elapsed_ms={elapsed:F2} remaining={engine.Count}");
                Check(elapsed <= 2500 && !targets[^1].Alive && !IsWindow(layers[^1]) &&
                    engine.Overlay(targets[^1]) == 0 && engine.Level(targets[^1]) == 100, "closed paused target removed");
                Verify(n - 1, true);
                engine.SetPaused(false);
                Verify(n - 1, false);
                engine.Reset();
                Verify(0, false);
                Check(Array.TrueForAll(layers, h => !IsWindow(h)), $"reset removed all {n} dim layers");
            }
            finally
            {
                engine.Reset();
                foreach (var w in forms) w?.Dispose();
            }
        }
    }
}
