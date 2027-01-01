using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    // Synthetic owner-dispatch cost. No global input, indicator, browser or frame timing.
    private static void WorkerCost()
    {
        if (Environment.GetEnvironmentVariable("DIMMER_RUNNER") != "github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
            throw new InvalidOperationException("Worker cost requires a disposable hosted Windows runner.");
        const int steps = 10000, batch = 50;
        var limit = TimeSpan.FromSeconds(10);
        var ui = Dispatcher.CurrentDispatcher;
        using var process = Process.GetCurrentProcess();
        int failures = 0;
        foreach (int size in new[] { 1, 50 })
        {
            var windows = new List<Sample>();
            try
            {
                for (int i = 0; i < size; i++)
                    windows.Add(new Sample(32 + i * 5, 40 + i * 3, $"Worker cost {i}"));
                var targets = windows.Select(w => new Target(w.Handle, (uint)process.Id,
                    GetWindowThreadProcessId(w.Handle, out _))).ToArray();
                foreach (bool worker in new[] { size == 50, size != 50 }) Run(targets, worker);
            }
            finally { foreach (var window in windows) window.Dispose(); }
        }
        Check(failures == 0, "worker cost dispatch, application, snapshots and cleanup");

        void Run(Target[] targets, bool worker)
        {
            string tag = $"owner={(worker ? "worker" : "ui")} windows={targets.Length}";
            Target active = targets[^1];
            IPanelBrightness view = worker ? new WorkerBrightness() : new Brightness();
            // Resolve test access once. Panel Set is synchronous and cannot stand
            // in for the engine edits normally delivered on the shortcuts' STA.
            T Field<T>(string name) => (T)(typeof(WorkerBrightness)
                .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(view)
                ?? throw new MissingFieldException(name));
            var owner = ui;
            bool Valid(nint layer, int level) => IsWindowVisible(layer) &&
                GetLayeredWindowAttributes(layer, out _, out byte alpha, out uint flags) &&
                (flags & 2) != 0 && alpha == Shade.Alpha(level) &&
                GetWindowDisplayAffinity(layer, out var affinity) && affinity == ExcludeFromCapture;
            try
            {
                if (worker) owner = Field<Dispatcher>("_owner");
                var engine = worker ? Field<Brightness>("_engine") : (Brightness)view;
                foreach (var t in targets) view.Set(t, 50);
                DispatchFor(TimeSpan.FromMilliseconds(120));
                var layers = owner.Invoke(() => targets.Select(engine.Overlay).ToArray(),
                    DispatcherPriority.Normal, CancellationToken.None, limit);
                Check(view.Count == targets.Length && layers.Distinct().Count() == targets.Length &&
                    layers.All(h => Valid(h, 50)), $"worker cost setup {tag}");
                // Force an acknowledged panel edit each time, outside the asynchronous series.
                long bytes = GC.GetTotalAllocatedBytes(true), start = Stopwatch.GetTimestamp();
                for (int i = 0; i < 100; i++)
                {
                    int level = (i & 1) == 0 ? 55 : 50;
                    view.Set(active, level);
                    if (view.Level(active) != level || !Valid(layers[^1], level)) failures++;
                }
                double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                long writes = GC.GetTotalAllocatedBytes(true) - bytes;
                DispatchFor(TimeSpan.FromMilliseconds(50));
                bytes = GC.GetAllocatedBytesForCurrentThread();
                start = Stopwatch.GetTimestamp();
                for (int i = 0; i < steps; i++)
                    if (view.Level(targets[i % targets.Length]) != 50) failures++;
                double reads = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                long readBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
                Console.WriteLine($"WORKER-COST {tag} panel-set-100-ms={ms:F2} bytes/set={writes / 100} " +
                    $"panel-read-10000-ms={reads:F3} ui-read-bytes={readBytes}");

                foreach (bool blocked in new[] { false, true })
                {
                    view.Set(active, 50);
                    DispatchFor(TimeSpan.FromMilliseconds(50));
                    var frame = new DispatcherFrame();
                    using var gate = new ManualResetEventSlim();
                    List<double> times = new(steps), first = new(steps / batch);
                    int updates = 0, wrong = 0, stale = 0, delivered = 0, group = 0;
                    int sentDuringBlock = 0, doneDuringBlock = 0;
                    bool blocking = false;
                    long posted = 0;
                    // Different final levels make an obsolete snapshot detectable at each boundary.
                    int LevelAt(int i) => i % batch == batch - 1 ? (i / batch % 2 == 0 ? 65 : 70)
                        : (i % 2 == 0 ? 55 : 60);
                    void Updated() => updates++;
                    Action begin = () =>
                    {
                        if (view.Level(active) != (group == 0 ? 50 : LevelAt(group * batch - 1))) stale++;
                        group++;
                        Volatile.Write(ref blocking, blocked);
                        gate.Set();
                        if (blocked) Thread.Sleep(16);
                        Volatile.Write(ref blocking, false);
                    };
                    Action step = () =>
                    {
                        int i = delivered++, level = LevelAt(i);
                        engine.Set(active, level);
                        double elapsed = Stopwatch.GetElapsedTime(posted).TotalMilliseconds;
                        if (Volatile.Read(ref blocking)) doneDuringBlock++;
                        times.Add(elapsed);
                        if (i % batch == 0) first.Add(elapsed);
                        if (engine.Level(active) != level || engine.Count != targets.Length ||
                            engine.Warning.Length != 0 || engine.Overlay(active) != layers[^1] ||
                            !Valid(layers[^1], level)) wrong++;
                    };
                    view.Changed += Updated;
                    process.Refresh();
                    var cpu = process.TotalProcessorTime;
                    bytes = GC.GetTotalAllocatedBytes(true);
                    start = Stopwatch.GetTimestamp();
                    // One outstanding write. Bound both queues and charge native
                    // service plus any wait for the owner to accept the request.
                    var producer = Task.Run(() =>
                    {
                        try
                        {
                            for (int i = 0; i < steps; i++)
                            {
                                if (i % batch == 0)
                                {
                                    gate.Reset();
                                    ui.BeginInvoke(DispatcherPriority.Normal, begin);
                                    if (!gate.Wait(limit)) throw new TimeoutException("UI gate stalled");
                                }
                                if (Volatile.Read(ref blocking)) sentDuringBlock++;
                                posted = Stopwatch.GetTimestamp();
                                owner.Invoke(step, DispatcherPriority.Normal, CancellationToken.None, limit);
                            }
                        }
                        finally { ui.BeginInvoke(DispatcherPriority.Normal, () => frame.Continue = false); }
                    });
                    Dispatcher.PushFrame(frame);
                    producer.GetAwaiter().GetResult();
                    ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    long allocated = GC.GetTotalAllocatedBytes(true) - bytes;
                    process.Refresh();
                    double cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
                    view.Changed -= Updated;
                    for (int i = 0; i < targets.Length; i++)
                    {
                        int expected = i == targets.Length - 1 ? LevelAt(steps - 1) : 50;
                        if (view.Level(targets[i]) != expected || !Valid(layers[i], expected)) stale++;
                    }
                    string phase = $"{tag} blocked={blocked}";
                    Console.WriteLine($"WORKER-COST {phase} delivered={delivered}/{steps} wrong={wrong} stale={stale} " +
                        $"sent-during-block={sentDuringBlock} applied-during-block={doneDuringBlock} " +
                        $"ui-notifications={updates} cpu-ms={cpuMs:F1} wall-ms={ms:F1} process-bytes/step={allocated / steps}");
                    Report($"owner apply {phase}", times);
                    Report($"first after UI gate {phase}", first);
                    if (delivered != steps || wrong != 0 || stale != 0 || updates == 0 || (blocked && sentDuringBlock == 0) ||
                        view.Count != targets.Length || view.Warning.Length != 0) failures++;
                }
                view.Reset();
                DispatchFor(TimeSpan.FromMilliseconds(50));
                Check(view.Count == 0 && targets.All(t => view.Level(t) == 100) &&
                    layers.All(h => !IsWindow(h)), $"worker cost reset {tag}");
            }
            finally { view.Dispose(); }
            if (worker) Check(!owner.Thread.IsAlive, $"worker dispatcher stopped {tag}");
        }
    }
}
