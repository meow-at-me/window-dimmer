using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using Forms = System.Windows.Forms;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct DragInput
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public int X;
        [FieldOffset(12)] public int Y;
        [FieldOffset(16)] public int Delta;
        [FieldOffset(20)] public uint Mouse;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(12)] public uint Flags;
    }

    [DllImport("user32.dll", EntryPoint = "SendInput", SetLastError = true)]
    private static extern uint DragSend(uint count, [In] DragInput[] batch, int size);
    [DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint DragChild(nint hwnd, nint previous, string name, string? caption);

    // Run as --panel-drag in a clean packaged-app job. No DOM access,
    // simulated value setters, images or input from other applications.
    private static int PanelDrag()
    {
        static int Unverified(string reason) { Console.WriteLine("PANEL UNVERIFIED " + reason); return 77; }
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("DIMMER_RUNNER") != "github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS") != "Windows" ||
            !OperatingSystem.IsWindows() || !Environment.Is64BitProcess || !Environment.UserInteractive)
            return Unverified("Requires an interactive GitHub-hosted Windows x64 runner");
        if (EventWaitHandle.TryOpenExisting(@"Local\WindowDimmer.Open.v1", out var existing))
        {
            existing.Dispose();
            return Unverified("Instance already running");
        }
        string exe = Path.GetFullPath(Path.Combine("artifacts", "release", "WindowDimmer.exe"));
        if (!File.Exists(exe) || Settings.Load().Wheel != Mods.CtrlShift)
            return Unverified("Requires packaged release and default Ctrl+Shift wheel");
        using var self = Process.GetCurrentProcess();
        string caption = $"Panel drag {self.Id} {Guid.NewGuid():N}";
        string identity = self.ProcessName + " — " + caption;
        var work = Monitor(MonitorFromPoint(new Point(0, 0), 2)).Work;
        using var form = new Forms.Form
        {
            Text = caption, TopMost = true, StartPosition = Forms.FormStartPosition.Manual,
            Bounds = new System.Drawing.Rectangle(work.Left + 20, work.Top + 30, 300, 200)
        };
        form.Show();
        form.Activate();
        Forms.Application.DoEvents();
        nint fixture = form.Handle, panel = 0;
        if (GetForegroundWindow() != fixture) return Unverified("No fixture foreground");
        using var app = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })
            ?? throw new InvalidOperationException("Package launch failed");
        bool lost = false, sent = false;
        nint hook = 0;
        EventProc focus = (_, _, h, _, _, _, _) => { if (h != panel && GetAncestor(h, 2) != panel) lost = true; };
        AutomationElement? slider = null, reset = null;
        var changes = new ConcurrentQueue<double>();
        AutomationPropertyChangedEventHandler changed = (_, e) => { if (e.NewValue is double v) changes.Enqueue(v); };
        bool listening = false;
        try
        {
            static bool Owned(nint h, int id, string title)
            {
                GetWindowThreadProcessId(h, out uint pid);
                if (pid != id || !IsWindowVisible(h) || IsIconic(h)) return false;
                var text = new StringBuilder(128);
                GetWindowText(h, text, text.Capacity);
                return text.ToString() == title;
            }
            var wait = Stopwatch.StartNew();
            while (wait.ElapsedMilliseconds < 25000 && !app.HasExited)
            {
                Forms.Application.DoEvents();
                if (panel == 0) EnumWindows((h, _) =>
                {
                    if (Owned(h, app.Id, "Window Dimmer") && Frame(h).Width > 100) panel = h;
                    return panel == 0;
                }, 0);
                if (panel != 0 && Owned(panel, app.Id, "Window Dimmer"))
                {
                    try
                    {
                        var document = AutomationElement.FromHandle(panel).FindFirst(TreeScope.Descendants,
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
                        AutomationElement? Find(ControlType type, string name) => document?.FindFirst(TreeScope.Descendants,
                            new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, type),
                                new PropertyCondition(AutomationElement.NameProperty, name)));
                        slider = Find(ControlType.Slider, identity);
                        reset = Find(ControlType.Button, "Reset " + identity);
                        if (slider != null && reset != null && slider.Current.IsEnabled && !slider.Current.IsOffscreen) break;
                    }
                    catch (Exception e) when (e is COMException or ElementNotAvailableException) { }
                }
                Thread.Sleep(50);
            }
            if (app.HasExited) throw new InvalidOperationException("Package exited during startup");
            if (slider == null || reset == null || !slider.Current.IsEnabled || slider.Current.IsOffscreen ||
                !slider.TryGetCurrentPattern(RangeValuePattern.Pattern, out object raw) ||
                raw is not RangeValuePattern range || range.Current.Minimum != 10 || range.Current.Maximum != 150)
                return Unverified("WebView2 fixture slider or range provider missing");
            if (GetForegroundWindow() != fixture || !Owned(panel, app.Id, "Window Dimmer") ||
                !SetForegroundWindow(panel))
                return Unverified("Could not transfer foreground from fixture to test panel");
            wait.Restart();
            while (GetForegroundWindow() == fixture && wait.ElapsedMilliseconds < 1000)
            {
                Forms.Application.DoEvents();
                Thread.Sleep(5);
            }
            if (GetForegroundWindow() != panel) return Unverified("Test panel did not take foreground");
            hook = SetWinEventHook(3, 3, 0, focus, 0, 0, 0);
            if (hook == 0) return Unverified("Foreground observer unavailable");
            Automation.AddAutomationPropertyChangedEventHandler(slider, TreeScope.Element, changed, RangeValuePattern.ValueProperty);
            listening = true;
            void Guard(bool beforeInput = true)
            {
                Forms.Application.DoEvents();
                if (lost || app.HasExited || GetForegroundWindow() != panel || !Owned(panel, app.Id, "Window Dimmer") ||
                    !Owned(fixture, self.Id, caption) || beforeInput && (!slider.Current.IsEnabled || slider.Current.IsOffscreen ||
                    slider.Current.Name != identity || reset.Current.Name != "Reset " + identity))
                    throw new InvalidOperationException("Panel, slider or fixture lost identity or focus");
            }
            int NativeLevel()
            {
                var visible = new List<nint>();
                if (!EnumWindows((h, _) =>
                {
                    GetWindowThreadProcessId(h, out var pid);
                    if (pid == app.Id && h != panel && IsWindowVisible(h) &&
                        ((ExStyle(h) & 0x80000) != 0 || ClassOf(h) == "WindowDimmer.Shade")) visible.Add(h);
                    return true;
                }, 0)) throw new InvalidOperationException("Layer enumeration failed");
                if (!GetWindowDisplayAffinity(fixture, out uint original) || original != 0)
                    throw new InvalidOperationException("Source capture affinity changed");
                int value = 100;
                foreach (nint h in visible)
                {
                    if (!IsWindowVisible(h)) continue;
                    const int passiveLayer = ExNoActivate | 0x20 | 0x80000;
                    if ((!GetWindowDisplayAffinity(h, out var affinity) || affinity != ExcludeFromCapture ||
                        (ExStyle(h) & passiveLayer) != passiveLayer) && IsWindowVisible(h))
                        throw new InvalidOperationException("Visible overlay lost exclusion or click-through");
                    if (ClassOf(h) != "WindowDimmer.Shade") continue;
                    if (value != 100 || GetWindow(fixture, Prev) != h || !GetWindowRect(h, out var bounds) ||
                        bounds != Frame(fixture) || !GetLayeredWindowAttributes(h, out _, out var alpha, out var flags) ||
                        (flags & 2) == 0) return -1;
                    int delta = (alpha * 100 + 127) / 255;
                    if (delta == 0 || (delta * 255 + 50) / 100 != alpha) return -1;
                    value += IsWindowVisible(DragChild(h, 0, "Magnifier", null)) ? delta : -delta;
                }
                return value;
            }
            static Point Center(System.Windows.Rect r) => new((int)(r.Left + r.Width / 2), (int)(r.Top + r.Height / 2));
            static DragInput Key(int key, bool up = false) => new()
            {
                Type = 1, Key = (ushort)key, Flags = (up ? 2u : 0) | (key is 0x25 or 0x27 ? 1u : 0)
            };
            int reversals = 0;
            void Step(string action, int from, int to, int moves = 0)
            {
                Guard();
                bool wheel = action == "wheel", click = action == "reset", arrow = action == "arrow";
                if (range.Current.Value != from || NativeLevel() != from || ((wheel || arrow) && !slider.Current.HasKeyboardFocus))
                    throw new InvalidOperationException($"Unexpected starting level or slider focus before {action} from {from}");
                var button = reset.Current.BoundingRectangle;
                var thumb = slider.Current.BoundingRectangle;
                var source = Frame(fixture);
                var origin = wheel ? new Point(source.Left + 50, source.Top + 75) : Center(click ? button : thumb);
                bool Hit(Point p) => GetAncestor(WindowFromPoint(p), 2) == (wheel ? fixture : panel);
                if (!Hit(origin)) throw new NotSupportedException("Wrong hit at input origin");
                Forms.Cursor.Position = new System.Drawing.Point(origin.X, origin.Y);
                var batch = new List<DragInput>();
                if (wheel)
                    batch.AddRange([Key(17), Key(16), new() { Mouse = 0x800, Delta = -120 }, Key(16, true), Key(17, true)]);
                else if (arrow)
                {
                    int key = to > from ? 0x27 : 0x25;
                    batch.AddRange([Key(key), Key(key, true)]);
                }
                else
                {
                    batch.Add(new() { Mouse = 2 });
                    if (!click)
                    {
                        // Radix exposes just the thumb to UIA. The row uses a 20px
                        // inset and the reset button ends at the track's right edge.
                        double scale = GetDpiForWindow(panel) / 96d;
                        double left = Frame(panel).Left + 20 * scale;
                        double X(int level) => left + (button.Right - left) * (level - 10) / 140;
                        if (moves <= 0 || thumb.Width > 24 * scale || Math.Abs(X(from) - origin.X) > 9 * scale)
                            throw new NotSupportedException("Slider geometry unavailable");
                        var desk = Forms.SystemInformation.VirtualScreen;
                        for (int i = 1; i <= moves; i++)
                        {
                            var p = new Point((int)Math.Round(origin.X + (X(to) - origin.X) * i / moves), origin.Y);
                            if (!Hit(p)) throw new NotSupportedException("Panel track covered");
                            batch.Add(new() { Mouse = 0xe001, // move, absolute virtual desktop, no coalescing
                                X = (int)((p.X - desk.Left + .5) * 65536 / desk.Width),
                                Y = (int)((p.Y - desk.Top + .5) * 65536 / desk.Height) });
                        }
                    }
                    batch.Add(new() { Mouse = 4 });
                }
                Guard();
                if (!GetCursorPos(out var cursor) || cursor != origin || !Hit(origin) ||
                    ((wheel || arrow) && !slider.Current.HasKeyboardFocus))
                    throw new NotSupportedException("Unable to verify exact pointer or focused slider");
                if (!wheel)
                {
                    var hit = AutomationElement.FromPoint(new System.Windows.Point(origin.X, origin.Y));
                    var control = click ? reset : slider;
                    // The percentage text can be a child of the Reset button.
                    if (!Automation.Compare(control, hit) &&
                        !Automation.Compare(control, TreeWalker.RawViewWalker.GetParent(hit)))
                        throw new NotSupportedException("Wrong WebView control under pointer");
                }
                foreach (int vk in new[] { 1, 2, 4, 16, 17, 18, 91, 92 })
                    if (GetAsyncKeyState(vk) < 0) throw new NotSupportedException("Button or modifier already pressed");
                var inputs = batch.ToArray();
                changes.Clear();
                if (GetForegroundWindow() != panel || !Hit(origin)) throw new InvalidOperationException("Input destination changed");
                // A drag or chord is one complete Windows input batch, including
                // release. No button stays down while an automation call blocks.
                var timer = Stopwatch.StartNew();
                uint accepted = DragSend((uint)inputs.Length, inputs, Marshal.SizeOf<DragInput>());
                if (accepted == 0) throw new NotSupportedException("OS input injection unavailable");
                if (accepted != inputs.Length)
                    throw new InvalidOperationException("Incomplete input batch");
                sent = true;
                double nativeAt = -1, uiAt = -1, lastEvent = from;
                int events = 0, samples = 0;
                bool reverted = false;
                int native = from;
                double ui = from;
                while (timer.ElapsedMilliseconds < 3000)
                {
                    Guard(false);
                    native = NativeLevel();
                    if (native == to && nativeAt < 0) nativeAt = timer.Elapsed.TotalMilliseconds;
                    ui = range.Current.Value;
                    if (ui == to && uiAt < 0) uiAt = timer.Elapsed.TotalMilliseconds;
                    while (changes.TryDequeue(out double v))
                    {
                        if ((v - lastEvent) * (to - from) < 0) reverted = true;
                        lastEvent = v;
                        events++;
                    }
                    if ((nativeAt >= 0 && native != to) || (uiAt >= 0 && ui != to)) reverted = true;
                    if (nativeAt >= 0 && uiAt >= 0 && ++samples >= 8 &&
                        timer.Elapsed.TotalMilliseconds - Math.Max(uiAt, nativeAt) >= 500) break;
                    Thread.Sleep(3);
                }
                Console.WriteLine($"PANEL {action} {from}->{to} moves={moves} native={native}@{nativeAt:F2}ms " +
                    $"ui={ui}@{uiAt:F2}ms events={events} stable-samples={samples} reverted={reverted} focused={slider.Current.HasKeyboardFocus}");
                if (reverted) reversals++;
                if (native != to || ui != to || samples < 8 ||
                    timer.Elapsed.TotalMilliseconds - Math.Max(uiAt, nativeAt) < 500 ||
                    (!click && !slider.Current.HasKeyboardFocus))
                    throw new InvalidOperationException("Panel and native level did not stay synchronized");
            }
            Step("first", 100, 125, 5);
            Step("drag", 125, 50, 15);
            Step("cross", 50, 125, 15);
            Step("rapid", 125, 50, 48);
            Step("rapid", 50, 125, 48);
            Step("reset", 125, 100);
            Step("drag", 100, 125, 5);
            Step("arrow", 125, 120);
            Step("arrow", 120, 125);
            // A host update must reach the row while the thumb still has focus.
            // Clicking Reset first would blur the thumb and mask stale drag state.
            Step("wheel", 125, 120);
            Step("reset", 120, 100);
            Guard();
            Check(reversals == 0, $"packaged WebView2 slider, layer, focus and reset, reversals={reversals}");
            return 0;
        }
        catch (Exception e) when (!sent && e is NotSupportedException or COMException or ElementNotAvailableException)
        {
            return Unverified(e.Message);
        }
        finally
        {
            if (hook != 0) UnhookWinEvent(hook);
            GC.KeepAlive(focus);
            try
            {
                if (listening) Automation.RemoveAutomationPropertyChangedEventHandler(slider!, changed);
            }
            finally
            {
                if (!app.HasExited) app.Kill();
                app.WaitForExit(5000);
            }
        }
    }
}
