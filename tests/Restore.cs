using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Forms = System.Windows.Forms;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint window, int command);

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
                DwmFlush();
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
                DwmFlush();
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
        int Pixel()
        {
            nint src = GetDC(0);
            try
            {
                if (!BitBlt(dst, 0, 0, 18, 1, src, point.X, point.Y, 0x40cc0020))
                    throw new InvalidOperationException("Pixel unavailable");
                if ((GetPixel(dst, 9, 0) & 255) > 5 || (GetPixel(dst, 17, 0) & 255) < 110) return -1;
                return (int)(GetPixel(dst, 0, 0) & 255);
            }
            finally { ReleaseDC(0, src); }
        }
        try
        {
            Pump(150);
            int original = Pixel();
            int early = 0;
            Check(original is > 90 and < 170,
                $"probe reference {original} with markers {GetPixel(dst, 9, 0) & 255}/{GetPixel(dst, 17, 0) & 255}");
            foreach (int level in new[] { 50, 125 })
            {
                controller.Set(target, level);
                Pump(300);
                int expected = Pixel();
                Check(Math.Abs(expected - original * level / 100d) < 5, $"probe level {level}% = {expected}");
                int earlyOriginal = 0, earlyOther = 0, missed = 0;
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
                    int sample = i >= 30 && i % 2 == 0 ? 96 : original;
                    if (i >= 30) SendMessage(hwnd, 0x8005, sample, 0);
                    int adjusted = (int)Math.Round(sample * level / 100d);
                    using var ready = new ManualResetEventSlim();
                    using var start = new ManualResetEventSlim();
                    int first = -1;
                    double delay = -1, firstAt = -1;
                    var watch = new Stopwatch();
                    var reader = System.Threading.Tasks.Task.Run(() =>
                    {
                        ready.Set();
                        start.Wait();
                        while (watch.ElapsedMilliseconds < 1500)
                        {
                            int value = Pixel();
                            if (value < 0) continue;
                            if (first < 0)
                            {
                                first = value;
                                firstAt = watch.Elapsed.TotalMilliseconds;
                            }
                            if (Math.Abs(value - adjusted) <= 4) { delay = watch.Elapsed.TotalMilliseconds; break; }
                        }
                    });
                    ready.Wait();
                    watch.Start();
                    start.Set();
                    RequestShow(hwnd, 4);
                    SpinUntil(() => reader.IsCompleted, "restore pixel");
                    reader.GetAwaiter().GetResult();
                    if (delay < 0)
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
                    Console.WriteLine($"PROBE {level}% {series} original-first={earlyOriginal} other-first={earlyOther} inconclusive={missed} of 30");
                    if (times.Count > 0)
                    {
                        Report($"restore to adjusted pixel {level}% {series}", times);
                        Report($"first identifiable to adjusted pixel {level}% {series}", gaps);
                    }
                    foreach (var pair in unexpected) Console.WriteLine($"COLOR {pair.Key} count={pair.Value}");
                    Check(missed == 0, "all first-pixel samples distinguishable");
                    early += earlyOriginal + earlyOther;
                    earlyOriginal = earlyOther = missed = 0;
                    times.Clear();
                    gaps.Clear();
                    unexpected.Clear();
                }
                controller.Reset();
            }
            if (strict) Check(early == 0, "no early original or stale colors in release candidate");
        }
        finally { graphics.ReleaseHdc(dst); }
    }
}
