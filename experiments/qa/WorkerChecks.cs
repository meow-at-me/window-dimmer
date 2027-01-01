using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Windows.Threading;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    private static void RequireWorkerChecks()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("DIMMER_RUNNER") != "github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS") != "Windows" || !Environment.UserInteractive)
            throw new InvalidOperationException("Worker checks require an isolated hosted Windows runner.");
    }

    // Latency supplies a visible out-of-process synthetic window and cleans it up.
    private static void WorkerChecks(Target target, Point point)
    {
        RequireWorkerChecks();
        Check(target.Alive && target.Pid != Environment.ProcessId && ClassOf(target.Hwnd) == "WindowDimmer.LatencyFixture",
            "external synthetic target");
        static T Inspect<T>(object instance, string field) => (T)(instance.GetType()
            .GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(instance)
            ?? throw new InvalidOperationException($"Missing worker field {field}"));
        int refuse = 0, deniedCount = 0;
        nint denied = 0;
        bool Protect(nint hwnd)
        {
            // Always require real protection. Simulate a negative answer only
            // while the protected layer is hidden.
            if (!ExcludeOwnLayer(hwnd)) return false;
            if (IsWindowVisible(hwnd) || Interlocked.Exchange(ref refuse, 0) == 0) return true;
            denied = hwnd;
            deniedCount++;
            return false;
        }
        using var worker = new WorkerBrightness(Protect);
        var owner = Inspect<Dispatcher>(worker, "_owner");
        var input = Inspect<Shortcuts>(worker, "_input");
        var engine = Inspect<Brightness>(worker, "_engine");
        var mouse = Inspect<Dispatcher>(input, "_mouse");
        var ui = Dispatcher.CurrentDispatcher;
        var ownerThread = owner.Thread;
        var mouseThread = mouse.Thread;
        var settings = new Settings { Keys = Mods.None, Wheel = Mods.CtrlShift, Theme = Appearance.Light };
        Check(worker.Configure(settings).Wheel && owner != ui && mouse != owner && mouse != ui, "three dispatchers");
        int changes = 0;
        List<string> errors = [];
        worker.Changed += () => { ui.VerifyAccess(); changes++; };
        worker.Error += text => { ui.VerifyAccess(); errors.Add(text); };
        bool NativeLevel(int level)
        {
            owner.VerifyAccess();
            nint h = engine.Overlay(target);
            if (!target.Alive || engine.Level(target) != level || engine.Count != (level == 100 ? 0 : 1)) return false;
            if (level == 100) return h == 0;
            return IsWindowVisible(h) && GetWindowRect(h, out var r) && r == Frame(target.Hwnd) &&
                GetWindowDisplayAffinity(h, out var wda) && wda == ExcludeFromCapture &&
                GetLayeredWindowAttributes(h, out _, out byte alpha, out uint flags) &&
                (flags & 2) != 0 && alpha == Shade.Alpha(level) &&
                IsWindowVisible(ChildOfLayer(h, 0, "Magnifier", null)) == (level > 100);
        }
        bool Applied(int level) => worker.Level(target) == level && worker.Count == (level == 100 ? 0 : 1) &&
            owner.Invoke(() => NativeLevel(level), DispatcherPriority.Normal);
        void Wheel(int delta)
        {
            if (!mouse.Invoke(() => WindowCatalog.Identify(GetAncestor(WindowFromPoint(point), 2)) == target &&
                input.AdjustAt(point, delta))) throw new InvalidOperationException("Wheel missed its fixture.");
        }
        List<int> trace = [];
        void Trace() => trace.Add(NativeLevel(engine.Level(target)) ? engine.Level(target) : -1);
        // Let the normal idle preparation finish before arming any rejection.
        owner.Invoke(() => { engine.Changed += Trace; }, DispatcherPriority.SystemIdle);
        foreach (int goal in new[] { 100, 125 })
        {
            worker.Reset();
            Pump();
            var hooks = owner.Hooks;
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            bool timedOut = false, posted = false;
            var barrier = owner.InvokeAsync(() =>
            {
                trace.Clear();
                entered.Set();
                timedOut = !release.Wait(3000);
            });
            // The UI's synchronous write must actually be queued before the
            // owner can run either operation. Never use a sleep to guess this.
            void Posted(object? sender, DispatcherHookEventArgs e)
            {
                if (!ui.CheckAccess()) return;
                posted = true;
                release.Set();
            }
            try
            {
                if (!entered.Wait(3000)) throw new TimeoutException("Worker barrier");
                Wheel(-120);
                hooks.OperationPosted += Posted;
                if (goal == 100) worker.Reset();
                else worker.Set(target, goal);
            }
            finally
            {
                hooks.OperationPosted -= Posted;
                release.Set();
                barrier.Task.GetAwaiter().GetResult();
            }
            int acknowledged = worker.Level(target);
            Pump(150);
            int[] actual = owner.Invoke(() => trace.ToArray(), DispatcherPriority.Normal);
            Console.WriteLine($"WORKER ORDER wheel=95 goal={goal} native={string.Join(',', actual)} ack={acknowledged}");
            Check(posted && !timedOut && actual.SequenceEqual(new[] { 95, goal }) &&
                acknowledged == goal && Applied(goal), "queued wheel precedes reset or slider assignment");
        }
        owner.Invoke(() => { engine.Changed -= Trace; });
        worker.Reset();
        Pump();
        nint popup = owner.Invoke(() => Inspect<LevelPopup>(worker, "_popup").Handle);
        string path = Path.GetTempFileName();
        var panel = new DimmerPanel(worker, settings, () => [new WindowItem(target, "Fixture", "Target", null)], path);
        panel.SettingsChanged += () =>
        {
            var (keys, wheel) = worker.Configure(settings);
            panel.ShortcutStatus(keys, wheel);
        };
        try
        {
            void Until(Func<bool> done, string stage)
            {
                var watch = Stopwatch.StartNew();
                while (!done())
                {
                    if (watch.Elapsed.TotalSeconds > 18) throw new TimeoutException(stage);
                    Pump(12);
                }
            }
            panel.Open();
            Until(() => panel.Ready && panel.Web != null, "Worker WebView2 startup");
            string Eval(string script)
            {
                var task = panel.Web!.ExecuteScriptAsync(script);
                Until(() => task.IsCompleted, "Worker panel script");
                return task.GetAwaiter().GetResult();
            }
            void Verify(int level, string warning)
            {
                string match = $"document.querySelector('[role=slider]')?.getAttribute('aria-valuenow') === '{level}' && " +
                    $"(document.querySelector('[role=alert]')?.textContent ?? '') === {JsonSerializer.Serialize(warning)}";
                Until(() => Eval(match) == "true", $"Worker panel level {level} and warning");
                Pump(80);
                Check(Eval(match) == "true" && worker.Warning == warning && Applied(level),
                    $"WebView2, worker and native state agree at {level}%");
            }
            const string step = """
                (() => {
                  const slider = document.querySelector('[role=slider]')
                  slider.focus()
                  for (const type of ['keydown','keyup'])
                    slider.dispatchEvent(new KeyboardEvent(type,{key:'ArrowRight',bubbles:true,cancelable:true}))
                })()
                """;
            Verify(100, "");
            string refusal = "";
            for (int attempt = 1; attempt <= 2; attempt++)
            {
                Interlocked.Exchange(ref refuse, 1);
                Eval(step);
                Until(() => errors.Count >= attempt, $"Missing capture warning {attempt}");
                refusal = errors[0];
                Verify(100, refusal);
                Check(refusal.Contains("capture") && errors.Count == attempt && errors[^1] == refusal &&
                    owner.Invoke(() => deniedCount == attempt && denied != 0 && !IsWindow(denied)),
                    $"protected hidden layer discarded, identical rejection {attempt} delivered once");
                if (attempt != 1) continue;
                void Change(string command, Func<bool> applied)
                {
                    Eval("window.chrome.webview.postMessage(" + command + ")");
                    Until(applied, command);
                    Verify(100, refusal);
                }
                Change("{action:'theme',option:'Dark'}", () => settings.Theme == Appearance.Dark);
                Change("{action:'indicator',value:0}", () => !settings.ShowLevel);
                Change("{action:'wheel',option:'Off'}", () => settings.Wheel == Mods.None);
                Check(mouse.Invoke(() => Inspect<nint>(input, "_hook") == 0), "wheel hook removed");
                Change("{action:'wheel',option:'Ctrl + Shift'}", () => settings.Wheel == Mods.CtrlShift);
                Check(mouse.Invoke(() => Inspect<nint>(input, "_hook") != 0 &&
                    Inspect<Mods>(input, "_modifiers") == Mods.CtrlShift), "wheel binding restored");
                Check(errors.Count == 1, "settings preserve the warning without duplicating it");
            }
            Eval(step);
            Until(() => errors.Count >= 3, "Missing recovery callback");
            Verify(105, "");
            Check(errors.Count == 3 && errors[^1] == "", "recovery clears the warning once");
            panel.Hide();
            Pump();
            Wheel(120);
            Until(() => Applied(110), "Hidden panel wheel");
            Check(!panel.IsVisible && !IsWindowVisible(popup), "hidden update honors disabled indicator");
            panel.Open();
            Verify(110, "");
            Eval("window.chrome.webview.postMessage({action:'indicator',value:1})");
            Until(() => settings.ShowLevel, "Re-enable indicator");
        }
        finally { panel.Close(); File.Delete(path); }
        Pump();
        Wheel(120);
        SpinUntil(() => Applied(115), "post-panel wheel");
        Check(IsWindowVisible(popup) && GetWindowDisplayAffinity(popup, out var mode) && mode == ExcludeFromCapture,
            "worker restored a protected indicator");
        nint listener = owner.Invoke(() => Inspect<System.Windows.Forms.NativeWindow>(input, "_listener").Handle);
        worker.Set(target, 125); // Leave a delivery queued on the UI while shutting down.
        nint layer = owner.Invoke(() => engine.Overlay(target));
        Check(Applied(125) && IsWindow(listener) && owner.Invoke(() => Inspect<bool>(worker, "_pending")),
            "live layer and input listener with a pending UI update");
        int prior = changes;
        var stop = Stopwatch.StartNew();
        worker.Dispose();
        stop.Stop();
        Pump();
        Check(owner.HasShutdownFinished && mouse.HasShutdownFinished && !ownerThread.IsAlive && !mouseThread.IsAlive &&
            layer != 0 && !IsWindow(layer) && !IsWindow(popup) && !IsWindow(listener) && changes == prior &&
            GetWindowDisplayAffinity(target.Hwnd, out var source) && source == 0,
            $"clean shutdown with queued delivery in {stop.Elapsed.TotalMilliseconds:F2} ms");
        Console.WriteLine("WORKER-CHECKS COMPLETE");
    }
}
