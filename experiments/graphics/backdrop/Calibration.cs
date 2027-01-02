using System;
using Bitmap = System.Drawing.Bitmap;
using Graphics = System.Drawing.Graphics;
using static WindowDimmer.Native;
using Point = WindowDimmer.Native.Point;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    // A new process may request a separate opaque layered source only if
    // Windows could not query affinity on the ordinary synthetic target.
    private static uint BrushFixtureStyle =>
        Environment.GetEnvironmentVariable("DIMMER_LAYERED_FIXTURE") == "1" ? 0x80000u : 0u;

    private static void PrepareBrushFixture(nint hwnd)
    {
        if (BrushFixtureStyle == 0) return;
        if ((ExStyle(hwnd) & 0x80000) == 0 || !SetLayeredWindowAttributes(hwnd, 0, 255, 2) ||
            !GetLayeredWindowAttributes(hwnd, out _, out byte alpha, out uint flags) ||
            alpha != 255 || flags != 2 || !GetWindowDisplayAffinity(hwnd, out uint mode) || mode != 0)
            throw new InvalidOperationException("Could not verify the separate opaque layered fixture");
    }

    // Same synthetic-only exception as --probe --stamp. Read one line, including
    // fixed marks even when the candidate has blurred them beyond recognition.
    private static void CalibrateBrush(Target target, Point point)
    {
        bool layered = (ExStyle(target.Hwnd) & 0x80000) != 0;
        if (layered != (BrushFixtureStyle != 0)) throw new InvalidOperationException("Fixture style mismatch");
        if (!GetWindowDisplayAffinity(target.Hwnd, out uint affinity))
        {
            if (layered) throw new InvalidOperationException("Layered source affinity unavailable");
            Console.WriteLine("CALIBRATE ordinary affinity unavailable");
            return;
        }
        if (affinity != 0) throw new InvalidOperationException("Refusing protected source");
        Console.WriteLine($"CALIBRATE source layered={layered} affinity=0");
        using var controller = new Brightness(_ => true);
        using var image = new Bitmap(StampWidth, 1);
        using var graphics = Graphics.FromImage(image);
        nint dst = graphics.GetHdc(), hwnd = target.Hwnd;
        int misses = 0;
        bool control = Environment.GetEnvironmentVariable("DIMMER_BRUSH")!.EndsWith("-control", StringComparison.Ordinal);
        try
        {
            foreach (int level in new[] { 100, 125 })
            {
                controller.Set(target, level);
                Pump(500);
                foreach (int sign in new[] { -1, 1 })
                foreach (int gray in new[] { 64, 80, 96, 112, 128 })
                {
                    int revision = (int)SendMessage(hwnd, 0x8005, gray, sign);
                    Pump(180);
                    if (!target.Alive || controller.Level(target) != level ||
                        (level > 100 && (!IsWindowVisible(controller.Overlay(target)) ||
                            GetWindow(hwnd, Prev) != controller.Overlay(target))) ||
                        WindowFromPoint(point) != hwnd || revision <= 0 || SendMessage(hwnd, 0x8006, 0, 0) != revision)
                        throw new InvalidOperationException("Brush fixture, input or paint unavailable");
                    var stripe = ReadStamp(dst, point, sign);
                    int Sample(int x) => (int)(GetPixel(dst, x, 0) & 255);
                    var expected = ExpectedStamp(level, gray, gray);
                    bool match = stripe is { } s && s.Near(expected, level == 100 ? 2 : 4) && Sample(9) <= 4;
                    if (control && level == 125)
                    {
                        // The fixed source 64 doubles to 128 over every pixel,
                        // including the black and white markers.
                        int Mix(int x) => (191 * x + 64 * 128 + 127) / 255;
                        expected = new Stamp(Mix(gray), Mix(255), Mix(0), Mix(255));
                        match = new Stamp(Sample(0), Sample(17), Sample(sign > 0 ? 24 : 30),
                            Sample(sign > 0 ? 30 : 24)).Near(expected) && Math.Abs(Sample(9) - Mix(0)) <= 4;
                    }
                    if (!match) misses++;
                    Console.WriteLine($"CALIBRATE level={level} sign={sign} gray={gray} expected={expected.Gray} " +
                        $"observed={Sample(0)} black={Sample(9)} white={Sample(17)} pair={Sample(24)}/{Sample(30)} match={match}");
                }
                if (level == 100 && misses > 0) throw new InvalidOperationException("Bare fixture did not calibrate");
            }
            Console.WriteLine($"CALIBRATE complete samples=10 misses={misses}");
        }
        finally { graphics.ReleaseHdc(dst); }
    }
}
