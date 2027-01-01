using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Drawing = System.Drawing;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    [DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint ChildOfLayer(nint parent, nint after, string name, string? title);

    // Apply at 125%, reset to 100%, then reapply to a different shade of gray.
    // Each source is a disposable form with an opaque background and fixed marks.
    private static void Reapply(bool colors, bool bounded)
    {
        if (Environment.GetEnvironmentVariable("DIMMER_RUNNER") != "github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
            throw new InvalidOperationException("Requires a disposable Windows runner");
        var work = Monitor(MonitorFromPoint(new Point(0, 0), 2)).Work;
        int x = work.Left + 20, y = work.Top + 20;
        using var a = new Sample(x, y, "Source A");
        using var b = new Sample(x + 445, y, "Source B");
        foreach (var form in new[] { a, b })
        {
            form.Paint += (_, e) =>
            {
                e.Graphics.DrawString("Brightness sample 0123", Drawing.SystemFonts.DefaultFont, Drawing.Brushes.White, 80, 30);
                e.Graphics.FillRectangle(Drawing.Brushes.White, 53, 32, 8, 16);
                e.Graphics.FillRectangle(Drawing.Brushes.Black, 45, 32, 8, 16);
            };
            SetWindowPos(form.Handle, Topmost, 0, 0, 420, 230, NoMove | NoActivate | Show);
        }
        static Target TargetFor(Sample f) => new(f.Handle, (uint)Environment.ProcessId,
            GetWindowThreadProcessId(f.Handle, out _));
        Target first = TargetFor(a), second = TargetFor(b);
        using var image = new Drawing.Bitmap(18, 1);
        using var graphics = Drawing.Graphics.FromImage(image);
        nint dc = graphics.GetHdc();
        try
        {
            using var controller = colors ? new Brightness(_ => true) : new Brightness();
            var prepare = Stopwatch.StartNew();
            controller.Prepare();
            Console.WriteLine($"REAPPLY prepare={prepare.Elapsed.TotalMilliseconds:F2}ms colors={colors}");
            int defects = 0;
            foreach (string path in new[] { "next-frame", "80ms", "expired", "other", "handoff", "large", "all" })
            {
                bool other = path is "other" or "handoff", large = path == "large";
                int gap = path switch { "80ms" => 80, "expired" => 500, _ => 0 };
                b.Visible = other;
                SetWindowPos(a.Handle, Topmost, x, y, large ? 710 : 420, large ? 420 : 230, NoActivate | Show);
                var next = other ? second : first;
                var area = Frame(next.Hwnd);
                var point = new Point(area.Left + 40, area.Top + 40);
                List<double> reset = [], apply = [], through = [], pixels = [];
                int kept = 0, reused = 0, wrong = 0, mismatches = 0;
                List<double> gaps = [];
                int repetitions = path == "expired" ? 5 : 10;
                for (int i = 0; i < repetitions; i++)
                {
                    int old = i % 2 == 0 ? 80 : 128, gray = 208 - old;
                    a.BackColor = Drawing.Color.FromArgb(old, old, old);
                    a.Refresh();
                    b.BackColor = Drawing.Color.FromArgb(gray, gray, gray);
                    b.Refresh();
                    controller.Set(first, 125);
                    Pump(150);
                    var layer = controller.Overlay(first);
                    if (!IsWindowVisible(layer)) throw new InvalidOperationException("Prime failed");
                    var child = ChildOfLayer(layer, 0, "Magnifier", null);
                    if (child == 0 || !GetWindowRect(layer, out var bounds) || bounds != Frame(first.Hwnd))
                        throw new InvalidOperationException("Incorrect priming geometry");
                    if (!colors) CheckLayer(layer, 125, "original layer");
                    if (colors && Math.Abs(ReadStripe(dc, new Point(x + 40, y + 40)) - old * 1.25) > 4)
                        throw new InvalidOperationException("Incorrect priming color");
                    var timer = new Stopwatch();
                    long cleared = 0;
                    void Clear()
                    {
                        timer.Restart();
                        if (path == "all") controller.Reset();
                        else controller.Set(first, 100);
                        cleared = Stopwatch.GetTimestamp();
                        reset.Add(timer.Elapsed.TotalMilliseconds);
                    }
                    if (path != "handoff")
                    {
                        Clear();
                        if (controller.Count != 0 || IsWindowVisible(layer))
                            throw new InvalidOperationException("Reset did not hide the priming layer");
                    }
                    if (!other)
                    {
                        a.BackColor = b.BackColor;
                        a.Refresh();
                    }
                    if (gap != 0) Pump(gap);
                    if (path != "handoff" && IsWindow(layer))
                    {
                        if (ChildOfLayer(layer, 0, "Magnifier", null) != child || !GetWindowRect(child, out var rect))
                            throw new InvalidOperationException("Could not verify child after reset");
                        if (rect.Width > 1 || rect.Height > 1)
                        {
                            kept++;
                            if (large || gap > 300 || path == "all" || rect.Width != bounds.Width || rect.Height != bounds.Height)
                                throw new InvalidOperationException("Unexpected parked size");
                        }
                    }
                    if (WindowFromPoint(point) != next.Hwnd) throw new InvalidOperationException("Obstructed fixture");
                    void Apply()
                    {
                        // One dispatcher turn for cross-window handoff. No yield,
                        // message pump or composition wait between the two calls.
                        if (path == "handoff") Clear();
                        long started = Stopwatch.GetTimestamp();
                        controller.Set(next, 125);
                        apply.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                        gaps.Add(Stopwatch.GetElapsedTime(cleared, started).TotalMilliseconds);
                    }
                    if (!colors)
                    {
                        WaitForComposition();
                        timer.Restart();
                        Apply();
                        WaitForComposition();
                        through.Add(timer.Elapsed.TotalMilliseconds);
                        CheckLayer(controller.Overlay(next), 125, "reapplied layer");
                    }
                    else
                    {
                        WaitForComposition();
                        if (Math.Abs(ReadStripe(dc, point) - gray) > 2)
                            throw new InvalidOperationException("New fixture color unavailable at 100%");
                        // The original is expected until Set takes effect. An intermediate
                        // third color or a later regression is never a valid transition.
                        bool bad = false;
                        double adjustedAt = -1;
                        int tail = 0;
                        ReadOnRestore(next.Hwnd, watch =>
                        {
                            while (watch.ElapsedMilliseconds < 1500)
                            {
                                int actual = ReadStripe(dc, point);
                                double elapsed = watch.Elapsed.TotalMilliseconds;
                                if (Math.Abs(actual - gray * 1.25) <= 4)
                                {
                                    if (adjustedAt < 0) adjustedAt = elapsed;
                                    else if (++tail >= 3 && elapsed - adjustedAt >= 50) return;
                                }
                                else if (adjustedAt >= 0 || Math.Abs(actual - gray) > 4) bad = true;
                                if (adjustedAt >= 0) WaitForComposition();
                            }
                            throw new TimeoutException("Reapplication never stabilized");
                        }, Apply);
                        pixels.Add(adjustedAt);
                        if (bad) wrong++;
                    }
                    var current = controller.Overlay(next);
                    if (current == layer && ChildOfLayer(current, 0, "Magnifier", null) == child) reused++;
                    if (controller.Level(next) != 125 || controller.Count != 1 || !IsWindowVisible(current) ||
                        !GetWindowRect(current, out var now) || now != area || (current != layer && IsWindowVisible(layer)) ||
                        GetWindow(next.Hwnd, Prev) != controller.Overlay(next) ||
                        Frame(next.Hwnd) != area || controller.Warning.Length != 0) mismatches++;
                    controller.Reset();
                }
                Console.WriteLine($"REAPPLY {path} n={repetitions} sized-before-set={kept} reused={reused} wrong-color={wrong} state-errors={mismatches}");
                Report($"reapply {path} actual gap", gaps);
                if (bounded && (path is "next-frame" or "80ms") &&
                    (kept != repetitions || reused != repetitions || gaps.Exists(ms => ms >= 300)))
                {
                    Console.WriteLine($"UNVERIFIED {path} short-term reuse was not consistently exercised");
                    mismatches++;
                }
                defects += wrong + mismatches;
                if (colors) Report($"reapply {path} first adjusted pixel", pixels);
                else
                {
                    Report($"reapply {path} reset", reset);
                    Report($"reapply {path} set", apply);
                    Report($"reapply {path} through DWM", through);
                }
            }
            Check(defects == 0, "all reapply trials correct");
        }
        finally { graphics.ReleaseHdc(dc); }
    }
}
