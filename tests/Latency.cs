using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    // Separate process so WinEvent tracking sees real out-of-process move events.
    private static void LatencyTarget()
    {
        int gray = 128, stamp = 0, requested = 0, painted = 0;
        WindowProc proc = (hwnd, message, w, l) =>
        {
            if (message == 0x8005)
            {
                gray = Math.Clamp((int)w, 64, 128);
                stamp = (int)l;
                InvalidateRect(hwnd, 0, false);
                return ++requested;
            }
            // Acknowledges only a completed paint in this synthetic window.
            // Composition and visibility still require a pixel observation.
            if (message == 0x8006) return painted;
            if (message != 15) return DefWindowProc(hwnd, message, w, l);
            int painting = requested;
            var dc = GetDC(hwnd);
            try
            {
                using var g = System.Drawing.Graphics.FromHdc(dc);
                g.Clear(System.Drawing.Color.FromArgb(gray, gray, gray));
                // The ordinary probe sends zero. Draw the optional pair before
                // the fixed marks, which tell the reader this stripe is ready.
                if (stamp != 0)
                {
                    var black = System.Drawing.Brushes.Black;
                    var white = System.Drawing.Brushes.White;
                    g.FillRectangle(stamp > 0 ? black : white, 61, 32, 6, 16);
                    g.FillRectangle(stamp > 0 ? white : black, 67, 32, 6, 16);
                    // Paint the fixed black mark last. A gray of 128 alone
                    // would already pass the white marker's minimum of 110.
                    g.FillRectangle(white, 53, 32, 8, 16);
                }
                g.FillRectangle(System.Drawing.Brushes.Black, 45, 32, 8, 16);
                if (stamp == 0) g.FillRectangle(System.Drawing.Brushes.White, 53, 32, 8, 16);
                g.DrawString("Restore sample 0123456789", System.Drawing.SystemFonts.DefaultFont,
                    System.Drawing.Brushes.White, 75, 30);
            }
            finally { ReleaseDC(hwnd, dc); ValidateRect(hwnd, 0); }
            painted = painting;
            return 0;
        };
        var wc = new WindowClass { Name = "WindowDimmer.LatencyFixture", Procedure = proc,
            Instance = GetModuleHandle(null), Background = GetStockObject(2) };
        if (RegisterClass(ref wc) == 0) return;
        var work = Monitor(MonitorFromPoint(new Point(0, 0), 2)).Work;
        var window = CreateWindowEx(ExTopmost, wc.Name, "Window Dimmer timing test", 0x80000000,
            work.Left + 90, work.Top + 120, 480, 240, 0, 0, wc.Instance, 0);
        ShowWindow(window, 4);
        SetWindowPos(window, Topmost, 0, 0, 0, 0, NoSize | NoMove | Show | NoActivate);
        var timeout = Stopwatch.StartNew();
        while (IsWindow(window) && timeout.Elapsed.TotalMinutes < 12)
        {
            Forms.Application.DoEvents();
            Thread.Sleep(1);
        }
        if (IsWindow(window)) DestroyWindow(window);
        GC.KeepAlive(proc);
    }

    private static void Latency(bool prepare, string[] args)
    {
        if (args.Contains("--uncover")) RequireHostedUncover();
        _ = System.Windows.Application.Current ?? new System.Windows.Application
            { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
        string file = Environment.ProcessPath!;
        var start = new ProcessStartInfo(file) { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden };
        if (file.EndsWith("dotnet.exe", StringComparison.OrdinalIgnoreCase)) start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add("--latency-target");
        using var host = Process.Start(start)!;
        Target target = default;
        using var controller = new Brightness();
        LevelPopup? popup = null;
        try
        {
            var wait = Stopwatch.StartNew();
            while (target == default && wait.Elapsed.TotalSeconds < 15)
            {
                Pump(70);
                EnumWindows((h, _) =>
                {
                    GetWindowThreadProcessId(h, out uint pid);
                    if (pid != host.Id || ClassOf(h) != "WindowDimmer.LatencyFixture") return true;
                    target = WindowCatalog.Identify(h);
                    return target == default;
                }, 0);
            }
            Check(target.Alive, "separate latency fixture ready");
            var frame = Frame(target.Hwnd);
            var p = new Point(frame.Left + 40, frame.Top + 40);
            Check(WindowFromPoint(p) == target.Hwnd, "latency sample unobstructed");
            if (args.Contains("--uncover")) { Uncover(target, p); return; }
            if (args.Contains("--observe")) { ObserveRestore(controller, target); return; }
            if (args.Contains("--restore")) { RestoreTrials(controller, target, args.Contains("--full") ? 500 : 50); return; }
            if (args.Contains("--redraw")) { ProbeRedraw(target, p); return; }
            if (args.Contains("--probe") && args.Contains("--stamp"))
            {
                ProbeStamp(target, p, args.Contains("--strict"), args.Contains("--await-paint"));
                return;
            }
            if (args.Contains("--probe")) { ProbeRestore(target, p, args.Contains("--strict")); return; }
            if (args.Contains("--stress")) { Stress(controller, target, p); return; }
            var watch = new Stopwatch();
            double Now() => watch.Elapsed.TotalMilliseconds;
            if (prepare)
            {
                watch.Restart();
                (popup = new LevelPopup()).Prepare(Appearance.System);
                double prepared = Now();
                controller.Prepare();
                Console.WriteLine($"Startup preparation: hidden indicator {prepared:F2} ms, lightness {Now() - prepared:F2} ms");
                Check(!popup.IsVisible, "preparation never displays a popup");
            }
            void Flush()
            {
                Forms.Application.DoEvents();
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { }));
                DwmFlush();
            }
            var stats = new Dictionary<string, List<double>>();
            void Add(string name, double value)
            {
                if (!stats.TryGetValue(name, out var results)) stats[name] = results = new();
                results.Add(value);
            }
            bool ready = false;
            double queued = 0, shade = 0, panel = 0;
            using var input = new Shortcuts((window, delta) =>
            {
                if (window != target) return;
                queued = Now();
                controller.Set(target, controller.Level(target) + delta);
                shade = Now();
                (popup ??= new LevelPopup()).Display(target, controller.Level(target));
                panel = Now();
                ready = true;
            });
            int trials = args.Contains("--full") ? 200 : 20;
            for (int i = 0; i <= trials * 2; i++)
            {
                bool reopen = i <= trials;
                if (reopen)
                {
                    popup?.Dismiss();
                    controller.Reset();
                }
                Flush();
                ready = false;
                watch.Restart();
                bool accepted = input.AdjustAt(p, reopen || i % 2 == 1 ? -120 : 120);
                while (accepted && !ready && Now() < 1500) Forms.Application.DoEvents();
                if (!ready) throw new InvalidOperationException("The wheel test window was covered");
                Flush();
                double done = Now();
                if (!IsWindowVisible(controller.Overlay(target)) || popup?.IsVisible != true)
                    throw new InvalidOperationException("Layer or indicator unavailable");
                string group = i == 0 ? "First wheel" : reopen ? "Reopen" : "Continuous";
                Add(group + " input dispatch", queued);
                Add(group + " layer only", shade - queued);
                Add(group + " indicator only", panel - shade);
                Add(group + " through DWM", done);
            }
            var hide = Stopwatch.StartNew();
            while (popup!.IsVisible && hide.ElapsedMilliseconds < 3000)
            {
                Forms.Application.DoEvents();
                Thread.Sleep(1);
            }
            Console.WriteLine($"Indicator auto-hide after final frame: {hide.Elapsed.TotalMilliseconds:F1} ms");
            for (int i = 0; i < trials; i++)
            {
                int x = frame.Left + (i % 2 == 0 ? 48 : 0);
                Flush();
                watch.Restart();
                SetWindowPos(target.Hwnd, 0, x, frame.Top, 0, 0, NoSize | NoZOrder | NoActivate);
                var layer = controller.Overlay(target);
                while (Now() < 1000)
                {
                    Forms.Application.DoEvents();
                    if (GetWindowRect(layer, out var r) && r.Left == x) break;
                    Thread.Yield();
                }
                if (!GetWindowRect(layer, out var end) || end.Left != x) throw new TimeoutException("Tracking failed");
                Add("Move until aligned", Now());
                Flush();
                Add("Move through DWM", Now());
            }
            controller.Reset();
            for (int i = 0; i < 12; i++)
            {
                Flush();
                watch.Restart();
                controller.Set(target, 125);
                double apply = Now();
                Flush();
                Add(i == 0 ? "First boost" : "Repeat boost", apply);
                Add(i == 0 ? "First boost through DWM" : "Repeat boost through DWM", Now());
                controller.Reset();
            }
            foreach (var pair in stats)
            {
                var a = pair.Value.Order().ToArray();
                double P(double percentile) => a[(int)Math.Ceiling(a.Length * percentile) - 1];
                Console.WriteLine($"{pair.Key,-29} n={a.Length,2} p50={P(.5),7:F2} p95={P(.95),7:F2} p99={P(.99),7:F2} max={a[^1],7:F2} ms");
            }
            // Keep sampling outside the timing loops. The target lives in a
            // separate process, so the samples only include the controller.
            using var process = Process.GetCurrentProcess();
            foreach (int level in new[] { 100, 50, 125, 100 })
            {
                controller.Set(target, level);
                Pump(360);
                Check(controller.Level(target) == level, $"timing fixture at {level}%");
                process.Refresh();
                Console.WriteLine($"Harness private commit at {level}%: {process.PrivateMemorySize64 / 1048576d:F1} MiB");
            }
        }
        finally
        {
            popup?.Close();
            controller.Reset();
            if (target.Alive) PostMessage(target.Hwnd, 0x10, 0, 0);
            WaitForTestApp(host);
        }
    }
}
