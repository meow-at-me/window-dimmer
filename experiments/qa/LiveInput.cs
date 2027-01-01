using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Forms = System.Windows.Forms;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    // The packaged application and this isolated CI fixture are both x64.
    // INPUT starts with a DWORD, padding, then a KEYBDINPUT / MOUSEINPUT union.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct LivePacket
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort VirtualKey;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint KeyFlags;
        [FieldOffset(16)] public int WheelDelta;
        [FieldOffset(20)] public uint MouseFlags;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, [In] LivePacket[] input, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowEx(nint parent, nint after, string name, string? caption);
    [DllImport("user32.dll")]
    private static extern bool EnumThreadWindows(uint thread, EnumProc callback, nint data);
    [DllImport("user32.dll")]
    private static extern int GetKeyboardLayoutList(int size, [Out] nint[]? layouts);
    [DllImport("user32.dll")]
    private static extern nint GetKeyboardLayout(uint thread);

    private sealed class InputEditor : Forms.Form
    {
        public bool EnteredMenu { get; private set; }

        protected override void WndProc(ref Forms.Message m)
        {
            if (m.Msg == 0x211) EnteredMenu = true;
            if (m.Msg is 0x112 or 0x211 or 0x212)
                Console.WriteLine($"EDITOR message=0x{m.Msg:X} command=0x{m.WParam:X}");
            base.WndProc(ref m);
        }
    }

    private static readonly string Chord = Environment.GetEnvironmentVariable("DIMMER_CHORD") ?? "shift-alt";
    private static (int First, int Second) WheelModifiers => Chord switch
    {
        "alt-shift" => (0x12, 0x10),
        "default" or "unbound-ctrl" => (0x11, 0x10),
        "shift-ctrl" => (0x10, 0x11),
        _ => (0x10, 0x12)
    };

    private static void LiveInput()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("DIMMER_RUNNER") != "github-hosted" ||
            !Environment.Is64BitProcess || !Environment.UserInteractive)
            throw new InvalidOperationException("Live input requires an interactive GitHub-hosted Windows x64 VM.");

        const string instance = @"Local\WindowDimmer.Open.v1";
        static bool Running()
        {
            if (!EventWaitHandle.TryOpenExisting(instance, out var handle)) return false;
            handle.Dispose();
            return true;
        }
        if (Running()) throw new InvalidOperationException("Expected a clean desktop without a running instance.");

        bool unbound = Chord is "unbound" or "unbound-ctrl";
        if (Chord == "default")
            Check(Settings.Load().Wheel == Mods.CtrlShift, "fresh profile uses Ctrl + Shift");
        else
        {
            var settings = new Settings { Wheel = unbound ? Mods.None : Chord == "shift-ctrl" ? Mods.CtrlShift : Mods.AltShift };
            Check(settings.Save(), $"isolated settings for {Chord}");
        }
        using var editor = new InputEditor { Text = "Dimmer input fixture", Width = 640, Height = 360,
            StartPosition = Forms.FormStartPosition.CenterScreen, TopMost = true };
        using var field = new Forms.TextBox { Multiline = true, Dock = Forms.DockStyle.Fill };
        editor.Controls.Add(field);
        editor.Show();
        editor.Activate();
        field.Focus();
        Forms.Application.DoEvents();
        bool lost = false;
        int leaked = 0;
        field.LostFocus += (_, _) => lost = true;
        editor.Deactivate += (_, _) => lost = true;
        int plainWheel = 0;
        field.MouseWheel += (_, _) => { if (unbound) plainWheel++; else leaked++; };
        field.MouseDown += (_, e) => { if (e.Button == Forms.MouseButtons.Middle) leaked++; };
        field.MouseUp += (_, e) => { if (e.Button == Forms.MouseButtons.Middle) leaked++; };
        field.KeyDown += (_, e) =>
        {
            if (e.KeyCode is Forms.Keys.PageUp or Forms.Keys.PageDown or Forms.Keys.Home) leaked++;
        };
        void Guard()
        {
            if (lost || !field.Focused || GetForegroundWindow() != editor.Handle)
                throw new InvalidOperationException("Input fixture lost focus. Stopping immediately.");
        }
        Guard();
        // Inventory the disposable editor thread without changing its language.
        // Unicode packets alone are never evidence of a working Korean IME.
        var layouts = new nint[GetKeyboardLayoutList(0, null)];
        int loaded = GetKeyboardLayoutList(layouts.Length, layouts);
        bool korean = Array.Exists(layouts, layout => (layout & 0xffff) == 0x0412);
        Console.WriteLine($"KOREAN-LAYOUT enumerated={loaded} loaded={korean} " +
            $"active={(GetKeyboardLayout(0) & 0xffff) == 0x0412} composition=UNVERIFIED");
        var point = field.PointToScreen(new System.Drawing.Point(32, 32));
        if (WindowFromPoint(new Point(point.X, point.Y)) != field.Handle)
            throw new InvalidOperationException("The fixture is covered.");
        Forms.Cursor.Position = point;

        var path = Path.GetFullPath(Path.Combine("artifacts", "release", "WindowDimmer.exe"));
        using var app = Process.Start(new ProcessStartInfo(path, "--background") { UseShellExecute = false })
            ?? throw new InvalidOperationException("Could not start the release executable.");
        long heartbeat = Stopwatch.GetTimestamp();
        string checkpoint = "startup";
        using var timeoutGuard = new System.Threading.Timer(_ =>
        {
            if (Stopwatch.GetElapsedTime(Interlocked.Read(ref heartbeat)).TotalSeconds < 12) return;
            Console.Error.WriteLine($"STALLED {Chord} at {Volatile.Read(ref checkpoint)}");
            if (!app.HasExited) app.Kill();
            Environment.Exit(71);
        }, null, 2000, 1000);
        try
        {
            void Tick()
            {
                Interlocked.Exchange(ref heartbeat, Stopwatch.GetTimestamp());
                checkpoint = "editor message pump";
                Forms.Application.DoEvents();
                checkpoint = "foreground check";
                Guard();
                if (app.HasExited) throw new InvalidOperationException("Release process exited.");
                if (editor.EnteredMenu) throw new InvalidOperationException("The editor entered a menu loop.");
                if (leaked != 0) throw new InvalidOperationException("A reserved shortcut reached the editor.");
            }
            void Until(Func<bool> done, string phase, int timeout = 3000)
            {
                long start = Stopwatch.GetTimestamp();
                while (true)
                {
                    Tick();
                    if (done()) return;
                    if (Stopwatch.GetElapsedTime(start).TotalMilliseconds > timeout) throw new TimeoutException(phase);
                    Thread.Sleep(1);
                }
            }
            static LivePacket Key(int value, bool up = false) => new()
            {
                Type = 1, VirtualKey = (ushort)value,
                KeyFlags = (up ? 2u : 0u) | (value is 0x21 or 0x22 or 0x24 ? 1u : 0u)
            };
            void Send(params LivePacket[] batch)
            {
                Tick();
                Guard();
                checkpoint = "SendInput";
                if (SendInput((uint)batch.Length, batch, Marshal.SizeOf<LivePacket>()) != batch.Length)
                    throw new InvalidOperationException($"Incomplete input batch ({Marshal.GetLastWin32Error()}).");
                Guard();
            }
            var expected = new StringBuilder();
            var random = new Random(7301);
            const string chars = "abcdefghijklmnopqrstuvwxyz0123456789";
            void Type(int count)
            {
                for (int i = 0; i < count; i++)
                {
                    char c = chars[random.Next(chars.Length)];
                    int vk = char.ToUpperInvariant(c);
                    Send(Key(vk), Key(vk, true));
                    expected.Append(c);
                }
            }
            void VerifyText()
            {
                Until(() => field.TextLength >= expected.Length, "Missing editor characters");
                if (field.Text != expected.ToString())
                    throw new InvalidOperationException($"Incorrect editor text or order after {expected.Length} characters.");
            }

            // Discover the UI thread from a layer adjacent to our editor. Inspect
            // only windows belonging to the specific process started above.
            uint ui = 0;
            bool AtLevel(int level, int expectedIndicators = 1)
            {
                var adjacent = GetWindow(editor.Handle, Prev);
                if (ui == 0)
                {
                    uint thread = GetWindowThreadProcessId(adjacent, out var pid);
                    if (thread == 0 || pid != app.Id) return false;
                    ui = thread;
                }
                var windows = new List<nint>();
                if (!EnumThreadWindows(ui, (h, _) => { windows.Add(h); return true; }, 0)) return false;
                int layers = 0, indicators = 0;
                foreach (var h in windows)
                {
                    GetWindowThreadProcessId(h, out var pid);
                    if (pid != app.Id || !IsWindowVisible(h) || (ExStyle(h) & 0x80000) == 0) continue;
                    if (!GetWindowDisplayAffinity(h, out uint affinity) || affinity != ExcludeFromCapture)
                        throw new InvalidOperationException($"Unprotected visible layer or indicator at {level}%.");
                    if ((ExStyle(h) & (ExNoActivate | 0x20)) != (ExNoActivate | 0x20))
                        throw new InvalidOperationException("An overlay can intercept input.");
                    if (ClassOf(h) != "WindowDimmer.Shade") { indicators++; continue; }
                    layers++;
                    if (level == 100 || h != adjacent || !GetWindowRect(h, out var bounds) ||
                        bounds != Frame(editor.Handle)) return false;
                    int opacity = (Math.Abs(level - 100) * 255 + 50) / 100;
                    if (!GetLayeredWindowAttributes(h, out _, out var alpha, out var flags) ||
                        (flags & 2) == 0 || alpha != opacity) return false;
                    // Equal alpha at 95% and 105% must not mask a wrong direction.
                    var magnifier = FindWindowEx(h, 0, "Magnifier", null);
                    if ((level > 100) != (magnifier != 0 && IsWindowVisible(magnifier))) return false;
                }
                return layers == (level == 100 ? 0 : 1) && indicators == expectedIndicators;
            }

            // The singleton event is created before App.Configure() registers
            // shortcuts. A hidden, protected magnifier is prepared on idle after
            // registration. Detect it from the outside without claiming a key.
            bool Prepared()
            {
                if (!Running()) return false;
                bool prepared = false;
                EnumWindows((h, _) =>
                {
                    GetWindowThreadProcessId(h, out var pid);
                    if (pid != app.Id || ClassOf(h) != "WindowDimmer.Shade" ||
                        FindWindowEx(h, 0, "Magnifier", null) == 0 ||
                        !GetWindowDisplayAffinity(h, out var affinity) || affinity != ExcludeFromCapture)
                        return true;
                    prepared = true;
                    return false;
                }, 0);
                return prepared;
            }
            Type(36);
            Until(Prepared, "Waiting for background registration and protected layer", 20000);
            Check(true, "registered background instance ready");
            VerifyText();
            if (Environment.GetEnvironmentVariable("DIMMER_LOAD_KEYS") == "true")
            {
                LoadingKeys(app, editor, field, Tick, Send);
                return;
            }
            const int ctrl = 0x11, alt = 0x12;
            var (first, second) = WheelModifiers;
            const int pageUp = 0x21, pageDown = 0x22, home = 0x24;
            void Step(int key, int level)
            {
                Console.WriteLine($"LIVE shortcut {key} to {level}%");
                // Each chord is self-contained in a single call, including key-up.
                if (key is 120 or -120)
                {
                    Guard();
                    if (!GetCursorPos(out var cursor) || WindowFromPoint(cursor) != field.Handle)
                        throw new InvalidOperationException("Wheel would miss the editor.");
                    Send(Key(first), Key(second), new LivePacket { MouseFlags = 0x0800, WheelDelta = key },
                        Key(second, true), Key(first, true));
                    Console.WriteLine($"LIVE sent {Chord} wheel");
                }
                else Send(Key(ctrl), Key(alt), Key(key), Key(key, true), Key(alt, true), Key(ctrl, true));
                Type(60);
                string phase = $"{(key is 120 or -120 ? Chord + " wheel" : "Ctrl+Alt+" + (Forms.Keys)key)} to {level}%";
                if (unbound && key is 120 or -120)
                {
                    VerifyText();
                    Check(plainWheel == 1 && AtLevel(100, 0), "unbound wheel reached editor without changing level or showing an indicator");
                    return;
                }
                Until(() => AtLevel(level), phase);
                VerifyText();
                Check(AtLevel(level), phase + " with protected indicator and exact text");
            }
            Step(pageDown, 95);
            Step(pageUp, 100);
            for (int level = 105; level <= 125; level += 5) Step(pageUp, level);
            Step(pageDown, 120);
            Step(home, 100);
            if (unbound) Until(() => AtLevel(100, 0), "Home indicator dismissed");
            Step(-120, 95);
            if (unbound) return;
            Step(120, 100);
            for (int level = 105; level <= 125; level += 5) Step(120, level);
            Step(-120, 120);
            Step(home, 100);
            Tick();
            VerifyText();
            Check(!lost && leaked == 0, $"Release EXE retained focus and {expected.Length} ordered letters/digits");
            ConcurrentInput(app, editor, field, Tick, Send);
        }
        finally
        {
            if (!app.HasExited) app.Kill();
            if (!app.WaitForExit(5000)) throw new TimeoutException("Release fixture cleanup");
        }
    }
}
