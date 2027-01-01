using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Forms = System.Windows.Forms;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    private static void Resources(string phase)
    {
        using var p = Process.GetCurrentProcess();
        Console.WriteLine($"RESOURCES {phase} commit={p.PrivateMemorySize64 / 1048576d:F1} MiB " +
            $"handles={p.HandleCount} GDI={GetGuiResources(p.Handle, 0)} USER={GetGuiResources(p.Handle, 1)} " +
            $"managed={GC.GetTotalMemory(false) / 1048576d:F1} MiB");
    }

    private static void Stress(Brightness controller, Target target, Point point)
    {
        _ = System.Windows.Application.Current ?? new System.Windows.Application
            { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
        controller.Prepare();
        var popup = new LevelPopup();
        int applied = 0;
        controller.Set(target, 60);
        using var keys = new Shortcuts((window, delta) =>
        {
            if (window != target) throw new InvalidOperationException("Wrong wheel recipient");
            controller.Set(window, controller.Level(window) + delta);
            popup.Display(window, controller.Level(window));
            applied++;
        });
        try
        {
            popup.Prepare(Appearance.System);
            Pump();
            Resources("wheel start");
            long bytes = GC.GetTotalAllocatedBytes(true);
            List<double> times = [];
            for (int i = 1; i <= 10000; i++)
            {
                var clock = Stopwatch.StartNew();
                if (!keys.AdjustAt(point, i % 2 == 1 ? 120 : -120)) throw new InvalidOperationException("Input missed");
                SpinUntil(() => applied == i, "wheel callback");
                times.Add(clock.Elapsed.TotalMilliseconds);
                if (controller.Level(target) != (i % 2 == 1 ? 65 : 60) || !popup.IsVisible)
                    throw new InvalidOperationException("Unexpected level");
                if (i % 2500 == 0) Resources($"wheel {i}");
            }
            Console.WriteLine($"METRIC wheel allocated {(GC.GetTotalAllocatedBytes(true) - bytes) / applied} bytes/input including harness");
            Report("wheel to callback completion", times);
            Check(applied == 10000, "10000 wheel callbacks and correct levels");
        }
        finally { popup.Close(); controller.Reset(); }

        using var editor = new Forms.Form { Text = "Test editor" };
        editor.Show();
        int switches = 0;
        controller.Set(target, 55);
        for (int i = 0; i < 1000; i++)
        {
            nint next = i % 2 == 0 ? target.Hwnd : editor.Handle;
            SetForegroundWindow(next);
            SpinUntil(() => GetForegroundWindow() == next, "foreground switch");
            Forms.Application.DoEvents();
            if (GetForegroundWindow() == next && controller.Level(target) == 55) switches++;
        }
        Check(switches == 1000, "1000 foreground switches without focus loss");
        var panel = new DimmerPanel(controller, new Settings(),
            () => [new WindowItem(target, "Sample", "Editor", null)]);
        try
        {
            panel.Open();
            var until = DateTime.UtcNow.AddSeconds(20);
            while (!panel.Ready && DateTime.UtcNow < until) Pump(30);
            Check(panel.Ready, "stress panel ready");
            panel.Hide();
            Pump(250);
            var first = panel.Web;
            Resources("panel warm");
            for (int i = 1; i <= 500; i++)
            {
                panel.Open();
                Pump(20);
                if (!panel.IsVisible || !panel.Ready || !ReferenceEquals(first, panel.Web) || panel.IsActive)
                    throw new InvalidOperationException("Panel was replaced or activated");
                panel.Hide();
                Pump(20);
                if (i % 100 == 0) Resources($"panel {i}");
            }
            Check(!panel.IsVisible && controller.Level(target) == 55, "500 rapid WebView2 panel reopen cycles");
        }
        finally { panel.Close(); controller.Reset(); }
        editor.Hide();
        Pump(500);
        var windows = new List<Sample>();
        try
        {
            using var p = Process.GetCurrentProcess();
            foreach (int count in new[] { 1, 5, 10, 20, 50 })
            {
                while (windows.Count < count)
                {
                    int i = windows.Count;
                    var w = new Sample(10 + i * 5, 20 + i * 3, $"Window {i}");
                    windows.Add(w);
                    controller.Set(new Target(w.Handle, (uint)p.Id, GetWindowThreadProcessId(w.Handle, out _)), 50);
                }
                Pump(250);
                Check(controller.Count == count && windows.All(w => IsWindowVisible(controller.Overlay(
                    new Target(w.Handle, (uint)p.Id, GetWindowThreadProcessId(w.Handle, out _))))), $"{count} live layers");
                Resources($"layers {count}");
                TimeSpan cpu = p.TotalProcessorTime;
                long alloc = GC.GetTotalAllocatedBytes(true);
                var watch = Stopwatch.StartNew();
                for (int i = 0; i < 200; i++) controller.Refresh();
                double duration = watch.Elapsed.TotalMilliseconds;
                long used = GC.GetTotalAllocatedBytes(true) - alloc;
                p.Refresh();
                Console.WriteLine($"METRIC {count} layers x200 repair wall={duration:F1} ms cpu={(p.TotalProcessorTime - cpu).TotalMilliseconds:F1} ms allocated={used} bytes");
            }
        }
        finally
        {
            controller.Reset();
            foreach (var w in windows) w.Dispose();
        }
        Pump(300);
        Resources("after reset");
    }
}
