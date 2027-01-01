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
        bool lifecycle = Environment.GetCommandLineArgs().Contains("--lifecycle");
        bool rejectNextHidden = false;
        nint denied = 0;
        using var controller = !lifecycle ? new Brightness() : new Brightness(h =>
        {
            // Always apply the real protection first. Only simulate a negative
            // result on a hidden layer before it would be shown.
            if (!ExcludeOwnLayer(h)) return false;
            if (!rejectNextHidden || IsWindowVisible(h)) return true;
            rejectNextHidden = false;
            denied = h;
            return false;
        });
        using var fixture = new Sample(15, 90, "Keyboard source");
        var target = new Target(fixture.Handle, (uint)Environment.ProcessId, GetWindowThreadProcessId(fixture.Handle, out _));
        List<WindowItem> rows = [new WindowItem(target, "Keyboard source", "Editor", null)];
        var panel = new DimmerPanel(controller, new Settings(), () => [.. rows]);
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
            if (!lifecycle) return;

            using var other = new Sample(315, 90, "Second source");
            var second = new Target(other.Handle, (uint)Environment.ProcessId, GetWindowThreadProcessId(other.Handle, out _));
            rows.Add(new WindowItem(second, "Second source", "Editor", null));
            // Observe actual host replies without replacing either side of the bridge.
            Eval("""
                window.life = {ack:-1, ids:[], empty:-1, ordered:true, replies:0, lists:[]}
                window.chrome.webview.addEventListener("message", ({data}) => {
                  if (!Number.isSafeInteger(data.ack) || data.ack < life.ack) life.ordered = false
                  life.ack = data.ack
                  life.replies++
                  if (data.windows !== null) life.ids = data.windows.map(row => row.id)
                  else if (!Object.keys(data.levels).length) life.empty = data.ack
                  if (data.windows?.length) life.lists.push(data.windows.map(row => row.level))
                })
                life.key = (i, key) => {
                  const thumb = document.querySelectorAll('[role=slider]')[i]
                  thumb.focus()
                  for (const type of ['keydown','keyup'])
                    thumb.dispatchEvent(new KeyboardEvent(type, {key, bubbles:true, cancelable:true}))
                }
                life.reset = () => document.querySelector('button[aria-label^="Reset "]').click()
                life.ok = (ack,a,b) => {
                  const rows = document.querySelectorAll('li')
                  return life.ordered && life.ack === ack && rows.length === 2 &&
                    [a,b].every((v,i) => rows[i].querySelector('[role=slider]').getAttribute('aria-valuenow') === String(v)
                      && rows[i].querySelector('button[aria-label^="Reset "]').textContent === v + '%')
                }
                """);
            controller.Reset();
            panel.Reload();
            Until(() => Eval("life.ids.length === 2 && life.ack > 0") == "true");
            long ack = long.Parse(Eval("life.ack"));
            var oldIds = JsonSerializer.Deserialize<long[]>(Eval("life.ids"))!;
            void Verify(int a, int b, bool warning = false)
            {
                string condition = $"life.ok({ack},{a},{b})";
                Console.WriteLine($"LIFECYCLE expecting {a}/{b} ack={ack} capture-warning={warning}");
                Until(() => Eval(condition) == "true");
                Pump(100);
                string text = controller.Warning;
                Check(Eval(condition) == "true" && controller.Level(target) == a && controller.Level(second) == b &&
                    (warning ? text.Contains("exclude") && text.Contains("capture") : text.Length == 0) &&
                    Eval($"(document.querySelector('[role=alert]')?.textContent ?? '') === {JsonSerializer.Serialize(text)}") == "true",
                    $"LIFECYCLE host and both controls {a}/{b} ack={ack} capture-warning={warning}");
                foreach (var (window, level) in new[] { (target, a), (second, b) })
                {
                    if (level == 100) Check(controller.Overlay(window) == 0, "no assigned layer at 100%");
                    else CheckLayer(controller.Overlay(window), level, "lifecycle layer");
                }
            }
            void Edit(string code, params int[] expected)
            {
                commands.Clear();
                Eval(code);
                Until(() => commands.Count >= expected.Length);
                Check(commands.SequenceEqual(expected), $"LIFECYCLE commands {string.Join(',', commands)}");
                ack += expected.Length;
            }
            Verify(100, 100);
            Edit("life.replies=0; life.key(0,'ArrowRight'); life.key(1,'ArrowLeft')", 105, 95);
            Verify(105, 95);
            Console.WriteLine("LIFECYCLE two-row replies=" + Eval("life.replies"));
            Edit("life.reset()", 100);
            Verify(100, 95);
            Edit("life.replies=0; life.empty=-1; life.key(0,'ArrowRight'); life.reset()", 105, 100);
            Verify(100, 95);
            Console.WriteLine("LIFECYCLE rapid return " + Eval("({replies:life.replies, empty:life.empty===life.ack})"));
            // An unchanged reset requires an acknowledgement with no changed rows.
            Edit("life.empty=-1; life.reset()", 100);
            Verify(100, 95);
            Check(Eval("life.empty") == ack.ToString(), "empty delta acknowledged the unchanged reset");
            controller.Set(target, 75);
            Verify(75, 95);
            controller.Set(target, 100);
            Verify(100, 95);
            rejectNextHidden = true;
            Edit("life.key(0,'ArrowRight')", 105);
            Verify(100, 95, warning: true);
            Check(denied != 0 && !IsWindowVisible(denied), "rejected hidden layer was discarded");
            panel.ShortcutStatus(true, true);
            Verify(100, 95, warning: true);
            Check(controller.Warning.Length > 0, "updating shortcut status retained the capture warning");
            controller.Set(target, 85);
            Verify(85, 95);

            panel.Hide();
            Pump(150);
            Check(!panel.IsVisible, "panel hidden during the external change");
            controller.Set(target, 70);
            panel.Open();
            Check(panel.IsVisible && panel.Web != null, "panel visible after quick reopen");
            Until(() => panel.Ready && Eval($"life.ids.length === 2 && !life.ids.some(id => [{oldIds[0]},{oldIds[1]}].includes(id))") == "true");
            Verify(70, 95);
            // Send a fresh sequence with an expired ID. The next real key uses
            // that same sequence, proving stale ID rejection did not consume it.
            commands.Clear();
            Eval($"window.chrome.webview.postMessage({{action:'level',id:{oldIds[0]},value:45,seq:{ack + 1}}})");
            Until(() => commands.Count > 0);
            Check(commands.SequenceEqual(new[] { 45 }), "stale row command reached the real host");
            Verify(70, 95);
            Edit("life.key(0,'ArrowRight')", 75);
            Verify(75, 95);
            // Reopen a suspended browser with the brightness changed while hidden.
            // Count complete nonempty lists on the receiving side, excluding the
            // privacy clear sent on hide and all incremental updates.
            const int cycles = 12;
            foreach (int hidden in new[] { 200, 0 })
            {
                Eval("life.lists = []");
                List<double> open = [];
                long allocated = 0;
                for (int i = 0; i < cycles; ++i)
                {
                    int next = i % 2 == 0 ? 70 : 75;
                    panel.Hide();
                    if (hidden != 0) Pump(hidden);
                    controller.Set(target, next);
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    long start = Stopwatch.GetTimestamp();
                    panel.Open();
                    allocated += GC.GetAllocatedBytesForCurrentThread() - before;
                    open.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                    Check(ReferenceEquals(panel.Web, web) && !panel.IsActive, "reuse nonactivating browser");
                    Verify(next, 95);
                }
                var lists = JsonSerializer.Deserialize<int[][]>(Eval("life.lists"))!;
                Console.WriteLine($"LIFECYCLE reopens={cycles} hidden-ms={hidden} lists={lists.Length} managed-bytes/open={allocated / cycles}");
                Report("panel synchronous reopen", open);
                Check(lists.Length == cycles && lists.Select((v, i) =>
                    v.Length == 2 && v[0] == (i % 2 == 0 ? 70 : 75) && v[1] == 95).All(ok => ok),
                    "each reopen delivered exactly one current window list");
            }
            controller.Reset();
            Verify(100, 100);
        }
        finally { panel.Close(); }
    }
}
