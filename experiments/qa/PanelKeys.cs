using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    // The bundled WebView2 panel, real host bridge and brightness controller.
    // Only DOM events in the test panel. No system keys are injected.
    private static void PanelKeys()
    {
        if (Environment.GetEnvironmentVariable("DIMMER_RUNNER") != "github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
            throw new InvalidOperationException("Requires an isolated hosted Windows runner");
        _ = System.Windows.Application.Current ?? new System.Windows.Application
            { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
        using var controller = new Brightness();
        using var fixture = new Sample(15, 90, "Keyboard source");
        var target = new Target(fixture.Handle, (uint)Environment.ProcessId, GetWindowThreadProcessId(fixture.Handle, out _));
        var panel = new DimmerPanel(controller, new Settings(),
            () => [new WindowItem(target, "Keyboard source", "Editor", null)]);
        try
        {
            controller.Prepare();
            panel.Reload();
            panel.Show();
            panel.LoadBrowser();
            void Until(Func<bool> done)
            {
                var timer = Stopwatch.StartNew();
                while (!done())
                {
                    if (timer.Elapsed.TotalSeconds > 20) throw new TimeoutException("No panel response");
                    Pump(15);
                }
            }
            Until(() => panel.Web != null && panel.Ready);
            var web = panel.Web!;
            string Eval(string code)
            {
                var task = web.ExecuteScriptAsync(code);
                Until(() => task.IsCompleted);
                return task.GetAwaiter().GetResult();
            }
            var commands = new List<int>();
            web.WebMessageReceived += (_, e) =>
            {
                using var message = JsonDocument.Parse(e.WebMessageAsJson);
                if (message.RootElement.GetProperty("action").GetString() == "level")
                    commands.Add(message.RootElement.GetProperty("value").GetInt32());
            };
            const string slider = "Number(document.querySelector('[role=slider]')?.getAttribute('aria-valuenow'))";
            int failures = 0;
            foreach (var (origin, step, interval, count) in new[] {
                (50, 5, 35, 7), (100, 5, 35, 7), (125, -5, 35, 7), (95, 5, 35, 7),
                (100, 5, 10, 2), (100, 5, 180, 4), (100, 5, 35, 7) })
            {
                controller.Set(target, origin);
                Until(() => Eval(slider) == origin.ToString());
                Pump(100);
                commands.Clear();
                var expected = Enumerable.Range(1, count).Select(i => origin + i * step).ToArray();
                var direction = step > 0 ? "ArrowRight" : "ArrowLeft";
                Eval($$"""
                    (() => {
                      const thumb = document.querySelector('[role=slider]')
                      thumb.focus()
                      const times = window.pressTimes = []
                      let remaining = {{count}}
                      window.keysDone = false
                      function key() {
                        times.push(Math.round(performance.now()))
                        for (const type of ['keydown','keyup'])
                          thumb.dispatchEvent(new KeyboardEvent(type, {key:'{{direction}}', bubbles:true, cancelable:true}))
                        if (--remaining) setTimeout(key, {{interval}})
                        else window.keysDone = true
                      }
                      key()
                    })()
                    """);
                Until(() => Eval("window.keysDone === true") == "true");
                Pump(500);
                int level = controller.Level(target);
                string shown = Eval(slider);
                string times = Eval("window.pressTimes.map(t => t-window.pressTimes[0])");
                bool correct = commands.SequenceEqual(expected) && level == expected[^1] &&
                    shown == level.ToString() && controller.Warning.Length == 0;
                Console.WriteLine($"KEYS from={origin} step={step} requested={interval}ms times={times} " +
                    $"commands={string.Join(',', commands)} goal={expected[^1]} actual={level} ui={shown} correct={correct}");
                if (!correct) failures++;
                if (level != 100) CheckLayer(controller.Overlay(target), level, "keyboard adjustment layer");
            }
            Check(failures == 0, $"all WebView2 key bursts complete, failures={failures}");
        }
        finally { panel.Close(); }
    }
}
