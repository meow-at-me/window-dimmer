using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Forms = System.Windows.Forms;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    // Called only after LiveInput has verified its initial text and background EXE.
    private static void LoadingKeys(Process app, Forms.Form editor, Forms.TextBox field,
        Action tick, Action<LivePacket[]> send)
    {
        const string marker = @"Local\WindowDimmer.PanelReady.QA";
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("DIMMER_RUNNER") != "github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS") != "Windows" ||
            Environment.GetEnvironmentVariable("DIMMER_LOAD_KEYS") != "true" ||
            Environment.GetEnvironmentVariable("DIMMER_LOAD_READY_EVENT") != marker ||
            !Environment.Is64BitProcess || !Environment.UserInteractive ||
            editor is not InputEditor || field.FindForm() != editor || app.StartInfo.Arguments != "--background")
            throw new InvalidOperationException("Requires LiveInput on an isolated hosted Windows runner.");
        tick();
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, marker, out bool fresh);
        using var open = EventWaitHandle.OpenExisting(@"Local\WindowDimmer.Open.v1");
        if (!fresh || ready.WaitOne(0)) throw new InvalidOperationException("Stale panel ready marker.");

        // Inspect only this EXE's top-level HWNDs. No UIA or calls into the loading dispatcher.
        nint panel = 0;
        long activation = 0, visible = 0, loaded = 0, lastNotReady = 0;
        void Probe()
        {
            nint found = 0;
            bool adjusted = false;
            if (!EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out var pid);
                if (pid != app.Id || !IsWindowVisible(h)) return true;
                string cls = ClassOf(h);
                if (cls == "WindowDimmer.Shade") adjusted = true;
                if (cls.StartsWith("HwndWrapper[", StringComparison.Ordinal) &&
                    GetWindowRect(h, out var r) && r.Width > 200 && r.Height > 100) found = h;
                return true;
            }, 0)) throw new InvalidOperationException("Cannot inspect panel visibility.");
            if (adjusted || !GetWindowDisplayAffinity(editor.Handle, out var affinity) || affinity != 0)
                throw new InvalidOperationException("Expected an unadjusted, capturable editor.");
            if (panel != 0 && found != panel) throw new InvalidOperationException("First panel disappeared.");
            if (found == 0 || panel != 0) return;
            if (activation == 0) throw new InvalidOperationException("Panel already visible before first activation.");
            panel = found;
            visible = Stopwatch.GetTimestamp();
        }
        Probe();

        const int period = 50, baseline = 40, capacity = 600;
        int wanted = 300, sent = 0, received = 0;
        string prefix = field.Text;
        const string alphabet = "abcdefghijklmnopqrstuvwxyz0123456789";
        var random = new Random(739);
        var chars = new char[capacity];
        for (int i = 0; i < capacity; i++) chars[i] = alphabet[random.Next(alphabet.Length)];
        string expected = prefix + new string(chars);
        var batches = new (long start, int phase)[capacity];
        List<double>[] late = [[], [], []], delay = [[], [], []];
        bool unexpected = false;
        void Changed(object? sender, EventArgs e)
        {
            long now = Stopwatch.GetTimestamp();
            if (received >= sent) { unexpected = true; return; }
            var batch = batches[received++];
            delay[batch.phase].Add(Stopwatch.GetElapsedTime(batch.start, now).TotalMilliseconds);
            if (!field.Text.AsSpan().SequenceEqual(expected.AsSpan(0, prefix.Length + received))) unexpected = true;
        }
        field.TextChanged += Changed;
        try
        {
            long start = Stopwatch.GetTimestamp();
            double due = 0, nextProbe = 0;
            while (true)
            {
                tick(); // LiveInput checks the sticky focus, menu and shortcut flags.
                if (unexpected) throw new InvalidOperationException("Unexpected edit or out-of-order character.");
                double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (ms >= 30_000 || received < sent && Stopwatch.GetElapsedTime(batches[received].start).TotalSeconds > 2)
                    throw new TimeoutException("Typing or character delivery stalled.");
                if (sent == baseline && activation == 0 && ms >= due)
                {
                    Probe();
                    if (ready.WaitOne(0)) throw new InvalidOperationException("Ready before activation.");
                    activation = lastNotReady = Stopwatch.GetTimestamp();
                    if (!open.Set()) throw new InvalidOperationException("Panel activation failed.");
                }
                if (activation != 0 && loaded == 0)
                {
                    long poll = Stopwatch.GetTimestamp();
                    bool signaled = ready.WaitOne(0);
                    long observed = Stopwatch.GetTimestamp();
                    if (Stopwatch.GetElapsedTime(activation, observed).TotalSeconds > 20)
                        throw new TimeoutException("No verified WebView2 ready and first push within 20 seconds.");
                    if (signaled)
                    {
                        loaded = observed;
                        wanted = Math.Max(wanted, sent + 40);
                    }
                    else lastNotReady = poll;
                }
                if (loaded != 0 && sent == wanted && received == sent && ms >= due &&
                    Stopwatch.GetElapsedTime(loaded).TotalSeconds >= 2)
                {
                    Probe();
                    break;
                }
                if (ms >= due && (sent < wanted || loaded == 0))
                {
                    int phase = activation == 0 ? 0 : loaded == 0 ? 1 : 2;
                    ushort key = char.ToUpperInvariant(chars[sent]);
                    LivePacket[] pair = [new() { Type = 1, VirtualKey = key },
                        new() { Type = 1, VirtualKey = key, KeyFlags = 2 }];
                    long batch = Stopwatch.GetTimestamp();
                    batches[sent++] = (batch, phase);
                    send(pair); // Includes LiveInput's guard and pre-send message pump.
                    double issued = Stopwatch.GetElapsedTime(start, batch).TotalMilliseconds;
                    late[phase].Add(issued - due);
                    // Record stalls without injecting a catch-up burst or dropping a planned key.
                    due = (issued - due >= period ? issued : due) + period;
                    continue;
                }
                if (received != sent) { Thread.Yield(); continue; }
                if (activation != 0 && ms >= nextProbe)
                {
                    Probe();
                    nextProbe = ms + (panel == 0 ? 20 : 250);
                }
                Thread.Sleep(1);
            }
            tick();
            Check(!unexpected && received == sent && sent == wanted &&
                field.Text.AsSpan().SequenceEqual(expected.AsSpan(0, prefix.Length + sent)),
                "loading preserved every ordered character and editor focus");
            Check(panel != 0 && loaded != 0 && delay[1].Count > 0 && delay[2].Count >= 40,
                "first panel visible with typing during loading and after the host's initial push");
        }
        finally
        {
            field.TextChanged -= Changed;
            double SinceOpen(long t) => t == 0 ? -1 : Stopwatch.GetElapsedTime(activation, t).TotalMilliseconds;
            Console.WriteLine($"LOAD-KEYS level=100 period-ms={period} sent={sent} received={received} unexpected={unexpected} " +
                $"visible-ms={SinceOpen(visible):F2} last-not-ready-ms={SinceOpen(lastNotReady):F2} ready-ms={SinceOpen(loaded):F2}");
            string[] phases = ["baseline", "loading", "ready"];
            for (int i = 0; i < phases.Length; i++)
            {
                string label = "load-keys " + phases[i];
                Console.WriteLine($"LOAD-KEYS phase={phases[i]} sent={late[i].Count} received={delay[i].Count} " +
                    $"batch-stalls-ge50ms={delay[i].FindAll(t => t >= period).Count} cadence-stalls-ge50ms={late[i].FindAll(t => t >= period).Count}");
                if (delay[i].Count != 0) Report(label + " guarded batch to TextChanged", delay[i]);
                if (late[i].Count != 0) Report(label + " cadence lateness", late[i]);
            }
        }
    }
}
