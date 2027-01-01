using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint window, int command);

    private static void WaitForComposition() => Marshal.ThrowExceptionForHR(DwmFlush());

    private static void RequestShow(nint hwnd, int command)
    {
        // A taskbar click does not synchronously block the controller thread.
        if (!ShowWindowAsync(hwnd, command)) throw new InvalidOperationException("Window command failed");
    }

    private static void Report(string label, List<double> times)
    {
        times.Sort();
        double P(double n) => times[(int)Math.Ceiling(n * times.Count) - 1];
        Console.WriteLine($"METRIC {label} n={times.Count} p50={P(.5):F2} p95={P(.95):F2} p99={P(.99):F2} max={times[^1]:F2} ms");
    }

    private static void SpinUntil(Func<bool> condition, string operation)
    {
        var start = Stopwatch.GetTimestamp();
        while (!condition())
        {
            Forms.Application.DoEvents();
            if (Stopwatch.GetElapsedTime(start).TotalSeconds > 3)
                throw new TimeoutException(operation);
            Thread.Yield();
        }
    }

    // Exercise the real out-of-process event path. No manual controller.Refresh,
    // sleep or call to DwmFlush between restoring the target and finding its layer.
    private static void RestoreTrials(Brightness controller, Target target, int count)
    {
        controller.Prepare();
        foreach (int level in new[] { 50, 125 })
        {
            controller.Set(target, level);
            Pump(180);
            nint hwnd = target.Hwnd, layer = controller.Overlay(target);
            CheckLayer(layer, level, "pre-restore layer");
            List<double> total = [], gap = [], hide = [], composed = [];
            for (int i = 0; i < count; i++)
            {
                var clock = Stopwatch.StartNew();
                RequestShow(hwnd, 6);
                SpinUntil(() => IsIconic(hwnd) && !IsWindowVisible(layer), "minimize");
                hide.Add(clock.Elapsed.TotalMilliseconds);
                WaitForComposition();
                clock.Restart();
                RequestShow(hwnd, 4);
                SpinUntil(() => IsWindowVisible(hwnd) && !IsIconic(hwnd), "unminimize");
                double window = clock.Elapsed.TotalMilliseconds;
                SpinUntil(() => IsWindowVisible(layer) && GetWindow(hwnd, Prev) == layer &&
                    GetWindowRect(layer, out var bounds) && bounds == Frame(hwnd), "align on restore");
                double aligned = clock.Elapsed.TotalMilliseconds;
                total.Add(aligned);
                gap.Add(aligned - window);
                if (controller.Overlay(target) != layer || controller.Level(target) != level ||
                    !GetWindowDisplayAffinity(layer, out var affinity) || affinity != ExcludeFromCapture)
                    throw new InvalidOperationException("Lost layer identity, level or exclusion");
                Forms.Application.DoEvents();
                WaitForComposition();
                composed.Add(clock.Elapsed.TotalMilliseconds);
            }
            Report($"hide {level}%", hide);
            Report($"restore to layer {level}%", total);
            Report($"visible to aligned {level}%", gap);
            Report($"restore through DWM {level}%", composed);
            CheckLayer(layer, level, $"same layer after {count} restores");
            controller.Reset();
        }
    }

    // Keep the renderer on its normal dispatcher. A separate thread sends
    // minimize/restore requests, checks geometry and waits for composition.
    // It never drains UI messages or calls application code while timing.
    private static void ObserveRestore(Brightness controller, Target target)
    {
        controller.Prepare();
        var dispatcher = Dispatcher.CurrentDispatcher;
        nint hwnd = target.Hwnd;
        foreach (int level in new[] { 50, 125 })
        {
            controller.Set(target, level);
            DispatchFor(TimeSpan.FromMilliseconds(350));
            nint layer = controller.Overlay(target);
            CheckLayer(layer, level, "protected observer fixture");
            var frame = new DispatcherFrame();
            var monitor = Task.Run(() =>
            {
                List<double> gap = [], total = [], composed = [];
                var timer = new Stopwatch();
                void Until(Func<bool> done)
                {
                    while (!done())
                    {
                        if (timer.ElapsedMilliseconds > 3000) throw new TimeoutException("Observer timed out");
                        Thread.Yield();
                    }
                }
                try
                {
                    for (int i = 0; i < 80; i++)
                    {
                        timer.Restart();
                        RequestShow(hwnd, 6);
                        Until(() => IsIconic(hwnd) && !IsWindowVisible(layer));
                        WaitForComposition();
                        timer.Restart();
                        RequestShow(hwnd, 4);
                        Until(() => IsWindowVisible(hwnd) && !IsIconic(hwnd));
                        double visible = timer.Elapsed.TotalMilliseconds;
                        Until(() => IsWindowVisible(layer) && GetWindow(hwnd, Prev) == layer &&
                            GetWindowRect(layer, out Rect bounds) && bounds == Frame(hwnd));
                        double aligned = timer.Elapsed.TotalMilliseconds;
                        gap.Add(aligned - visible);
                        total.Add(aligned);
                        if (!GetWindowDisplayAffinity(layer, out var mode) || mode != ExcludeFromCapture ||
                            !GetLayeredWindowAttributes(layer, out _, out var alpha, out var flags) ||
                            (flags & 2) == 0 || alpha != Shade.Alpha(level))
                            throw new InvalidOperationException("Observed wrong layer or protection");
                        WaitForComposition();
                        composed.Add(timer.Elapsed.TotalMilliseconds);
                        // Let pending repaints finish before the next minimize.
                        Thread.Sleep(85);
                    }
                    Report($"independent visible to aligned {level}%", gap);
                    Report($"independent request to layer {level}%", total);
                    Report($"independent request through DWM {level}%", composed);
                }
                finally { dispatcher.BeginInvoke(DispatcherPriority.Normal, () => frame.Continue = false); }
            });
            Dispatcher.PushFrame(frame);
            monitor.GetAwaiter().GetResult();
            Check(controller.Overlay(target) == layer && controller.Level(target) == level, "observer kept layer and level");
            controller.Reset();
        }
    }

    // Source repaint with no window movement. The caller has already verified
    // the fixture PID, class and hit-test point. Measure the same marked stripe
    // as ProbeRestore. Keep the screen reader off the dispatcher.
    private static void ProbeRedraw(Target target, Point point)
    {
        using var controller = new Brightness(_ => true);
        controller.Prepare();
        using var image = new System.Drawing.Bitmap(18, 1);
        using var graphics = System.Drawing.Graphics.FromImage(image);
        nint dst = graphics.GetHdc();
        int missed = 0;
        try
        {
            foreach (int level in new[] { 100, 50, 125 })
            {
                controller.Set(target, level);
                Pump(350);
                Check(controller.Level(target) == level, $"repaint fixture at {level}%");
                List<double> delays = [];
                int badFirst = 0;
                for (int i = 0; i < 32; i++)
                {
                    int gray = i % 2 == 0 ? 64 : 128;
                    int expected = (int)Math.Round(gray * level / 100d);
                    double delay = -1;
                    var watch = Stopwatch.StartNew();
                    SendMessage(target.Hwnd, 0x8005, gray, 0);
                    var reader = System.Threading.Tasks.Task.Run(() =>
                    {
                        WaitForComposition();
                        bool first = true;
                        while (watch.ElapsedMilliseconds < 500)
                        {
                            int actual = ReadStripe(dst, point);
                            if (actual >= 0 && Math.Abs(actual - expected) <= 4)
                            {
                                delay = watch.Elapsed.TotalMilliseconds;
                                return;
                            }
                            if (first) badFirst++;
                            first = false;
                            WaitForComposition();
                        }
                    });
                    SpinUntil(() => reader.IsCompleted, "repaint reader");
                    reader.GetAwaiter().GetResult();
                    if (delay < 0) { missed++; break; }
                    delays.Add(delay);
                    Pump(15);
                }
                int attempted = Math.Min(32, delays.Count + 1);
                Console.WriteLine($"REDRAW {level}% correct={delays.Count}/{attempted} planned=32 first-not-ready={badFirst}");
                if (delays.Count > 0) Report($"source change to sampled color at {level}%", delays);
            }
            Check(missed == 0, "every source change reached the expected level");
        }
        finally { graphics.ReleaseHdc(dst); }
    }

    private static int ReadStripe(nint dst, Point point, int width = 18)
    {
        nint src = GetDC(0);
        try
        {
            if (!BitBlt(dst, 0, 0, width, 1, src, point.X, point.Y, 0x40cc0020))
                throw new InvalidOperationException("Pixel unavailable");
            if ((GetPixel(dst, 9, 0) & 255) > 5 || (GetPixel(dst, 17, 0) & 255) < 110) return -1;
            return (int)(GetPixel(dst, 0, 0) & 255);
        }
        finally { ReleaseDC(0, src); }
    }

    // All transitions start from 128 or the preceding gray. The final gray
    // brings the fixture back to the same starting state for the next level.
    private static int[] ProbeColors() =>
        [64, 112, 80, 128, 96, 64, 128, 80, 112, 64,
         96, 128, 64, 112, 80, 128, 96, 64, 128, 80,
         112, 64, 96, 128, 80, 112, 64, 128, 80, 128];

    private static void ReadOnRestore(nint hwnd, Action<Stopwatch> observe, Action? trigger = null,
        Action? prepareOnReader = null)
    {
        if (prepareOnReader != null)
        {
            // One worker owns the pixel DC across both sides of a short reveal.
            // Native requests target the two external fixtures only.
            var timed = Task.Run(() =>
            {
                prepareOnReader();
                var timer = Stopwatch.StartNew();
                trigger!();
                observe(timer);
            });
            SpinUntil(() => timed.IsCompleted, "observing timed reveal");
            timed.GetAwaiter().GetResult();
            return;
        }
        using var ready = new ManualResetEventSlim();
        using var start = new ManualResetEventSlim();
        var watch = new Stopwatch();
        var reader = Task.Run(() =>
        {
            ready.Set();
            start.Wait();
            observe(watch);
        });
        ready.Wait();
        watch.Start();
        start.Set();
        try
        {
            if (trigger == null) RequestShow(hwnd, 4);
            else trigger();
        }
        finally
        {
            SpinUntil(() => reader.IsCompleted, "restore pixel");
            reader.GetAwaiter().GetResult();
        }
    }

    // A test-only opt-out on the synthetic fixture, just like Capture().
    // Sample one scanline on a separate thread so reading it never stalls the UI
    // dispatcher. The production capture exclusion is tested in RestoreTrials.
    private static void ProbeRestore(Target target, Point point, bool strict)
    {
        using var controller = new Brightness(_ => true);
        controller.Prepare();
        nint hwnd = target.Hwnd;
        using var image = new System.Drawing.Bitmap(18, 1);
        using var graphics = System.Drawing.Graphics.FromImage(image);
        nint dst = graphics.GetHdc();
        int Pixel() => ReadStripe(dst, point);
        try
        {
            Pump(150);
            int original = Pixel();
            int early = 0;
            Check(Math.Abs(original - 128) <= 2,
                $"probe reference {original} with markers {GetPixel(dst, 9, 0) & 255}/{GetPixel(dst, 17, 0) & 255}");
            // Keep the same sequence in every build. Each transition is large
            // enough to expose a blend with the previous texture at 125%.
            int[] colors = ProbeColors();
            foreach (int color in new[] { 64, 80, 96, 112, 128 })
            {
                SendMessage(hwnd, 0x8005, color, 0);
                Pump(85);
                Check(Math.Abs(Pixel() - color) <= 2, $"probe calibrated {color}");
            }
            foreach (int level in new[] { 50, 125 })
            {
                controller.Set(target, level);
                Pump(300);
                int expected = Pixel();
                Check(Math.Abs(expected - original * level / 100d) < 5, $"probe level {level}% = {expected}");
                int earlyOriginal = 0, earlyOther = 0, missed = 0, reverted = 0, disappeared = 0;
                List<double> times = [], gaps = [];
                var unexpected = new Dictionary<string, int>();
                for (int i = 0; i < 60; i++)
                {
                    RequestShow(hwnd, 6);
                    SpinUntil(() => IsIconic(hwnd) && !IsWindowVisible(controller.Overlay(target)), "probe minimize");
                    Pump(30);
                    if (Pixel() != -1) throw new InvalidOperationException("Fixture still visible after minimize");
                    // The final 30 trials repaint a different gray on restore.
                    // A magnifier replaying its previous texture will miss this target.
                    int sample = i < 30 ? 128 : colors[i - 30];
                    if (i >= 30) SendMessage(hwnd, 0x8005, sample, 0);
                    int adjusted = (int)Math.Round(sample * level / 100d);
                    int first = -1;
                    double delay = -1, firstAt = -1;
                    bool lost = false, relapse = false, observed = false;
                    ReadOnRestore(hwnd, watch =>
                    {
                        int tail = 0;
                        while (watch.ElapsedMilliseconds < 1500)
                        {
                            int value = Pixel();
                            if (value < 0)
                            {
                                if (first >= 0) lost = true;
                                continue;
                            }
                            if (first < 0)
                            {
                                first = value;
                                firstAt = watch.Elapsed.TotalMilliseconds;
                            }
                            bool correct = Math.Abs(value - adjusted) <= 4;
                            if (delay < 0)
                            {
                                if (!correct) continue;
                                delay = watch.Elapsed.TotalMilliseconds;
                            }
                            else
                            {
                                if (!correct) relapse = true;
                                if (++tail >= 3 && watch.Elapsed.TotalMilliseconds - delay >= 50)
                                {
                                    observed = true;
                                    break;
                                }
                            }
                            WaitForComposition();
                        }
                    });
                    if (lost) disappeared++;
                    if (relapse) reverted++;
                    if (!observed)
                        missed++;
                    else
                    {
                        if (Math.Abs(first - sample) <= 4) earlyOriginal++;
                        else if (Math.Abs(first - adjusted) > 4) earlyOther++;
                        if (Math.Abs(first - adjusted) > 4)
                        {
                            string key = $"{first}->{adjusted}";
                            unexpected[key] = unexpected.GetValueOrDefault(key) + 1;
                        }
                        gaps.Add(Math.Abs(first - adjusted) <= 4 ? 0 : delay - firstAt);
                        times.Add(delay);
                    }
                    Pump(16);
                    if (i % 30 != 29) continue;
                    string series = i < 30 ? "unchanged" : "changed";
                    Console.WriteLine($"PROBE {level}% {series} original-first={earlyOriginal} other-first={earlyOther} reverted={reverted} lost-marker={disappeared} inconclusive={missed} of 30");
                    if (times.Count > 0)
                    {
                        Report($"restore to adjusted pixel {level}% {series}", times);
                        Report($"first identifiable to adjusted pixel {level}% {series}", gaps);
                    }
                    foreach (var pair in unexpected) Console.WriteLine($"COLOR {pair.Key} count={pair.Value}");
                    Check(missed == 0, "all first-pixel samples distinguishable");
                    early += earlyOriginal + earlyOther + reverted + disappeared;
                    earlyOriginal = earlyOther = missed = reverted = disappeared = 0;
                    times.Clear();
                    gaps.Clear();
                    unexpected.Clear();
                }
                controller.Reset();
            }
            if (strict) Check(early == 0, "no early original, stale color, regression or lost marker");
        }
        finally { graphics.ReleaseHdc(dst); }
    }
}
