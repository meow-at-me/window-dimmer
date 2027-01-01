using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    private static void MultiClock()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("DIMMER_RUNNER") != "github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS") != "Windows" || !Environment.UserInteractive)
            throw new InvalidOperationException("Requires a disposable hosted Windows desktop.");

        // Keep the same eight static sources throughout. Only the number of
        // adjusted windows changes. Their dispatcher is separate from the engine.
        const int size = 8;
        var work = Monitor(MonitorFromPoint(new Point(0, 0), 2)).Work;
        int width = Math.Min(192, work.Width / 4 - 16), height = Math.Min(128, (work.Height - 120) / 2 - 16);
        Check(width >= 100 && height >= 70, $"multiclock fixture size {width}x{height}");
        var sources = new Sample[size];
        var targets = new Target[size];
        var bounds = new Rect[size];
        var sourceUI = Dispatcher.CurrentDispatcher;
        using var focus = new Forms.Form { Text = "Clock focus", ShowInTaskbar = false, Width = 180, Height = 80,
            StartPosition = Forms.FormStartPosition.Manual, Left = work.Left + 8, Top = work.Bottom - 100 };
        int lost = 0;
        nint foreground = 0;
        try
        {
            for (int i = 0; i < size; i++)
            {
                int x = work.Left + 8 + i % 4 * (width + 16), y = work.Top + 8 + i / 4 * (height + 16);
                var w = sources[i] = new Sample(x, y, $"Clock {i}");
                int gray = 72 + i * 8;
                w.BackColor = System.Drawing.Color.FromArgb(gray, gray, gray);
                if (!SetWindowPos(w.Handle, Topmost, x, y, width, height, Show | NoActivate))
                    throw new InvalidOperationException("Could not place synthetic source.");
                targets[i] = new Target(w.Handle, (uint)Environment.ProcessId, GetWindowThreadProcessId(w.Handle, out _));
            }
            focus.Show();
            focus.Activate();
            Pump(250);
            foreground = focus.Handle;
            Check(GetForegroundWindow() == foreground, "multiclock foreground");
            focus.Deactivate += (_, _) => Interlocked.Increment(ref lost);
            for (int i = 0; i < size; i++) bounds[i] = Frame(targets[i].Hwnd);

            var frame = new DispatcherFrame();
            ExceptionDispatchInfo? failure = null;
            var thread = new Thread(() =>
            {
                try { Run(); }
                catch (Exception e) { failure = ExceptionDispatchInfo.Capture(e); }
                finally { sourceUI.BeginInvoke(DispatcherPriority.Send, () => frame.Continue = false); }
            }) { IsBackground = true, Name = "Clock test" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Dispatcher.PushFrame(frame);
            Check(thread.Join(3000), "multiclock STA stopped");
            failure?.Throw();
            Check(lost == 0 && GetForegroundWindow() == foreground, "multiclock retained focus through shutdown");
        }
        finally { foreach (var w in sources) w?.Dispose(); }
        Console.WriteLine("MULTICLOCK COMPLETE");

        void Run()
        {
            using var p = Process.GetCurrentProcess();
            var engine = new Brightness();
            var layers = new nint[size];
            var children = new nint[size];
            var effects = new Lightness?[size];
            var ticks = new int[size];
            var paints = new int[size];
            var last = new long[size];
            var gaps = new long[size];
            int timers = 0, layerTimers = 0;

            // Inspect the owning STA outside the timed interval. A hidden HWND
            // can keep a timer running without ever receiving a queued paint.
            const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
            const BindingFlags shared = BindingFlags.Static | BindingFlags.NonPublic;
            var shades = (Dictionary<Target, Shade>)typeof(Brightness).GetField("_shades", instance)!.GetValue(engine)!;
            var effect = typeof(Shade).GetField("_lightness", instance)!;
            var type = typeof(Lightness);
            var redraw = type.GetField("_redraw", instance);
            var timer = type.GetField("_timer", instance);
            var running = type.GetField("Running", instance);
            var registry = type.GetField("_running", shared);
            var clock = type.GetField("_clock", shared);
            var visible = type.GetField("_visible", shared);
            string variant = redraw != null && registry == null ? "control" :
                registry != null && timer != null && clock == null ? "nativeclock" :
                registry != null && clock != null && running != null && visible != null ? "sharedclock" :
                throw new InvalidOperationException("Unknown redraw clock");

            bool Enabled(Lightness item) => redraw?.GetValue(item) is DispatcherTimer d ? d.IsEnabled :
                timer?.GetValue(item) is nuint id ? id != 0 : (bool)running!.GetValue(item)!;

            void VerifyClocks(string phase, int expected)
            {
                var entries = registry?.GetValue(null) as Dictionary<nint, Lightness>;
                var snapshot = visible?.GetValue(null) as Lightness[];
                bool ticking = clock?.GetValue(null) is DispatcherTimer d && d.IsEnabled;
                int actual = 0, count = 0;
                for (int i = 0; i < size; i++)
                {
                    if (effects[i] is not { } item) continue;
                    bool enabled = Enabled(item);
                    if (enabled) { actual |= 1 << i; count++; }
                    if ((registry != null && (entries?.GetValueOrDefault(layers[i]) == item) != enabled) ||
                        (snapshot != null && (Array.IndexOf(snapshot, item) >= 0) != enabled))
                        throw new InvalidOperationException($"Clock membership mismatch {phase} row={i}");
                }
                if (actual != expected || (registry != null && (entries?.Count ?? 0) != count) ||
                    (snapshot != null && snapshot.Length != count) || (clock != null && ticking != (count > 0)))
                    throw new InvalidOperationException($"Clock mismatch {phase} expected={expected:X2} actual={actual:X2} " +
                        $"registered={entries?.Count} cached={snapshot?.Length} shared={ticking}");
            }

            // No per-message allocations, forced paints or polling. These are
            // queued paints of individual magnifier controls, not displayed frames.
            void Observe(ref MSG msg, ref bool handled)
            {
                if (msg.message == 0x113)
                {
                    timers++;
                    int row = msg.hwnd == 0 ? -1 : Array.IndexOf(layers, msg.hwnd);
                    if (row >= 0) { layerTimers++; ticks[row]++; }
                }
                if (msg.message != 15 || msg.hwnd == 0) return;
                int i = Array.IndexOf(children, msg.hwnd);
                if (i < 0) return;
                long now = Stopwatch.GetTimestamp();
                gaps[i] = Math.Max(gaps[i], now - last[i]);
                last[i] = now;
                paints[i]++;
            }

            void ReadLayer(int i)
            {
                var layer = layers[i] = engine.Overlay(targets[i]);
                if (layer == 0 || (children[i] = ChildOfLayer(layer, 0, "Magnifier", null)) == 0 ||
                    GetWindowThreadProcessId(children[i], out uint pid) == 0 || pid != p.Id ||
                    effect.GetValue(shades[targets[i]]) is not Lightness current)
                    throw new InvalidOperationException($"Missing magnifier {i}");
                if (effects[i] is { } old && old != current && Enabled(old))
                    throw new InvalidOperationException($"Replaced effect still ticking row={i}");
                effects[i] = current;
            }

            void Boost(int i)
            {
                engine.Set(targets[i], 125);
                ReadLayer(i);
            }

            void Measure(string phase, int count, int seconds, bool paused = false, int minimized = 0, int hidden = 0)
            {
                bool Active(int i) => i < count && !paused && ((minimized | hidden) & (1 << i)) == 0;
                int active = paused ? 0 : ((1 << count) - 1) & ~(minimized | hidden);
                void Verify()
                {
                    VerifyClocks(phase, active);
                    if (Volatile.Read(ref lost) != 0 || GetForegroundWindow() != foreground || engine.Count != count ||
                        engine.Paused != paused || engine.Warning.Length != 0)
                        throw new InvalidOperationException($"Focus or engine state changed during {phase}");
                    for (int i = 0; i < size; i++)
                    {
                        var t = targets[i];
                        nint h = t.Hwnd, layer = layers[i];
                        if (!t.Alive || IsIconic(h) != ((minimized & (1 << i)) != 0) ||
                            IsWindowVisible(h) != ((hidden & (1 << i)) == 0) ||
                            !GetWindowDisplayAffinity(h, out uint source) || source != 0 ||
                            engine.Level(t) != (i < count ? 125 : 100) || engine.Overlay(t) != (i < count ? layer : 0))
                            throw new InvalidOperationException($"Source or level mismatch {phase} row={i}");
                        if (i < count && (!GetWindowDisplayAffinity(layer, out uint mode) || mode != ExcludeFromCapture ||
                            !GetLayeredWindowAttributes(layer, out _, out byte alpha, out uint flags) ||
                            (flags & 2) == 0 || alpha != Shade.Alpha(125) ||
                            effect.GetValue(shades[t]) != effects[i] ||
                            ChildOfLayer(layer, 0, "Magnifier", null) != children[i]))
                            throw new InvalidOperationException($"Layer protection or opacity mismatch {phase} row={i}");
                        Rect r = bounds[i];
                        if (IsWindowVisible(layer) != Active(i) || IsWindowVisible(children[i]) != Active(i) ||
                            (Active(i) && (GetWindow(h, Prev) != layer || Frame(h) != r ||
                            !GetWindowRect(layer, out var actual) || actual != r ||
                            WindowFromPoint(new Point(r.Left + 40, r.Top + 40)) != h)))
                            throw new InvalidOperationException($"Visibility or geometry mismatch {phase} row={i}");
                    }
                }

                // WinEvent hooks skip same-process sources. Let the real repair
                // pass run before the timed interval. Do not call engine.Refresh.
                DispatchFor(TimeSpan.FromMilliseconds(600));
                Verify();
                var frame = new DispatcherFrame();
                var stop = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(seconds) };
                stop.Tick += (_, _) => { stop.Stop(); frame.Continue = false; };
                p.Refresh();
                int handles = p.HandleCount;
                uint gdi = GetGuiResources(p.Handle, 0), user = GetGuiResources(p.Handle, 1);
                timers = layerTimers = 0;
                Array.Clear(ticks);
                Array.Clear(paints);
                Array.Clear(gaps);
                stop.Start();
                var cpu = p.TotalProcessorTime;
                int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
                long bytes = GC.GetTotalAllocatedBytes(true), sta = GC.GetAllocatedBytesForCurrentThread();
                long begin = Stopwatch.GetTimestamp();
                Array.Fill(last, begin);
                Dispatcher.PushFrame(frame);
                long finish = Stopwatch.GetTimestamp();
                sta = GC.GetAllocatedBytesForCurrentThread() - sta;
                bytes = GC.GetTotalAllocatedBytes(true) - bytes;
                g0 = GC.CollectionCount(0) - g0;
                g1 = GC.CollectionCount(1) - g1;
                g2 = GC.CollectionCount(2) - g2;
                p.Refresh();
                double cpuMs = (p.TotalProcessorTime - cpu).TotalMilliseconds;
                double wall = (finish - begin) / (double)Stopwatch.Frequency;
                Console.WriteLine($"MULTICLOCK phase={phase} n={count} seconds={wall:F3} bytes_s={bytes / wall:F1} " +
                    $"sta_bytes_s={sta / wall:F1} collections={g0}/{g1}/{g2} cpu_ms={cpuMs:F1} one_core_pct={cpuMs / wall / 10:F2} " +
                    $"handles={handles}->{p.HandleCount} gdi={gdi}->{GetGuiResources(p.Handle, 0)} user={user}->{GetGuiResources(p.Handle, 1)} " +
                    $"timer_msgs={timers} layer_timer_msgs={layerTimers} clock={variant} active_mask={active:X2}");
                bool valid = wall >= seconds - .05;
                for (int i = 0; i < size; i++)
                {
                    double gap = Math.Max(gaps[i], finish - last[i]) * 1000d / Stopwatch.Frequency;
                    if (i < count || paints[i] > 0 || ticks[i] > 0)
                        Console.WriteLine($"MULTICLOCK-ROW phase={phase} row={i} active={Active(i)} paints={paints[i]} " +
                            $"hz={paints[i] / wall:F2} max_gap_ms={(Active(i) ? gap : 0):F2} timer_msgs={ticks[i]}");
                    valid &= Active(i) ? paints[i] > 0 && gap < 1000 : paints[i] == 0;
                    if (timer != null) valid &= (ticks[i] > 0) == Active(i);
                }
                Verify();
                Check(valid, $"multiclock {phase} duration and paint liveness");
            }

            // Separate from the cost samples. Lose one test-owned host while a
            // second is active. Only the periodic repair may replace the host.
            void LoseHost()
            {
                Array.Clear(effects); // Reset already verified every retired clock.
                Boost(0);
                Boost(1);
                DispatchFor(TimeSpan.FromMilliseconds(150));
                VerifyClocks("before-loss", 3);
                bool Protected(int i) => engine.Level(targets[i]) == 125 && engine.Overlay(targets[i]) == layers[i] &&
                    ClassOf(layers[i]) == "WindowDimmer.Shade" && IsWindowVisible(layers[i]) &&
                    GetWindowThreadProcessId(layers[i], out uint pid) != 0 && pid == p.Id &&
                    ChildOfLayer(layers[i], 0, "Magnifier", null) == children[i] && IsWindowVisible(children[i]) &&
                    GetWindowDisplayAffinity(layers[i], out uint mode) && mode == ExcludeFromCapture &&
                    targets[i].Alive && GetWindowDisplayAffinity(targets[i].Hwnd, out uint source) && source == 0;
                nint host = layers[0], child = children[0];
                Check(Protected(0) && Protected(1) && host != layers[1] && host != targets[0].Hwnd,
                    "multiclock fault confined to a protected fixture layer");
                Check(DestroyWindow(host) && !IsWindow(host) && !IsWindow(child) && Protected(1),
                    "multiclock lost only the selected host");
                // Both trials unregister synchronously in WM_NCDESTROY.
                // The control stops its per-window timer on a later tick.
                if (registry != null) VerifyClocks("lost", 2);
                DispatchFor(TimeSpan.FromMilliseconds(800));
                ReadLayer(0);
                VerifyClocks("repaired", 3);
                Check(engine.Count == 2 && engine.Warning.Length == 0 && layers[0] != host && children[0] != child &&
                    Protected(0) && Protected(1), "multiclock repair restored both protected layers");
                Array.Clear(paints);
                DispatchFor(TimeSpan.FromMilliseconds(350));
                Check(paints[0] > 0 && paints[1] > 0 && Protected(0) && Protected(1),
                    "multiclock repaired and surviving controls both repaint");
                Console.WriteLine($"MULTICLOCK-FAULT clock={variant} replaced=1 recovered_paints={paints[0]} peer_paints={paints[1]}");
            }

            void Show(int i, int command) => sourceUI.Invoke(() => { ShowWindow(targets[i].Hwnd, command); });
            ComponentDispatcher.ThreadFilterMessage += Observe;
            try
            {
                engine.Prepare();
                Boost(0);
                Measure("one", 1, 7);
                engine.SetPaused(true);
                Measure("paused-one", 1, 2, paused: true);
                engine.SetPaused(false);
                Measure("resumed-one", 1, 2);
                Boost(1);
                Measure("two", 2, 7);
                Show(0, 7);
                Measure("minimized", 2, 2, minimized: 1);
                Show(0, 4);
                Measure("restored", 2, 2);
                for (int i = 2; i < size; i++) Boost(i);
                Measure("eight", 8, 8);
                Show(0, 7); Show(2, 7); Show(1, 0); Show(3, 0);
                Measure("partial", 8, 3, minimized: 5, hidden: 10);
                for (int i = 0; i < 4; i++) Show(i, 4);
                Measure("reshown", 8, 3);
                engine.SetPaused(true);
                Measure("paused-eight", 8, 2, paused: true);
                engine.SetPaused(false);
                Measure("resumed-eight", 8, 3);
                engine.Reset();
                Measure("reset", 0, 2);
                LoseHost(); // Dispose with both clocks running.
            }
            finally
            {
                ComponentDispatcher.ThreadFilterMessage -= Observe;
                try { engine.Dispose(); VerifyClocks("disposed", 0); }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            }
            Check(Array.TrueForAll(layers, h => !IsWindow(h)) && Array.TrueForAll(children, h => !IsWindow(h)),
                "multiclock layer and child windows destroyed");
        }
    }
}
