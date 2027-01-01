using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using Bitmap = System.Drawing.Bitmap;
using Forms = System.Windows.Forms;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    private static void IndicatorTrial()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("DIMMER_RUNNER") != "github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS") != "Windows")
            throw new InvalidOperationException("Requires an isolated hosted Windows runner");

        IndicatorPixels();
        using var editor = new Forms.Form { Text = "Indicator fixture", Width = 520, Height = 320,
            StartPosition = Forms.FormStartPosition.CenterScreen, TopMost = true };
        using var field = new Forms.TextBox { Text = "Test selection", Multiline = true, Dock = Forms.DockStyle.Fill };
        editor.Controls.Add(field);
        editor.Show();
        editor.Activate();
        field.Focus();
        field.Select(5, 9);
        Pump();
        int lost = 0, shown = 0, hidden = 0;
        field.LostFocus += (_, _) => lost++;
        editor.Deactivate += (_, _) => lost++;
        var target = new Target(editor.Handle, (uint)Environment.ProcessId, GetWindowThreadProcessId(editor.Handle, out _));
        var popup = new LevelPopup();
        nint hwnd = popup.Handle;
        void Verify(bool visible)
        {
            if (lost != 0 || !field.Focused || field.SelectionStart != 5 || field.SelectionLength != 9 ||
                GetForegroundWindow() != target.Hwnd || popup.Handle != hwnd || !IsWindow(hwnd) ||
                IsWindowVisible(hwnd) != visible || popup.IsVisible != visible)
                throw new InvalidOperationException($"Indicator focus or visibility changed, expected visible={visible}");
            if (!visible) return;
            const int styles = ExNoActivate | ExToolWindow | ExTopmost | 0x80000 | 0x20;
            if ((ExStyle(hwnd) & styles) != styles || !GetWindowDisplayAffinity(hwnd, out var affinity) ||
                affinity != ExcludeFromCapture || !GetWindowRect(hwnd, out var r) || r.Width <= 1 || r.Height <= 1 ||
                GetAncestor(WindowFromPoint(new Point(r.Left + r.Width / 2, r.Top + r.Height / 2)), 2) != target.Hwnd)
                throw new InvalidOperationException("Indicator style, capture exclusion or pass-through failed");
        }
        void Hold(int ms, bool visible)
        {
            long start = Stopwatch.GetTimestamp();
            do
            {
                Forms.Application.DoEvents();
                Verify(visible);
                Thread.Sleep(1);
            } while (Stopwatch.GetElapsedTime(start).TotalMilliseconds < ms);
        }
        long last = 0;
        void Display(int level)
        {
            popup.Display(target, level, Appearance.Light);
            last = Stopwatch.GetTimestamp();
            Verify(true);
        }
        void Expire(string name, int cycles)
        {
            double seen = 0, elapsed;
            while (true)
            {
                Forms.Application.DoEvents();
                elapsed = Stopwatch.GetElapsedTime(last).TotalMilliseconds;
                if (!IsWindowVisible(hwnd)) break;
                Verify(true);
                if (elapsed > 1200) throw new TimeoutException("Indicator did not expire");
                seen = elapsed;
                Thread.Sleep(1);
            }
            Hold(75, false);
            Console.WriteLine($"INDICATOR HIDE case={name} last-visible-ms={seen:F2} first-hidden-ms={elapsed:F2} shown={shown} hidden={hidden}");
            Check(seen >= 900 && elapsed <= 1100 && shown == cycles && hidden == cycles,
                "indicator expires once about 950 ms after the last update");
        }
        EventProc observe = (_, kind, h, id, child, _, _) =>
        {
            if (h != hwnd || id != 0 || child != 0) return;
            if (kind == 0x8002) shown++;
            if (kind == 0x8003) hidden++;
        };
        nint hook = SetWinEventHook(0x8002, 0x8003, 0, observe, target.Pid, 0, 0);
        try
        {
            Check(hook != 0, "watch only the fixture process for indicator show/hide");
            popup.Prepare(Appearance.Light);
            Verify(false);
            foreach (int level in new[] { 100, 95, 10, 50, 125, Brightness.Maximum })
            {
                Display(level);
                Hold(80, true);
            }
            Hold(560, true);
            Display(125);
            Hold(240, true);
            Display(125); // An unchanged level still extends the deadline.
            Expire("burst", 1);

            Display(95);
            Hold(480, true);
            popup.Dismiss();
            Verify(false);
            Hold(170, false);
            Display(95); // Reopen before the cancelled deadline.
            Expire("interrupted", 3);
            Check(UnhookWinEvent(hook), "detach observer before allocation measurements");
            hook = 0;

            using var process = Process.GetCurrentProcess();
            (uint gdi, uint user) Handles() => (GetGuiResources(process.Handle, 0), GetGuiResources(process.Handle, 1));
            for (int i = 0; i < 64; i++) Display(i % 2 == 0 ? 95 : 125);
            popup.Dismiss();
            Hold(100, false);
            var idle = Handles();
            Display(100);
            var before = Handles();
            long ticks = 0, allocated = 0, thread = 0;
            const int count = 10_000, batch = 100;
            for (int round = 0; round < count / batch; round++)
            {
                // Delimit batches so message dispatch and assertions stay outside the counters.
                long total0 = GC.GetTotalAllocatedBytes(true), thread0 = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < batch; i++)
                    popup.Display(target, i % 2 == 0 ? 95 : 125, Appearance.Light);
                ticks += Stopwatch.GetTimestamp() - start;
                thread += GC.GetAllocatedBytesForCurrentThread() - thread0;
                allocated += GC.GetTotalAllocatedBytes(true) - total0;
                Forms.Application.DoEvents();
                Verify(true);
            }
            var after = Handles();
            popup.Dismiss();
            Verify(false);
            Hold(1050, false);
            var end = Handles();
            Console.WriteLine($"INDICATOR BENCH calls={count} elapsed-ms={ticks * 1000d / Stopwatch.Frequency:F2} " +
                $"total-bytes={allocated} thread-bytes={thread} thread-bytes-per-call={thread / (double)count:F2} " +
                $"live-gdi={before.gdi}->{after.gdi} live-user={before.user}->{after.user} " +
                $"idle-gdi={idle.gdi}->{end.gdi} idle-user={idle.user}->{end.user} focus-loss={lost}");
            Check(before.gdi > 0 && before.user > 0 && after.gdi > 0 && after.user > 0 &&
                idle.gdi > 0 && idle.user > 0 && end.gdi > 0 && end.user > 0 &&
                end.gdi <= idle.gdi && end.user <= idle.user, "no GDI or USER growth after dismissal");
        }
        finally
        {
            if (hook != 0) UnhookWinEvent(hook);
            GC.KeepAlive(observe);
            popup.Close();
        }
        Check(!IsWindow(hwnd) && lost == 0, "indicator handle destroyed without stealing focus");
    }

    private static void IndicatorPixels()
    {
        // FNV-1a over the synthetic canvas only. Ignore scanline padding.
        const ulong seed = 14695981039346656037UL;
        static ulong Pixels(Bitmap image, ulong hash)
        {
            var area = new System.Drawing.Rectangle(0, 0, image.Width, image.Height);
            var row = new byte[area.Width * 4];
            var data = image.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                for (int y = 0; y < area.Height; y++)
                {
                    Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                    foreach (byte b in row) hash = unchecked((hash ^ b) * 1099511628211UL);
                }
                return hash;
            }
            finally { image.UnlockBits(data); }
        }
        var popup = new LevelPopup();
        try
        {
            foreach (int dpi in new[] { 96, 120, 144 })
            foreach (bool dark in new[] { false, true })
            {
                float scale = dpi / 96f;
                var clean = new Dictionary<int, ulong>();
                foreach (int level in new[] { 10, 50, 95, 100, 105, 125, Brightness.Maximum })
                {
                    var image = popup.Render(level, dark, scale);
                    ulong hash = Pixels(image, seed);
                    if (image.Width != Math.Round(202 * scale) || image.Height != Math.Round(56 * scale) || clean.ContainsValue(hash))
                        throw new InvalidOperationException("Invalid indicator dimensions or indistinguishable levels");
                    clean.Add(level, hash);
                    popup.Dismiss();
                }
                ulong checksum = seed;
                var canvas = popup.Render(100, !dark, scale);
                foreach (int level in new[] { Brightness.Maximum, 10, 125, 95, 100, 105, 50, 10 })
                {
                    var image = popup.Render(level, dark, scale);
                    if (!ReferenceEquals(canvas, image) || Pixels(image, seed) != clean[level] || popup.IsVisible)
                        throw new InvalidOperationException($"Indicator redraw mismatch dpi={dpi} dark={dark} level={level}");
                    checksum = Pixels(image, checksum);
                }
                popup.Dismiss();
                try
                {
                    _ = canvas.Width;
                    throw new InvalidOperationException("Dismiss retained the indicator bitmap");
                }
                catch (ArgumentException) { } // GDI+ rejects a disposed bitmap.
                catch (ObjectDisposedException) { }
                Console.WriteLine($"INDICATOR RENDER dpi={dpi} theme={(dark ? "dark" : "light")} checksum={checksum:X16}");
            }
        }
        finally { popup.Close(); }
    }
}
