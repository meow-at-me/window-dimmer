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

    // Only the center of this test's own gray window is sampled. No screen image is
    // saved. These paths illustrate the difference between two types of capture.
    private static void Capture()
    {
        var work = Monitor(MonitorFromPoint(new Point(0, 0), 2)).Work;
        // Create a native gray popup in the topmost band at creation time.
        WindowProc procedure = DefWindowProc;
        var wc = new WindowClass
        {
            Name = "WindowDimmer.CaptureFixture", Procedure = procedure,
            Instance = GetModuleHandle(null), Background = GetStockObject(2) // GRAY_BRUSH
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
        controller.Prepare();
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
        int original = WindowRed();
        Check(original > 90 && original < 170, $"midtone sample {original}");
        void Compare(string state, int expected)
        {
            Pump(300);
            int desktop = ScreenRed(), window = WindowRed();
            Check(Math.Abs(desktop - expected) < 5 && window == original, $"{state} desktop={desktop}, individual window={window}");
        }
        Compare("Original", original);
        // Reproduce 0.1.0 on the test surface only as a control.
        using (var control = new Brightness(_ => true))
        {
            control.Set(target, 50);
            Compare("Without capture exclusion at 50%", original / 2);
        }

        using (var probe = new Brightness(_ => true))
        {
            foreach (int level in new[] { 105, 120, 150, 110, 80, 100 })
            {
                probe.Set(target, level);
                Compare($"Local effect at {level}%", (int)Math.Round(original * level / 100d));
            }
        }
        controller.Set(target, 50);
        var overlay = controller.Overlay(target);
        CheckLayer(overlay, 50, "50% local layer");
        Compare("Dimmed to 50%", original);
        var indicator = new LevelPopup();
        indicator.Display(target, 50);
        var popup = new System.Windows.Interop.WindowInteropHelper(indicator).Handle;
        Check(indicator.IsVisible && GetWindowDisplayAffinity(popup, out var affinity) && affinity == ExcludeFromCapture,
            "level indicator visible locally and excluded");
        Compare("While the indicator is visible", original);
        indicator.Close();

        foreach (int level in new[] { 10, 75, 95, 120, 150, 95, 130 })
        {
            controller.Set(target, level);
            overlay = controller.Overlay(target);
            CheckLayer(overlay, level, $"local level {level}%");
            Compare($"Adjusted to {level}%", original);
        }
        controller.SetPaused(true);
        Check(!IsWindowVisible(overlay), "paused layer hidden");
        Compare("Paused", original);
        controller.SetPaused(false);
        CheckLayer(overlay, 130, "resumed layer");
        Compare("Resumed", original);
        DestroyWindow(overlay);
        Pump(480);
        CheckLayer(controller.Overlay(target), 130, "recreated layer");
        Compare("After recreating the layer", original);
        Check(GetWindowDisplayAffinity(hwnd, out var originalAffinity) && originalAffinity == 0,
            "the source window stays capturable");
        controller.Reset();
        Compare("Reset", original);

        bool available = false;
        nint attempted = 0;
        using var failing = new Brightness(layer =>
        {
            attempted = layer;
            return available && ExcludeOwnLayer(layer);
        });
        failing.Set(target, 35);
        Check(attempted != 0 && !IsWindow(attempted) && failing.Count == 0 && failing.Level(target) == 100 &&
            failing.Warning.Length > 0, "denied exclusion leaves no overlay and reports 100%");
        Compare("Exclusion denied", original);
        available = true;
        failing.Set(target, 35);
        Check(failing.Warning.Length == 0, "new adjustment clears a recovered capture warning");
        CheckLayer(attempted, 35, "recovered layer");
        available = false;
        failing.Refresh();
        Check(!IsWindow(attempted) && failing.Count == 0 && failing.Warning.Length > 0,
            "loss of exclusion removes an active layer");
        Compare("Exclusion lost", original);
    }

    [DllImport("user32.dll")] private static extern bool GetLayeredWindowAttributes(nint hwnd, out uint color, out byte alpha, out uint flags);

    private static void CheckLayer(nint hwnd, int level, string name)
    {
        Check(IsWindowVisible(hwnd) && GetWindowDisplayAffinity(hwnd, out uint mode) && mode == ExcludeFromCapture &&
            GetLayeredWindowAttributes(hwnd, out _, out byte alpha, out uint flags) && (flags & 2) != 0 &&
            alpha == Shade.Alpha(level), name + " has the requested opacity and capture exclusion");
    }
}
