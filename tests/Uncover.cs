using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Forms = System.Windows.Forms;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    private const string CoverClass = "WindowDimmer.OpaqueFixture";

    private static void RequireHostedUncover()
    {
        if (Environment.GetEnvironmentVariable("DIMMER_RUNNER") != "github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
            throw new InvalidOperationException("Uncover requires a disposable hosted Windows runner");
    }

    // Third process. A solid black, borderless popup has no white marker.
    private static void CoverWindow()
    {
        RequireHostedUncover();
        WindowProc proc = DefWindowProc;
        var wc = new WindowClass { Name = CoverClass, Procedure = proc,
            Instance = GetModuleHandle(null), Background = GetStockObject(4) };
        if (RegisterClass(ref wc) == 0) throw new InvalidOperationException("Cover class failed");
        var h = CreateWindowEx(ExTopmost | ExToolWindow | ExNoActivate, CoverClass, "", 0x80000000,
            0, 0, 1, 1, 0, 0, wc.Instance, 0);
        if (h == 0) throw new InvalidOperationException("Cover creation failed");
        int disable = 1;
        DwmSetWindowAttribute(h, 3, ref disable, sizeof(int));
        var timeout = Stopwatch.StartNew();
        while (IsWindow(h) && timeout.Elapsed.TotalMinutes < 5)
        {
            Forms.Application.DoEvents();
            Thread.Sleep(1);
        }
        if (IsWindow(h)) DestroyWindow(h);
        GC.KeepAlive(proc);
    }

    private static void Uncover(Target target, Point point)
    {
        RequireHostedUncover();
        nint hwnd = target.Hwnd;
        Check(target.Alive && target.Pid != Environment.ProcessId && ClassOf(hwnd) == "WindowDimmer.LatencyFixture",
            "uncover source is the external test fixture");
        Rect frame = Frame(hwnd);
        string file = Environment.ProcessPath!;
        var start = new ProcessStartInfo(file) { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden };
        if (file.EndsWith("dotnet.exe", StringComparison.OrdinalIgnoreCase)) start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add("--cover-window");
        using var child = Process.Start(start)!;
        Target cover = default;
        try
        {
            SpinUntil(() =>
            {
                EnumWindows((h, _) =>
                {
                    uint thread = GetWindowThreadProcessId(h, out uint pid);
                    if (pid != child.Id || ClassOf(h) != CoverClass) return true;
                    cover = new Target(h, pid, thread);
                    return false;
                }, 0);
                return cover.Alive;
            }, "external cover");
            using var image = new System.Drawing.Bitmap(StampWidth, 1);
            using var graphics = System.Drawing.Graphics.FromImage(image);
            nint dst = graphics.GetHdc();
            try { UncoverTrials(target, point, frame, cover, dst); }
            finally { graphics.ReleaseHdc(dst); }
        }
        finally
        {
            if (cover.Alive) PostMessage(cover.Hwnd, 0x10, 0, 0);
            WaitForTestApp(child);
        }
    }

    private static void UncoverTrials(Target target, Point point, Rect frame, Target cover, nint dst)
    {
        nint hwnd = target.Hwnd, front = cover.Hwnd;
        bool failed = false, incomplete = false;
        foreach (bool excluded in new[] { false, true })
        {
            // Only the synthetic local-color pass opts out. In the protected
            // pass the same stripe must read as 100% at both requested levels.
            using var controller = excluded ? new Brightness() : new Brightness(_ => true);
            controller.Prepare();
            foreach (int level in excluded ? new[] { 50, 125 } : new[] { 100, 50, 125 })
            {
                controller.Set(target, level);
                Pump(300);
                int expected = excluded ? 100 : level;
                nint layer = controller.Overlay(target), focus = GetForegroundWindow();
                void Verify(bool covered)
                {
                    if (!target.Alive || !cover.Alive || IsIconic(hwnd) || Frame(hwnd) != frame ||
                        WindowFromPoint(point) != (covered ? front : hwnd) ||
                        (covered && Frame(front).Intersect(frame) != frame) ||
                        controller.Level(target) != level || controller.Overlay(target) != layer ||
                        (level == 100 ? layer != 0 : !IsWindowVisible(layer) || GetWindow(hwnd, Prev) != layer ||
                            !GetWindowRect(layer, out var bounds) || bounds != frame))
                        throw new InvalidOperationException("Uncover fixture, stacking or level changed");
                    if (excluded && (!GetWindowDisplayAffinity(layer, out uint mode) || mode != ExcludeFromCapture))
                        throw new InvalidOperationException("Uncover lost capture exclusion");
                    if (GetForegroundWindow() != focus || focus == front || (layer != 0 && focus == layer))
                        throw new InvalidOperationException("Foreground changed during uncover");
                }
                int old = 128, sign = 1;
                bool Matches() => ReadStamp(dst, point, sign) is { } s && s.Near(ExpectedStamp(expected, old, old));
                foreach (int gray in new[] { 96, 128 })
                {
                    old = gray;
                    sign = -sign;
                    SendMessage(hwnd, 0x8005, old, sign);
                    Pump(180);
                    Verify(false);
                    if (!Matches()) throw new InvalidOperationException($"Uncover calibration failed at {level}% gray={old}");
                }

                foreach (string action in new[] { "move", "hide", "behind" })
                {
                    const uint asyncPosition = 0x4000;
                    void Reveal()
                    {
                        if (action == "hide") { RequestShow(front, 0); return; }
                        bool ok = action == "move"
                            ? SetWindowPos(front, 0, frame.Right + 8, frame.Top, 0, 0, NoZOrder | NoSize | NoActivate | asyncPosition)
                            : SetWindowPos(front, hwnd, 0, 0, 0, 0, NoSize | NoMove | NoActivate | asyncPosition);
                        if (!ok) throw new InvalidOperationException("Could not uncover test window");
                    }
                    List<StampTrial> trials = [];
                    int count = excluded ? 2 : 10, blackCopy = 0;
                    for (int i = 0; i < count; i++)
                    {
                        Verify(false);
                        if (!Matches()) throw new InvalidOperationException("Unverified prior stamp");
                        if (!SetWindowPos(front, Topmost, frame.Left - 32, frame.Top - 32,
                            frame.Width + 64, frame.Height + 64, NoActivate | Show))
                            throw new InvalidOperationException("Could not position test cover");
                        Pump(90);
                        Verify(true);
                        int next = old == 128 ? 96 : 128;
                        sign = -sign;
                        SendMessage(hwnd, 0x8005, next, sign);
                        Pump(100 + i * 7 % 33);
                        Verify(true);
                        if (ReadStamp(dst, point, sign) != null || GetPixel(dst, 17, 0) != 0)
                            throw new InvalidOperationException("Opaque cover did not hide the stripe");
                        Stamp? first = null;
                        Stamp? Read()
                        {
                            var sample = ReadStamp(dst, point, sign);
                            first ??= sample;
                            return sample;
                        }
                        trials.Add(ObserveStamp(hwnd, Read, StampModels(expected, old, next), Reveal));
                        // A subset of Unknown can match the new stamp blended
                        // with a solid black cover at overlay alpha 64.
                        if (expected == 125 && first is { } s &&
                            s.Near(new Stamp((191 * next + 127) / 255, 191, 0, 191))) blackCopy++;
                        old = next;
                        Verify(false);
                        if (!trials[^1].Settled) break;
                    }
                    string label = $"{action} level={level}% excluded={excluded}";
                    int wrong = trials.Count(t => t.Wrong), lost = trials.Count(t => t.Lost);
                    int relapse = trials.Count(t => t.Reverted), unsettled = trials.Count(t => !t.Settled);
                    string kinds = string.Join(" ", trials.GroupBy(t => t.First).Select(g => $"{g.Key}={g.Count()}"));
                    Console.WriteLine($"UNCOVER {label} n={trials.Count}/{count} wrong-first={wrong} " +
                        $"wrong-after-flush={trials.Count(t => t.WrongAfterFlush)} reverted={relapse} lost-marker={lost} " +
                        $"unsettled={unsettled} foreground-sampled={focus != 0} unknown-black-copy={blackCopy} {kinds}");
                    void Timing(string name, IEnumerable<double> values)
                    {
                        var times = values.ToList();
                        if (times.Count > 0) Report($"uncover {label} {name}", times);
                    }
                    Timing("first marked", trials.Where(t => t.FirstAt >= 0).Select(t => t.FirstAt));
                    Timing("first correct", trials.Where(t => t.CorrectAt >= 0).Select(t => t.CorrectAt));
                    Timing("wrong to correct", trials.Where(t => t.Wrong && !t.Lost && t.CorrectAt >= 0)
                        .Select(t => t.CorrectAt - t.FirstAt));
                    failed |= wrong + lost + relapse > 0;
                    incomplete |= trials.Count != count || unsettled > 0;
                    if (excluded) CheckLayer(layer, level, label);
                }
                controller.Reset();
            }
        }
        Check(!incomplete, "all uncover samples settled");
        if (Environment.GetCommandLineArgs().Contains("--strict"))
            Check(!failed, "no incorrect first colors, lost markers or regressions on uncover");
    }
}
