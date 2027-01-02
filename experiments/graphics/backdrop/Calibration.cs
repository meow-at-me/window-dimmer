using System;
using Bitmap = System.Drawing.Bitmap;
using Graphics = System.Drawing.Graphics;
using static WindowDimmer.Native;
using Point = WindowDimmer.Native.Point;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    // Same synthetic-only exception as --probe --stamp. Read one line, including
    // fixed marks even when the candidate has blurred them beyond recognition.
    private static void CalibrateBrush(Target target, Point point)
    {
        using var controller = new Brightness(_ => true);
        using var image = new Bitmap(StampWidth, 1);
        using var graphics = Graphics.FromImage(image);
        nint dst = graphics.GetHdc(), hwnd = target.Hwnd;
        int misses = 0;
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
