using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using Forms = System.Windows.Forms;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    // Called from LiveInput after its final Home. Reuse its foreground guard,
    // shortcut leak detection, and the only SendInput entry point.
    private static void ConcurrentInput(Process app, Forms.Form editor, Forms.TextBox field,
        Action tick, Action<LivePacket[]> send)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("DIMMER_RUNNER") != "github-hosted" ||
            !Environment.Is64BitProcess || !Environment.UserInteractive || field.FindForm() != editor)
            throw new InvalidOperationException("Concurrent input requires the isolated hosted editor.");
        tick();
        string exe = Environment.ProcessPath!;
        var start = new ProcessStartInfo(exe)
            { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        if (exe.EndsWith("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add("--latency-target");
        using var host = Process.Start(start) ?? throw new InvalidOperationException("Second fixture failed to start.");
        var other = default(Target);
        bool activated = false;
        EventProc onForeground = (_, _, _, _, _, _, _) => activated = true;
        var hook = SetWinEventHook(3, 3, 0, onForeground, (uint)host.Id, 0, 0);
        try
        {
            Check(hook != 0, "watch only the second fixture for unintended activation");
            void Poll()
            {
                tick();
                if (activated || !field.Focused || GetForegroundWindow() != editor.Handle)
                    throw new InvalidOperationException("The background fixture interrupted editor focus.");
                if (host.HasExited || other != default && !other.Alive)
                    throw new InvalidOperationException("Second fixture exited.");
            }
            void Await(Func<bool> ready, string phase, int timeout = 3000)
            {
                var timer = Stopwatch.StartNew();
                do
                {
                    Poll();
                    if (ready()) return;
                    Thread.Sleep(1);
                } while (timer.ElapsedMilliseconds < timeout);
                throw new TimeoutException(phase);
            }
            Await(() =>
            {
                var h = FindWindowEx(0, 0, "WindowDimmer.LatencyFixture", null);
                var thread = GetWindowThreadProcessId(h, out var pid);
                if (thread == 0 || pid != host.Id || !IsWindowVisible(h)) return false;
                other = new Target(h, pid, thread);
                return true;
            }, "Second test window", 15000);

            var a = editor.Handle;
            var b = other.Hwnd;
            var work = Monitor(MonitorFromWindow(a, 2)).Work;
            int width = Math.Min(520, (work.Width - 60) / 2);
            Check(width >= 220 && SetWindowPos(a, 0, work.Left + 16, work.Top + 32, width, 300, NoActivate | NoZOrder) &&
                SetWindowPos(b, Topmost, work.Left + width + 36, work.Top + 32, width, 240, NoActivate),
                "two non-overlapping fixtures without activation");
            void OriginalSources()
            {
                Check(GetWindowDisplayAffinity(a, out var first) && first == 0 &&
                    GetWindowDisplayAffinity(b, out var second) && second == 0, "both source affinities remain unchanged");
            }
            void PointAt(nint window)
            {
                Poll();
                var rect = Frame(window);
                var p = new Point(rect.Left + 48, rect.Top + 72);
                nint hit = GetAncestor(WindowFromPoint(p), 2);
                if (hit != window)
                {
                    GetWindowThreadProcessId(hit, out var pid);
                    Console.WriteLine($"COVER hit={ClassOf(hit)} dimmer={pid == app.Id} editor={hit == a} a={Frame(a)} b={Frame(b)}");
                    throw new InvalidOperationException("Fixture covered.");
                }
                Forms.Cursor.Position = new System.Drawing.Point(p.X, p.Y);
                // Set up the pointer before sending anything. A delayed cursor
                // move on the hosted desktop must not turn into a stray notch.
                var move = Stopwatch.StartNew();
                Await(() => GetCursorPos(out var actual) && actual.X == p.X && actual.Y == p.Y &&
                    GetAncestor(WindowFromPoint(actual), 2) == window, "Pointer did not reach the fixture", 500);
                Console.WriteLine($"POINTER editor={window == a} settle={move.Elapsed.TotalMilliseconds:F2} ms");
            }
            static LivePacket Key(int vk, bool up = false) => new()
                { Type = 1, VirtualKey = (ushort)vk, KeyFlags = up ? 2u : 0u };
            void Wheel(nint window, int steps)
            {
                Poll();
                if (!GetCursorPos(out var p)) throw new InvalidOperationException("Pointer unavailable");
                nint hit = GetAncestor(WindowFromPoint(p), 2);
                if (hit != window)
                    throw new InvalidOperationException($"Wheel would miss the fixture. Editor={window == a} " +
                        $"hit={ClassOf(hit)} at ({p.X},{p.Y}) target={Frame(window)}");
                var (first, second) = WheelModifiers;
                send([Key(first), Key(second), new LivePacket { MouseFlags = 0x0800, WheelDelta = steps * 120 },
                    Key(second, true), Key(first, true)]);
            }
            bool Protected(nint h)
            {
                GetWindowThreadProcessId(h, out var pid);
                if (pid != app.Id || ClassOf(h) != "WindowDimmer.Shade") return false;
                if (!GetWindowDisplayAffinity(h, out var mode) || mode != ExcludeFromCapture)
                    throw new InvalidOperationException("Lost capture protection during concurrent input.");
                return true;
            }
            bool Boost(nint window, nint h, int level) =>
                IsWindowVisible(h) && GetWindow(window, Prev) == h &&
                GetWindowRect(h, out var bounds) && bounds == Frame(window) &&
                IsWindowVisible(FindWindowEx(h, 0, "Magnifier", null)) &&
                GetLayeredWindowAttributes(h, out _, out var alpha, out var flags) &&
                (flags & 2) != 0 && alpha == ((level - 100) * 255 + 50) / 100;
            nint Setup(nint window, int level)
            {
                PointAt(window);
                Wheel(window, (level - 100) / 5);
                nint h = 0;
                Await(() => IsWindowVisible(h = GetWindow(window, Prev)) && Protected(h) && Boost(window, h, level),
                    $"Initial {level}% layer");
                return h;
            }

            nint primary = 0, secondary = 0;
            void Measure(string phase, bool wheel, bool restore, bool unicode = false)
            {
                const int steps = 40, period = 200;
                field.Clear();
                var expected = new StringBuilder();
                var random = new Random(819);
                string alphabet = unicode ? "한글입력창밝기화면전환테스트" : "abcdefghijklmnopqrstuvwxyz0123456789";
                var pending = new Queue<long>();
                List<double> text = [], changes = [], hides = [], shows = [];
                bool extra = false;
                void Updated(object? sender, EventArgs e)
                {
                    if (pending.TryDequeue(out long sent)) text.Add(Stopwatch.GetElapsedTime(sent).TotalMilliseconds);
                    else extra = true;
                }
                field.TextChanged += Updated;
                int sentCount = 0;
                try
                {
                    for (int i = 0; i < steps; i++)
                    {
                        Poll();
                        bool minimize = i % 2 == 0;
                        int level = minimize ? 125 : 120;
                        var step = Stopwatch.StartNew();
                        // SW_SHOWMINNOACTIVE and SW_SHOWNOACTIVATE. Never
                        // reactivate the editor to cover up a focus transition.
                        if (restore) RequestShow(b, minimize ? 7 : 4);
                        long requested = Stopwatch.GetTimestamp();
                        if (wheel) Wheel(a, minimize ? 1 : -1);
                        bool changed = !wheel, moved = !restore;
                        int nextCharacter = 0;
                        do
                        {
                            Poll();
                            // The editor keeps receiving input at 10 characters/s
                            // even if an overlay is still waiting for an event.
                            if (step.ElapsedMilliseconds >= nextCharacter)
                            {
                                char c = alphabet[random.Next(alphabet.Length)];
                                int vk = char.ToUpperInvariant(c);
                                pending.Enqueue(Stopwatch.GetTimestamp());
                                // KEYEVENTF_UNICODE delivers precomposed syllables to the
                                // isolated editor. This does not exercise IME composition.
                                if (unicode) send([new() { Type = 1, Scan = c, KeyFlags = 4 },
                                    new() { Type = 1, Scan = c, KeyFlags = 6 }]);
                                else send([Key(vk), Key(vk, true)]);
                                expected.Append(c);
                                sentCount++;
                                nextCharacter += 100;
                            }
                            if (wheel)
                            {
                                if (!Protected(primary) || !Protected(secondary))
                                    throw new InvalidOperationException("A fixture lost its original layer.");
                                bool applied = Boost(a, primary, level);
                                bool otherReady = restore && minimize
                                    ? IsIconic(b) && !IsWindowVisible(secondary)
                                    : !IsIconic(b) && Boost(b, secondary, 125);
                                if (changed && !applied || moved && !otherReady)
                                    throw new InvalidOperationException($"Unstable level or visibility in {phase} step {i}.");
                                if (!changed && applied)
                                {
                                    changes.Add(Stopwatch.GetElapsedTime(requested).TotalMilliseconds);
                                    changed = true;
                                }
                                if (!moved && otherReady)
                                {
                                    (minimize ? hides : shows).Add(step.Elapsed.TotalMilliseconds);
                                    moved = true;
                                }
                            }
                            if (step.ElapsedMilliseconds >= 3000)
                                throw new TimeoutException($"{phase} step {i}, wheel={changed} background={moved}");
                            // Avoid measuring an idle sleep as input latency.
                            if (pending.Count != 0 || !changed || !moved) Thread.Yield();
                            else Thread.Sleep(1);
                        } while (step.ElapsedMilliseconds < period || !changed || !moved);
                    }
                    Await(() => pending.Count == 0, $"{phase} missing characters");
                    Poll();
                    Check(!extra && text.Count == sentCount && field.Text == expected.ToString(),
                        $"{phase} {sentCount} characters in order, no focus loss");
                }
                finally
                {
                    field.TextChanged -= Updated;
                    Console.WriteLine($"INPUT {phase} sent={sentCount} received={text.Count} pending={pending.Count} unexpected={extra}");
                    if (unicode && text.Count > 1)
                    {
                        // Record positions before Report sorts the observations.
                        double peak = 0;
                        foreach (double ms in text) peak = Math.Max(ms, peak);
                        Console.WriteLine($"SYLLABLE {phase} first={text[0]:F2}ms slowest={peak:F2}ms index={text.IndexOf(peak) + 1}");
                        Report(phase + " after first character", text.GetRange(1, text.Count - 1));
                    }
                    if (text.Count > 0) Report(phase + " character to TextChanged", text);
                    if (changes.Count > 0) Report(phase + " wheel to native level", changes);
                    if (hides.Count > 0) Report(phase + " minimize without activation", hides);
                    if (shows.Count > 0) Report(phase + " restore without activation", shows);
                }
            }

            void Burst()
            {
                field.Clear();
                var expected = new StringBuilder();
                List<double> tail = [];
                int current = 120;
                for (int repeat = 0; repeat < 4; repeat++)
                {
                    foreach (int level in new[] { 140, 105, 145, 110, 120 })
                    {
                        int step = Math.Sign(level - current);
                        long sent = 0;
                        while (current != level)
                        {
                            sent = Stopwatch.GetTimestamp();
                            Wheel(a, step);
                            current += step * 5;
                            char c = (char)('a' + expected.Length % 26);
                            int vk = char.ToUpperInvariant(c);
                            send([Key(vk), Key(vk, true)]);
                            expected.Append(c);
                            if (current != level) Thread.Sleep(12);
                        }
                        Await(() => Boost(a, primary, level), $"burst to {level}%");
                        tail.Add(Stopwatch.GetElapsedTime(sent).TotalMilliseconds);
                        Await(() => field.TextLength >= expected.Length, "missing burst input");
                        if (field.Text != expected.ToString() || !Protected(primary) ||
                            !Protected(secondary) || !Boost(b, secondary, 125))
                            throw new InvalidOperationException("Burst changed text or the wrong window");
                    }
                }
                Report("burst final notch to native level", tail);
                Check(expected.Length == 112, "112 burst notches, exact text and all 20 endpoints");
            }

            OriginalSources();
            Measure("typing", false, false);
            Measure("Hangul without layers", false, false, unicode: true);
            secondary = Setup(b, 125);
            primary = Setup(a, 120);
            Check(primary != secondary, "independent protected layers");
            Measure("wheel", true, false);
            Measure("wheel and restore", true, true);
            Measure("Hangul during restore", true, true, unicode: true);
            Measure("Hangul repeat during restore", true, true, unicode: true);
            Burst();
            Check(Protected(primary) && Protected(secondary) && Boost(a, primary, 120) && Boost(b, secondary, 125),
                "both initial levels and capture exclusions survive nonactivating restores");
            OriginalSources();
            var ui = GetWindowThreadProcessId(primary, out _);
            PointAt(a);
            var (firstKey, secondKey) = WheelModifiers;
            send([Key(firstKey), Key(secondKey), new LivePacket { MouseFlags = 0x0020 },
                new LivePacket { MouseFlags = 0x0040 }, Key(secondKey, true), Key(firstKey, true)]);
            Await(() => !IsWindowVisible(primary) && Protected(secondary) && Boost(b, secondary, 125),
                "Editor back at 100% while second remains at 125%");
            PointAt(b);
            Wheel(b, -5);
            Await(() => !IsWindowVisible(primary) && !IsWindowVisible(secondary), "Both windows back at 100%");
            bool visible = false;
            Check(EnumThreadWindows(ui, (h, _) =>
            {
                if (IsWindowVisible(h) && ClassOf(h) == "WindowDimmer.Shade") visible = true;
                return true;
            }, 0) && !visible, "no visible replacement layer remains at 100%");
            OriginalSources();
            Poll();
        }
        finally
        {
            if (hook != 0) UnhookWinEvent(hook);
            GC.KeepAlive(onForeground);
            if (other.Alive) PostMessage(other.Hwnd, 0x10, 0, 0);
            WaitForTestApp(host);
        }
    }
}
