using System;
using System.Drawing;
using System.Runtime.InteropServices;
using static WindowDimmer.Native;
using Point = WindowDimmer.Native.Point;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint window, nint dc, uint flags);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(nint dest, int x, int y, int width, int height,
        nint source, int left, int top, uint operation);

    // Only the center of this test's own white form is sampled. No screen image is
    // saved. These paths illustrate the difference between two types of capture.
    private static void Capture()
    {
        var work = Monitor(MonitorFromPoint(new Point(0, 0), 2)).Work;
        // Create a native white popup in the topmost band at creation time.
        WindowProc procedure = DefWindowProc;
        var wc = new WindowClass
        {
            Name = "WindowDimmer.CaptureFixture", Procedure = procedure,
            Instance = GetModuleHandle(null), Background = GetStockObject(0) // WHITE_BRUSH
        };
        if (RegisterClass(ref wc) == 0) throw new InvalidOperationException("Could not register test window");
        var hwnd = CreateWindowEx(ExTopmost | ExToolWindow, wc.Name, "Window Dimmer sample", 0x80000000,
            work.Left + 110, work.Top + 140, 270, 160, 0, 0, GetModuleHandle(null), 0);
        if (hwnd == 0) throw new InvalidOperationException("Could not create the capture fixture");
        try { CheckSources(hwnd, work); }
        finally { DestroyWindow(hwnd); GC.KeepAlive(procedure); }
    }

    private static void CheckSources(nint hwnd, Rect work)
    {
        using var controller = new Brightness();
        var target = new Target(hwnd, (uint)Environment.ProcessId, GetWindowThreadProcessId(hwnd, out _));
        ShowWindow(hwnd, 4);
        Rect rect = default;
        Point center = default;
        foreach (var (x, y) in new[] { (25, 40), (70, 55), (50, 70), (30, 25) })
        {
            SetWindowPos(hwnd, Topmost, work.Left + work.Width * x / 100, work.Top + work.Height * y / 100,
                0, 0, NoSize | NoActivate | Show);
            Pump(400);
            GetWindowRect(hwnd, out rect);
            center = new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
            if (WindowFromPoint(center) == hwnd) break;
            Console.WriteLine($"Capture precondition visible={IsWindowVisible(hwnd)}, iconic={IsIconic(hwnd)}, " +
                $"class={ClassOf(WindowFromPoint(center))}, previous={ClassOf(GetWindow(hwnd, Prev))}, " +
                $"cloaked={Cloaked(hwnd)}, top={ExStyle(hwnd):X}, frame={rect}");
        }
        int WindowRed()
        {
            using var image = new Bitmap(rect.Width, rect.Height);
            using var graphics = Graphics.FromImage(image);
            nint dc = graphics.GetHdc();
            try
            {
                if (!PrintWindow(hwnd, dc, 2)) throw new InvalidOperationException("PrintWindow failed");
            }
            finally { graphics.ReleaseHdc(dc); }
            return image.GetPixel(rect.Width / 2, rect.Height / 2).R;
        }
        int ScreenRed()
        {
            if (WindowFromPoint(center) != hwnd) throw new InvalidOperationException("Sample was covered");
            using var image = new Bitmap(1, 1);
            using var graphics = Graphics.FromImage(image);
            var source = GetDC(0);
            var dest = graphics.GetHdc();
            try
            {
                const uint srccopy = 0x00cc0020, captureblt = 0x40000000;
                if (!BitBlt(dest, 0, 0, 1, 1, source, center.X, center.Y, srccopy | captureblt))
                    throw new InvalidOperationException("Desktop capture failed");
            }
            finally { graphics.ReleaseHdc(dest); ReleaseDC(0, source); }
            return image.GetPixel(0, 0).R;
        }
        void Compare(string state, int expected)
        {
            Pump(300);
            int desktop = ScreenRed(), window = WindowRed();
            Check(Math.Abs(desktop - expected) < 5 && window == 255, $"{state} desktop={desktop}, individual window={window}");
        }
        Compare("Original", 255);
        controller.Set(target, 50);
        Compare("Dimmed to 50%", 127);
        controller.SetPaused(true);
        Compare("Paused", 255);
        controller.SetPaused(false);
        Compare("Resumed", 127);
        controller.Reset();
        Compare("Reset", 255);
    }
}
