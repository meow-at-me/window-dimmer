using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using static WindowDimmer.Native;
using Point = WindowDimmer.Native.Point;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    [DllImport("user32.dll")] private static extern bool ValidateRect(nint hwnd, nint rect);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(nint hwnd, nint rect, bool erase);

    private static Bitmap SamplePage(bool changed)
    {
        var page = new Bitmap(520, 368, PixelFormat.Format32bppRgb);
        using var canvas = Graphics.FromImage(page);
        canvas.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        void Block(int color, int x, int y, int w, int h)
        {
            using var brush = new SolidBrush(Color.FromArgb(color | unchecked((int)0xff000000)));
            canvas.FillRectangle(brush, x, y, w, h);
        }
        void Line(string text, int color, int x, int y, int px, bool bold = false)
        {
            using var font = new Font("Segoe UI", px, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
            using var brush = new SolidBrush(Color.FromArgb(color | unchecked((int)0xff000000)));
            canvas.DrawString(text, font, brush, x, y);
        }

        canvas.Clear(Color.White);
        Line("Reading notes", 0x101010, 24, 14, 26, true);
        Line("The quick brown fox jumps over the lazy dog.", 0x000000, 26, 56, 18);
        Line("Small text    0123456789    Aa Bb Cc    14 px", 0x616161, 26, 88, 14);
        Block(0x808080, 0, 126, 520, 86);
        Line("Black text on gray", 0, 26, 135, 20, true);
        Line("White text on gray", 0xffffff, 26, 168, 20, true);
        Block(0x15171b, 0, 212, 520, 100);
        Line(changed ? "Changes appear as you type." : "Notes in dark mode", 0xffffff, 24, 222, 22, true);
        Line("밝은 글자와 어두운 배경의 대비를 확인합니다.", 0xb0b4bd, 26, 263, 18);
        int[] colors = { 0x000000, 0x303030, 0x808080, 0xbababa, 0xffffff, 0x2858ae, 0x2f9a76, 0xf09c44 };
        for (int i = 0; i < colors.Length; i++) Block(colors[i], i * 65, 312, 65, 56);
        return page;
    }

    private static byte[] Pixels(Bitmap image)
    {
        var data = image.LockBits(new Rectangle(0, 0, image.Width, image.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            byte[] buffer = new byte[data.Stride * data.Height];
            Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);
            return buffer;
        }
        finally { image.UnlockBits(data); }
    }

    private static void TextTest()
    {
        using var page = SamplePage(false);
        using var changed = SamplePage(true);
        Bitmap current = page;
        nint Paint(nint hwnd, uint message, nint w, nint l)
        {
            if (message != 15) return DefWindowProc(hwnd, message, w, l);
            nint dc = GetDC(hwnd);
            try
            {
                using var graphics = Graphics.FromHdc(dc);
                graphics.DrawImageUnscaled(current, 0, 0);
            }
            finally { ReleaseDC(hwnd, dc); ValidateRect(hwnd, 0); }
            return 0;
        }
        WindowProc procedure = Paint;
        var wc = new WindowClass { Name = "WindowDimmer.TextFixture", Procedure = procedure, Instance = GetModuleHandle(null) };
        if (RegisterClass(ref wc) == 0) throw new InvalidOperationException("Could not register text fixture");
        var work = Monitor(MonitorFromPoint(new Point(0, 0), 2)).Work;
        int x = work.Left + (work.Width - page.Width) / 2, y = work.Top + (work.Height - page.Height) / 2;
        var handle = CreateWindowEx(ExTopmost | ExToolWindow, wc.Name, "Window Dimmer text test", 0x80000000,
            x, y, page.Width, page.Height, 0, 0, GetModuleHandle(null), 0);
        if (handle == 0) throw new InvalidOperationException("Could not create text fixture");
        try
        {
            var target = new Target(handle, (uint)Environment.ProcessId, GetWindowThreadProcessId(handle, out _));
            SetWindowRgn(handle, CreateRectRgn(0, 0, page.Width, page.Height), true);
            ShowWindow(handle, 4);
            SetWindowPos(handle, Topmost, x, y, page.Width, page.Height, NoActivate | Show);
            InvalidateRect(handle, 0, false);
            Pump(400);

            // Save only frames verified against every RGB channel of our known
            // fixture. Reject occlusion or any unexpected pixel before writing.
            Bitmap Read(int level, string name)
            {
                Pump(430);
                if (WindowFromPoint(new Point(x + 260, y + 180)) != handle)
                    throw new InvalidOperationException("The text fixture is covered.");
                var copy = new Bitmap(page.Width, page.Height, PixelFormat.Format32bppRgb);
                using (var graphics = Graphics.FromImage(copy))
                {
                    var dest = graphics.GetHdc();
                    var source = GetDC(0);
                    try
                    {
                        if (!BitBlt(dest, 0, 0, page.Width, page.Height, source, x, y, 0x40cc0020))
                            throw new InvalidOperationException("Could not sample the text fixture");
                    }
                    finally { graphics.ReleaseHdc(dest); ReleaseDC(0, source); }
                }
                byte[] actual = Pixels(copy), expected = Pixels(current);
                int largest = 0, mismatches = 0;
                for (int i = 0; i < actual.Length; i++)
                {
                    if (i % 4 == 3) continue;
                    int c = expected[i];
                    int value = level <= 100 ? (int)Math.Round(c * level / 100d) :
                        (int)Math.Round(c + Math.Min(c, 255 - c) * (level - 100) / 100d);
                    int difference = Math.Abs(actual[i] - value);
                    largest = Math.Max(largest, difference);
                    if (difference > (level == 100 ? 0 : 3)) mismatches++;
                }
                Check(mismatches == 0, $"{name}: all {page.Width * page.Height} pixels, largest channel deviation {largest}, mismatches {mismatches}");
                return copy;
            }

            // Opt out of the capture guard only in the test harness so we can
            // measure the actual composited appearance of the text and swatches.
            using var control = new Brightness(_ => true);
            control.Prepare();
            using var normal = Read(100, "original text");
            control.Set(target, 50);
            using var dim = Read(50, "dimmed text");
            control.Set(target, 130);
            using var light = Read(130, "brightened text");
            control.Set(target, 150);
            using var max = Read(150, "maximum lightness");
            current = changed;
            InvalidateRect(handle, 0, false);
            using var updated = Read(150, "live text change while brightened");
            control.Reset();
            current = page;
            InvalidateRect(handle, 0, false);
            Pump(150);
            using var controller = new Brightness();
            controller.Prepare();
            foreach (int level in new[] { 50, 130, 150, 10, 100 })
            {
                controller.Set(target, level);
                if (level != 100) CheckLayer(controller.Overlay(target), level, "text window");
                using var shared = Read(100, $"capture with local level {level}%");
            }

            using var comparison = new Bitmap(1632, 448);
            using (var g = Graphics.FromImage(comparison))
            using (var font = new Font("Segoe UI", 18, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                g.Clear(Color.FromArgb(232, 233, 236));
                void Place(int left, string title, Bitmap frame)
                {
                    g.DrawString(title, font, Brushes.Black, left, 15);
                    g.DrawImageUnscaled(frame, left, 54);
                }
                Place(18, "50%   Dimmed", dim);
                Place(556, "100%   Original", normal);
                Place(1094, "130%   Brightened", light);
            }
            Directory.CreateDirectory("artifacts");
            comparison.Save(Path.Combine("artifacts", "brightness-test.png"), ImageFormat.Png);
        }
        finally { DestroyWindow(handle); GC.KeepAlive(procedure); }
    }
}
