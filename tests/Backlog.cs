using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    // Compare the original test's drain-until-empty loop with the app's
    // dispatcher. Keep all 50 occluding windows and the same heap limit.
    private static void Backlog(bool drain)
    {
        if (Environment.GetEnvironmentVariable("DIMMER_RUNNER") != "github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
            throw new InvalidOperationException("Reserved for a disposable hosted test session.");
        var dispatcher = Dispatcher.CurrentDispatcher;
        var windows = new List<Sample>();
        using var controller = new Brightness();
        Console.WriteLine($"BACKLOG drain={drain} heap={GC.GetGCMemoryInfo().TotalAvailableMemoryBytes}");
        controller.Prepare();
        try
        {
            for (int i = 0; i < 50; i++)
                windows.Add(new Sample(10 + i * 5, 20 + i * 3, $"Backlog {i}"));
            var targets = windows.Select(w => new Target(w.Handle, (uint)Environment.ProcessId,
                GetWindowThreadProcessId(w.Handle, out _))).ToArray();
            foreach (var t in targets) controller.Set(t, 50);
            DispatchFor(TimeSpan.FromMilliseconds(250));
            Check(controller.Count == 50, "50 layers before reset");
            controller.Reset();
            var three = targets.Take(3).ToArray();
            foreach (var t in three)
            {
                controller.Set(t, 95);
                controller.Set(t, 100);
                var clock = Stopwatch.StartNew();
                controller.Set(t, 105);
                double applied = clock.Elapsed.TotalMilliseconds;
                Console.WriteLine($"BACKLOG {controller.Count} applied={applied:F2} ms");
                if (drain)
                {
                    using var guard = new Timer(_ =>
                    {
                        Console.WriteLine("BACKLOG test pump did not reach an empty queue for 10 seconds");
                        Environment.Exit(72);
                    }, null, 10000, Timeout.Infinite);
                    Forms.Application.DoEvents();
                }
                else
                {
                    var next = new DispatcherFrame();
                    dispatcher.BeginInvoke(DispatcherPriority.Input, () => next.Continue = false);
                    Dispatcher.PushFrame(next);
                }
                WaitForComposition();
                Console.WriteLine($"BACKLOG {controller.Count} through pump and DWM={clock.Elapsed.TotalMilliseconds:F2} ms");
                CheckLayer(controller.Overlay(t), 105, "boosted background layer");
            }
            var frame = new DispatcherFrame();
            List<double> delivery = [], service = [];
            // Post from a second thread at fixed intervals. This includes any
            // time spent waiting for the UI thread to finish a native repaint.
            var worker = Task.Run(() =>
            {
                for (int n = 0; n < 120; n++)
                {
                    Thread.Sleep(23);
                    int i = n;
                    long posted = Stopwatch.GetTimestamp();
                    dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
                    {
                        delivery.Add(Stopwatch.GetElapsedTime(posted).TotalMilliseconds);
                        var target = three[i % 3];
                        int level = i % 2 == 0 ? 120 : 125;
                        controller.Set(target, level);
                        if (controller.Level(target) != level || delivery.Count != i + 1)
                            throw new InvalidOperationException("Dropped or reordered work");
                        service.Add(Stopwatch.GetElapsedTime(posted).TotalMilliseconds);
                        if (i == 119) frame.Continue = false;
                    });
                }
            });
            Dispatcher.PushFrame(frame);
            worker.GetAwaiter().GetResult();
            Report("other thread to input dispatch", delivery);
            Report("other thread to level change", service);
            Check(service.Count == 120, "120 input callbacks in order");
            controller.SetPaused(true);
            Check(three.All(t => !IsWindowVisible(controller.Overlay(t))), "all boosted windows hidden");
            controller.SetPaused(false);
            DispatchFor(TimeSpan.FromMilliseconds(250));
            foreach (var t in three)
                CheckLayer(controller.Overlay(t), controller.Level(t), "resumed background layer");
            Resources("50 overlapping windows");
        }
        finally
        {
            controller.Reset();
            foreach (var window in windows) window.Dispose();
        }
    }
}
