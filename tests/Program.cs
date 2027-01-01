using System;
using System.Diagnostics;
using System.Linq;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Forms = System.Windows.Forms;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(nint dc, int x, int y);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();

    private sealed class Sample : Forms.Form
    {
        protected override bool ShowWithoutActivation => true;
        public Sample(int x, int y, string name)
        {
            StartPosition = Forms.FormStartPosition.Manual;
            FormBorderStyle = Forms.FormBorderStyle.None;
            ShowInTaskbar = false;
            Text = name;
            BackColor = System.Drawing.Color.White;
            Bounds = new System.Drawing.Rectangle(x, y, 270, 160);
            Show();
        }
    }

    [DllImport("user32.dll")] private static extern bool PostMessage(nint hwnd, uint message, nint w, nint l);

    private static void WaitForTestApp(Process process)
    {
        if (process.HasExited || process.WaitForExit(6000)) return;
        process.Kill(entireProcessTree: true);
        process.WaitForExit(3500);
    }

    private static void RemoveProfile(DirectoryInfo folder)
    {
        // Only the directory returned by CreateTempSubdirectory for this test.
        if (!folder.Name.StartsWith("WindowDimmer-", StringComparison.Ordinal) ||
            folder.Parent?.FullName.TrimEnd(Path.DirectorySeparatorChar) !=
                Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)) return;
        try { folder.Delete(recursive: true); }
        catch (IOException) { Console.WriteLine("Temporary profile still in use."); }
    }

    private static void Check(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException("FAILED: " + description);
        Console.WriteLine("PASS " + description);
    }

    private static void Pump(int ms = 100)
    {
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < ms)
        {
            Forms.Application.DoEvents();
            Thread.Sleep(4);
        }
        DwmFlush();
    }

    private static int Red(int x, int y)
    {
        nint dc = GetDC(0);
        uint color = GetPixel(dc, x, y);
        ReleaseDC(0, dc);
        if (color == uint.MaxValue) throw new InvalidOperationException("Desktop is not available.");
        return (int)(color & 0xff);
    }

    private static void Pixel(int x, int y, int expected, string description)
    {
        int channel = Red(x, y);
        Check(Math.Abs(channel - expected) <= 5,
            $"{description} (red channel {channel}, expected {expected})");
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            // The dotnet host doesn't load the test EXE's DPI manifest.
            Forms.Application.SetHighDpiMode(Forms.HighDpiMode.PerMonitorV2);
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            if (args.Contains("--latency-target")) { LatencyTarget(); return 0; }
            if (args.Contains("--cover-window")) { CoverWindow(); return 0; }
            if (args.Contains("--reapply")) { Reapply(args.Contains("--colors"), args.Contains("--bounded")); return 0; }
            if (args.Contains("--power")) { Power(args.Contains("--cover"), args.Contains("--reverse")); return 0; }
            if (args.Contains("--multi")) { MultiBoost(); return 0; }
            if (args.Contains("--backlog")) { Backlog(args.Contains("--drain")); return 0; }
            if (args.Contains("--soak")) { Soak(args.Contains("--boost"), args.Contains("--rapid-cycles")); return 0; }
            if (args.Contains("--latency") || args.Contains("--restore") || args.Contains("--probe") ||
                args.Contains("--observe") || args.Contains("--redraw") || args.Contains("--stress") || args.Contains("--uncover"))
            {
                Latency(!args.Contains("--cold"), args);
                return 0;
            }
            Check(Shade.Alpha(100) == 0 && Shade.Alpha(50) == 128 && Shade.Alpha(10) == 230, "opacity mapping");
            Check(Shade.Alpha(-30) == 230 && Shade.Alpha(200) == 128, "brightness limits");
            Check(!default(Target).Alive, "invalid handle rejected");
            CheckSettingsAndWheel();
            if (args.Contains("--edges")) Edges();
            if (args.Contains("--capture")) Capture();
            if (args.Contains("--text")) TextTest();
            if (args.Contains("--fallback")) Fallback();
            if (args.Contains("--focus")) FocusRetention();
            if (args.Contains("--idle")) Idle();
            if (args.Contains("--vscode")) Code();
            if (args.Contains("--obsidian")) Obsidian();
            if (args.Contains("--office") || args.Contains("--ppt")) Office(args.Contains("--ppt"));
            if (args.Contains("--input")) Input();
            if (args.Contains("--preview")) Preview();
            if (args.Contains("--desktop")) Desktop();
            if (args.Contains("--browsers"))
            {
                Browser("Chrome", System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    @"Google\Chrome\Application\chrome.exe"));
                Browser("Microsoft Edge", System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    @"Microsoft\Edge\Application\msedge.exe"));
            }
            if (args.Contains("--media"))
            {
                string edge = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    @"Microsoft\Edge\Application\msedge.exe");
                Browser("Microsoft Edge", edge, "PDF");
                Browser("Microsoft Edge", edge, "video");
            }
            if (args.Contains("--catalog"))
            {
                var apps = WindowCatalog.List();
                foreach (string app in new[] { "Chrome", "Microsoft Edge", "KakaoTalk" })
                    Console.WriteLine($"{app} windows: {apps.Count(a => a.App == app)}");
            }
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            return 1;
        }
    }

    private static void Desktop()
    {
        // Only sample solid areas of the two disposable windows. Never save the desktop.
        var work = Monitor(MonitorFromPoint(new Point(0, 0), 2)).Work;
        int x = work.Left + 70, y = work.Top + 80;
        using var a = new Sample(x, y, "Dimmer A");
        using var b = new Sample(x + 140, y + 20, "Dimmer B");
        using var controller = new Brightness();
        var first = new Target(a.Handle, (uint)Environment.ProcessId, GetWindowThreadProcessId(a.Handle, out _));
        var second = new Target(b.Handle, (uint)Environment.ProcessId, GetWindowThreadProcessId(b.Handle, out _));
        void Raise(nint hwnd) => SetWindowPos(hwnd, Topmost, 0, 0, 0, 0, NoSize | NoMove | NoActivate);
        Raise(a.Handle);
        Raise(b.Handle);
        Pump(380);
        Check(WindowFromPoint(new Point(x + 60, y + 90)) == a.Handle &&
            WindowFromPoint(new Point(x + 180, y + 90)) == b.Handle, "test windows are unobstructed");
        int left = Red(x + 60, y + 90), middle = Red(x + 180, y + 90), right = Red(x + 330, y + 90);
        Console.WriteLine($"Before dimming: {left} / {middle} / {right}");
        Check(Math.Min(left, Math.Min(middle, right)) >= 220, "white reference samples");
        controller.Set(first, 50);
        controller.Set(second, 80);
        Pump(420);
        Check(controller.Count == 2 && controller.Level(first) == 50, "two independent windows of one process");
        Check(GetWindow(first.Hwnd, Prev) == controller.Overlay(first), "first overlay placement");
        Check(GetWindow(second.Hwnd, Prev) == controller.Overlay(second), "second overlay placement");
        CheckLayer(controller.Overlay(first), 50, "background window");
        CheckLayer(controller.Overlay(second), 80, "foreground window");
        Pixel(x + 60, y + 90, left, "background capture stays unchanged");
        Pixel(x + 330, y + 90, right, "foreground capture stays unchanged");
        Pixel(x + 180, y + 90, middle, "overlap stays at original brightness in captures");
        Check(WindowFromPoint(new Point(x + 180, y + 90)) == b.Handle, "click-through");
        Raise(a.Handle);
        Pump(350);
        Pixel(x + 180, y + 90, middle, "reversed overlap capture");
        a.Text = "Another tab";
        a.SetBounds(x + 10, y + 10, 230, 150);
        Pump(340);
        GetWindowRect(controller.Overlay(first), out var overlayRect);
        Check(overlayRect == Frame(a.Handle) && controller.Level(first) == 50, "tracks move, resize and tab title");
        ShowWindow(a.Handle, 6);
        Pump(380);
        Check(!IsWindowVisible(controller.Overlay(first)), "minimize hides layer");
        ShowWindow(a.Handle, 4);
        Pump(380);
        Check(IsWindowVisible(controller.Overlay(first)), "restore reveals layer");
        controller.SetPaused(true);
        Pump();
        Pixel(x + 180, y + 90, middle, "pause");
        controller.SetPaused(false);
        Pump();
        Check(controller.Level(second) == 80 && IsWindowVisible(controller.Overlay(second)), "resume restores levels");
        var old = controller.Overlay(first);
        a.Close();
        Pump(340);
        Check(controller.Count == 1 && !IsWindow(old), "destroy removes layer");
        controller.Set(second, 100);
        Check(controller.Count == 0, "100% destroys last overlay");
        controller.Set(second, 25);
        var last = controller.Overlay(second);
        controller.Reset();
        Check(!IsWindow(last) && controller.Count == 0, "reset frees native window");
    }
}
