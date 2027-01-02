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
    private static int CoverGray => Environment.GetEnvironmentVariable("DIMMER_COVER") == "gray" ? 64 : 0;

    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern nint CreateSolidBrush(uint color);

    [System.Runtime.InteropServices.DllImport("Magnification.dll")]
    private static extern bool MagSetWindowFilterList(nint control, uint mode, int count, nint[] windows);
    [System.Runtime.InteropServices.DllImport("Magnification.dll")]
    private static extern int MagGetWindowFilterList(nint control, out uint mode, int count,
        [System.Runtime.InteropServices.Out] nint[] windows);

    // The test knows the exact disposable foreground window. Exclude it only
    // from this test magnifier. Do not alter either source or capture protection.
    private static void FilterCover(nint layer, Target cover, bool enable)
    {
        if (layer == 0 || !cover.Alive || ClassOf(cover.Hwnd) != CoverClass)
            throw new InvalidOperationException("Filter target unavailable");
        nint control = ChildOfLayer(layer, 0, "Magnifier", null);
        nint[] windows = enable ? [cover.Hwnd] : [];
        const uint exclude = 0;
        if (control == 0 || !MagSetWindowFilterList(control, exclude, windows.Length, windows))
            throw new InvalidOperationException("Cannot configure the test magnifier exclusion list");
        nint[] list = new nint[8];
        int n = MagGetWindowFilterList(control, out uint mode, list.Length, list);
        if (n < 0 || n > list.Length || mode != exclude || list.Take(n).Contains(cover.Hwnd) != enable)
            throw new InvalidOperationException($"Magnifier filter readback disagreed, n={n} mode={mode} enable={enable}");
    }

    private static void RequireHostedUncover()
    {
        if (Environment.GetEnvironmentVariable("DIMMER_RUNNER") != "github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
            throw new InvalidOperationException("Uncover requires a disposable hosted Windows runner");
    }

    private const uint SetCoverGray = 0x8007;

    // The history trial repaints one existing HWND without moving it,
    // reordering it or asking the magnifier to refresh.
    private static WindowProc HistoryPainter()
    {
        int gray = 40;
        return (hwnd, message, w, l) =>
        {
            if (message == SetCoverGray)
            {
                if ((int)w is not (40 or 120)) return 0;
                gray = (int)w;
                return InvalidateRect(hwnd, 0, false) ? 1 : 0;
            }
            if (message != 15) return DefWindowProc(hwnd, message, w, l);
            var dc = GetDC(hwnd);
            try
            {
                using var g = System.Drawing.Graphics.FromHdc(dc);
                g.Clear(System.Drawing.Color.FromArgb(gray, gray, gray));
            }
            finally { ReleaseDC(hwnd, dc); ValidateRect(hwnd, 0); }
            return 0;
        };
    }

    // Third process. Neither solid color has a white marker.
    private static void CoverWindow()
    {
        RequireHostedUncover();
        WindowProc proc = Environment.GetCommandLineArgs().Contains("--cover-history") ? HistoryPainter() : DefWindowProc;
        int gray = CoverGray;
        var wc = new WindowClass { Name = CoverClass, Procedure = proc, Instance = GetModuleHandle(null),
            Background = gray == 0 ? GetStockObject(4) : CreateSolidBrush((uint)gray * 0x010101u) };
        // The registered class owns its background brush for this process's lifetime.
        if (wc.Background == 0 || RegisterClass(ref wc) == 0)
        {
            if (gray != 0 && wc.Background != 0) DeleteObject(wc.Background);
            throw new InvalidOperationException("Cover class failed");
        }
        bool ordinary = Environment.GetCommandLineArgs().Contains("--quick-cover");
        var h = CreateWindowEx((uint)(ordinary ? ExTopmost : ExTopmost | ExToolWindow | ExNoActivate),
            CoverClass, ordinary ? "Window Dimmer occlusion sample" : "", 0x80000000,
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
        if (Environment.GetCommandLineArgs().Contains("--cover-history")) start.ArgumentList.Add("--cover-history");
        if (Environment.GetCommandLineArgs().Contains("--quick-cover"))
        {
            start.ArgumentList.Add("--quick-cover");
            QuickCoverTrials(target, point, frame, start);
            return;
        }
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

    // Start an ordinary, titled third-process window AFTER the layer is live.
    // The fixed-filter mode is an oracle. With no filter option the harness
    // never edits the candidate's filter list or requests a manual refresh.
    private static void QuickCoverTrials(Target target, Point point, Rect frame, ProcessStartInfo start)
    {
        var args = Environment.GetCommandLineArgs();
        bool early = args.Contains("--filter"), late = args.Contains("--filter-late");
        if (early && late) throw new ArgumentException("Choose one filter mode");
        string mode = early ? "fixed" : late ? "late" : "default";
        int coverGray = CoverGray;
        nint hwnd = target.Hwnd;
        bool failed = false, incomplete = false;
        int groups = 0;
        var budget = Stopwatch.StartNew();
        using var image = new System.Drawing.Bitmap(StampWidth, 1);
        using var graphics = System.Drawing.Graphics.FromImage(image);
        nint dst = graphics.GetHdc();
        void Require(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException("QUICK-COVER INCOMPLETE " + reason);
        }
        int Channel(int x)
        {
            uint c = GetPixel(dst, x, 0);
            int red = (int)(c & 255);
            return c == (uint)red * 0x010101u ? red : -100;
        }
        bool Solid() => Channel(0) == coverGray && Channel(9) == coverGray &&
            Channel(17) == coverGray && Channel(24) == coverGray && Channel(30) == coverGray;
        try
        {
            foreach (var (level, protectedPass) in new[] { (100, false), (50, false), (125, false), (50, true), (125, true) })
            {
                using var controller = protectedPass ? new Brightness() : new Brightness(_ => true);
                nint focus = GetForegroundWindow();
                Require(focus != 0, "no foreground window to monitor");
                controller.Prepare();
                controller.Set(target, level);
                Pump(250);
                nint layer = controller.Overlay(target);
                if (GetForegroundWindow() != focus) throw new InvalidOperationException("QUICK-COVER FAIL initial foreground changed");
                int expected = protectedPass ? 100 : level;
                int old = 128, sign = 1;
                bool Matches()
                {
                    if (ReadStamp(dst, point, sign) is not { } stamp) return false;
                    if (protectedPass && stamp.Near(ExpectedStamp(level, old, old)))
                        throw new InvalidOperationException($"QUICK-COVER FAIL captured adjusted reference at {level}%");
                    return stamp.Near(ExpectedStamp(expected, old, old));
                }
                void Layer(bool checkState = true)
                {
                    if ((checkState && (controller.Level(target) != level || controller.Overlay(target) != layer ||
                        controller.Warning.Length != 0)) || (level == 100 ? layer != 0 :
                        !IsWindowVisible(layer) || GetWindow(hwnd, Prev) != layer ||
                        !GetWindowRect(layer, out var bounds) || bounds != frame ||
                        !GetLayeredWindowAttributes(layer, out _, out var alpha, out var flags) ||
                        (flags & 2) == 0 || alpha != Shade.Alpha(level) ||
                        IsWindowVisible(ChildOfLayer(layer, 0, "Magnifier", null)) != (level > 100)))
                        throw new InvalidOperationException($"QUICK-COVER FAIL layer level={level} protected={protectedPass}");
                    if (protectedPass && (!GetWindowDisplayAffinity(layer, out var affinity) || affinity != ExcludeFromCapture))
                        throw new InvalidOperationException("QUICK-COVER FAIL lost WDA");
                }
                foreach (int gray in new[] { 96, 128 })
                {
                    old = gray;
                    sign = -sign;
                    SendMessage(hwnd, 0x8005, old, sign);
                    Pump(160);
                    Layer();
                    Require(WindowFromPoint(point) == hwnd && Matches(), $"calibration level={level} gray={gray} protected={protectedPass}");
                }
                using var child = Process.Start(start) ?? throw new InvalidOperationException("QUICK-COVER INCOMPLETE cover startup");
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
                    }, "QUICK-COVER INCOMPLETE new window");
                    nint front = cover.Hwnd;
                    if (level == 125 && early) FilterCover(layer, cover, true);
                    void Verify(bool covered, bool checkState = true)
                    {
                        Require(target.Alive && cover.Alive && !IsIconic(hwnd) && Frame(hwnd) == frame &&
                            WindowFromPoint(point) == (covered ? front : hwnd) &&
                            WindowFromPoint(new Point(point.X + 30, point.Y)) == (covered ? front : hwnd),
                            "unexpected source geometry or hit");
                        Layer(checkState);
                        if (GetForegroundWindow() != focus || focus == front || (layer != 0 && focus == layer))
                            throw new InvalidOperationException("QUICK-COVER FAIL foreground changed");
                    }
                    foreach (string action in new[] { "show-hide", "enter-hide", "raise-behind" })
                    foreach (int dwell in new[] { 2, 75 })
                    {
                        bool enter = action == "enter-hide", raise = action == "raise-behind";
                        int count = level == 125 && !protectedPass ? 4 : 2;
                        List<StampTrial> trials = [];
                        List<double> holds = [], toOpaque = [], confirmation = [], setup = [];
                        int invalid = 0, blends = 0, adjustedCapture = 0, changed = 0, changedWrong = 0;
                        for (int i = 0; i < count; i++)
                        {
                            Require(budget.Elapsed.TotalSeconds < 55, "time budget");
                            if (enter || raise)
                            {
                                // Change only location on entry, only stacking on raise.
                                Require(SetWindowPos(front, enter ? Topmost : hwnd,
                                    enter ? frame.Right + 8 : frame.Left, frame.Top,
                                    enter ? 128 : frame.Width, frame.Height, NoActivate | Show), "cover staging");
                                Pump(35);
                                Require(IsWindowVisible(front) && (enter
                                    ? Frame(front).Left >= frame.Right && WindowFromPoint(new Point(frame.Right + 30, point.Y)) == front
                                    : Frame(front).Intersect(frame) == frame), "cover staging geometry");
                            }
                            Verify(false);
                            Require(Matches(), "prior stamp");
                            var clock = Stopwatch.StartNew();
                            bool placed = enter
                                ? SetWindowPos(front, 0, frame.Left, frame.Top, 0, 0, NoActivate | NoZOrder | NoSize)
                                : SetWindowPos(front, Topmost, frame.Left, frame.Top, frame.Width, frame.Height,
                                    NoActivate | (raise ? NoMove | NoSize : Show));
                            Require(placed, "cover placement");
                            Verify(true);
                            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                            int next = old;
                            var models = new Dictionary<StampKind, Stamp> { [StampKind.Correct] = ExpectedStamp(expected, old, old) };
                            if (expected != 100) models.Add(StampKind.NewBare, ExpectedStamp(100, old, old));
                            // Keep the source fixed for the short dwell and
                            // half the medium trials to isolate dwell time.
                            bool change = dwell == 75 && i >= count / 2;
                            if (change)
                            {
                                changed++;
                                next = old == 128 ? 96 : 128;
                                models = StampModels(expected, old, next);
                            }
                            void ObserveCover()
                            {
                                // Keep CAPTUREBLT for both observations. These five exact
                                // cover pixels already rule out the white source marker.
                                nint src = GetDC(0);
                                Require(src != 0, "screen DC unavailable");
                                try { CheckCoverage(src); }
                                finally { ReleaseDC(0, src); }
                            }
                            void CheckCoverage(nint src)
                            {
                                bool Covered()
                                {
                                    Require(BitBlt(dst, 0, 0, StampWidth, 1, src, point.X, point.Y, 0x40cc0020),
                                        "cover pixels unavailable");
                                    return Solid();
                                }
                                while (!Covered())
                                    Require(clock.ElapsedMilliseconds < 400, "opaque stripe never observed");
                                toOpaque.Add(clock.Elapsed.TotalMilliseconds);
                                clock.Restart();
                                Verify(true, false);
                                Require(WindowFromPoint(new Point(frame.Right - 30, point.Y)) == (enter ? hwnd : front),
                                    "wrong coverage extent");
                                if (level == 125 && late) dispatcher.Invoke(() => FilterCover(layer, cover, true));
                                nint revision = 0;
                                if (change) revision = SendMessage(hwnd, 0x8005, next, sign = -sign);
                                setup.Add(clock.Elapsed.TotalMilliseconds);
                                // Overlap the second pixel verification with the
                                // short hold. Leave the UI thread free to repaint.
                                if (dwell > 2)
                                    while (clock.ElapsedMilliseconds < dwell) Thread.Sleep(1);
                                double start = clock.Elapsed.TotalMilliseconds;
                                Require(Covered(), "cover lost before release");
                                confirmation.Add(clock.Elapsed.TotalMilliseconds - start);
                                while (clock.ElapsedMilliseconds < dwell) Thread.Yield();
                                Verify(true, false);
                                if (change) Require(revision > 0 && SendMessage(hwnd, 0x8006, 0, 0) == revision,
                                    "source paint unfinished at release");
                            }
                            bool unmarked = false, blended = false, captured = false;
                            Stamp? Read()
                            {
                                var sample = ReadStamp(dst, point, sign);
                                if (sample == null && Solid()) return null;
                                // A copy of a gray occluder lifts the fixed black
                                // reference. Recover only a known 25% blend.
                                int black = Channel(9), white = Channel(17);
                                if (sample == null && level == 125 && coverGray == 64 &&
                                    (Math.Abs(black - 16) <= 4 || Math.Abs(black - 32) <= 4) &&
                                    Math.Abs(white - black - 191) <= 8)
                                    sample = new Stamp(Channel(0), white, Channel(sign > 0 ? 24 : 30), Channel(sign > 0 ? 30 : 24));
                                if (sample is not { } s || black < 0 || white < 0 || s.Gray < 0 || s.NewBlack < 0 || s.NewWhite < 0 ||
                                    Math.Abs(s.NewBlack + s.NewWhite - black - white) > 8)
                                {
                                    unmarked = true;
                                    return null;
                                }
                                if (level == 125 && Math.Abs(white - black - 191) <= 8 &&
                                    Math.Abs(s.NewBlack - black) <= 4 && Math.Abs(s.NewWhite - white) <= 4 &&
                                    Math.Abs(s.Gray - ((191 * next + 127) / 255 + black)) <= 4) blended = true;
                                if (protectedPass && s.Near(ExpectedStamp(level, next, next))) captured = true;
                                return s;
                            }
                            void Reveal()
                            {
                                holds.Add(clock.Elapsed.TotalMilliseconds);
                                if (!raise) RequestShow(front, 0);
                                else Require(SetWindowPos(front, hwnd, 0, 0, 0, 0,
                                    NoMove | NoSize | NoActivate | 0x4000), "send cover behind");
                            }
                            var trial = ObserveStamp(hwnd, Read, models, Reveal, ObserveCover);
                            trials.Add(trial);
                            if (change && trial.Wrong) changedWrong++;
                            if (unmarked) invalid++;
                            if (blended) blends++;
                            if (captured) adjustedCapture++;
                            old = next;
                            Verify(false);
                            if (level == 125 && late) FilterCover(layer, cover, false);
                            if (!trial.Settled) break;
                        }
                        int wrong = trials.Count(t => t.Wrong), lost = trials.Count(t => t.Lost);
                        int reverted = trials.Count(t => t.Reverted), unsettled = trials.Count(t => !t.Settled);
                        int onTime = holds.Count(ms => ms <= (dwell == 2 ? 34 : 150));
                        bool partial = invalid > 0 || trials.Count != count || unsettled > 0 || onTime != count;
                        bool error = wrong + lost + reverted + adjustedCapture > 0;
                        string result = partial ? "INCOMPLETE" : error ? "MISMATCH" : "CLEAN";
                        string label = $"{action} level={level} protected={protectedPass} dwell={dwell}";
                        Console.WriteLine($"QUICK-COVER {label} mode={mode} gray={coverGray} result={result} n={trials.Count}/{count} " +
                            $"request-to-opaque={toOpaque.Min():F2}..{toOpaque.Max():F2}ms " +
                            $"setup-max={setup.Max():F2}ms second-read={confirmation.Min():F2}..{confirmation.Max():F2}ms " +
                            $"verified-to-release={holds.Min():F2}..{holds.Max():F2}ms on-time={onTime}/{holds.Count} wrong-first={wrong} " +
                            $"steady-wrong={wrong - changedWrong}/{trials.Count - changed} changed={changed} changed-wrong={changedWrong} " +
                            $"wrong-after-flush={trials.Count(t => t.WrongAfterFlush)} reverted={reverted} lost-marker={lost} " +
                            $"unrecognized={invalid} unsettled={unsettled} blend-seen={blends} captured-adjusted={adjustedCapture} " +
                            $"foreground-sampled={focus != 0} " + string.Join(" ", trials.GroupBy(t => t.First).Select(g => $"{g.Key}={g.Count()}")));
                        // Color alone misses an opaque surface that persists
                        // after reveal. Keep the full interval, including blanks.
                        if (unsettled == 0)
                        {
                            Report($"quick cover {label} release to first marked", trials.Select(t => t.FirstAt).ToList());
                            Report($"quick cover {label} release to correct", trials.Select(t => t.CorrectAt).ToList());
                        }
                        var gaps = trials.Where(t => t.Wrong && t.CorrectAt >= 0 && !t.Lost).Select(t => t.CorrectAt - t.FirstAt).ToList();
                        if (gaps.Count != 0) Report($"quick cover {label} wrong to correct", gaps);
                        groups++;
                        incomplete |= partial;
                        failed |= error;
                    }
                }
                finally
                {
                    if (cover.Alive) PostMessage(cover.Hwnd, 0x10, 0, 0);
                    WaitForTestApp(child);
                }
            }
            Console.WriteLine($"QUICK-COVER SUMMARY groups={groups}/30 failed={failed} incomplete={incomplete}");
            Check(groups == 30 && !incomplete, "complete quick cover measurements");
            if (args.Contains("--strict")) Check(!failed, "no quick cover errors or capture leaks");
        }
        finally { graphics.ReleaseHdc(dst); }
    }

    private static void UncoverTrials(Target target, Point point, Rect frame, Target cover, nint dst)
    {
        nint hwnd = target.Hwnd, front = cover.Hwnd;
        string[] args = Environment.GetCommandLineArgs();
        bool early = args.Contains("--filter"), late = args.Contains("--filter-late");
        bool history = args.Contains("--cover-history");
        Console.WriteLine($"FILTER early={early} late={late} cover={CoverGray}");
        int coverGray = CoverGray;
        int Channel(int x)
        {
            uint c = GetPixel(dst, x, 0);
            if (c == uint.MaxValue) throw new InvalidOperationException("Uncover pixel unavailable");
            int red = (int)(c & 255);
            return c == (uint)red * 0x010101u ? red : -100;
        }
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
                if (level == 125 && early) FilterCover(layer, cover, true);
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

                foreach (string action in history ? new[] { "move" } : new[] { "move", "hide", "behind" })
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
                    void PlaceCover()
                    {
                        Verify(false);
                        if (!Matches()) throw new InvalidOperationException("Unverified prior stamp");
                        if (!SetWindowPos(front, Topmost, frame.Left - 32, frame.Top - 32,
                            frame.Width + 64, frame.Height + 64, NoActivate | Show))
                            throw new InvalidOperationException("Could not position test cover");
                    }
                    if (history)
                    {
                        // The calibration stripe remains unchanged for both
                        // directions and every dwell. Only the cover changes.
                        foreach (int delay in new[] { 0, 35, 120 })
                        {
                            int n = expected == 125 ? 12 : 2;
                            int badFirst = 0, missing = 0, reverted = 0;
                            List<string> signatures = [];
                            string group = $"level={level}% excluded={excluded} delay-ms={delay}";
                            for (int i = 0; i < n; i++)
                            {
                                int previous = i % 2 == 0 ? 40 : 120, latest = 160 - previous;
                                PlaceCover();
                                if (SendMessage(front, SetCoverGray, previous, 0) == 0)
                                    throw new InvalidOperationException("First cover paint request failed");
                                Pump(180);
                                Verify(true);
                                if (level == 125 && late) FilterCover(layer, cover, true);
                                var trial = ObserveHistory(previous, latest, delay, expected, old, sign,
                                    Reveal, group, out string kind);
                                Verify(false);
                                if (level == 125 && late) FilterCover(layer, cover, false);
                                if (!trial.Settled || !Matches()) throw new InvalidOperationException("Unsettled cover history");
                                signatures.Add(kind);
                                if (trial.Wrong) badFirst++;
                                if (trial.Lost) missing++;
                                if (trial.Reverted) reverted++;
                            }
                            Console.WriteLine($"COVER-HISTORY SUMMARY {group} n={n} wrong-first={badFirst} " +
                                $"lost-marker={missing} reverted={reverted} " +
                                string.Join(" ", signatures.GroupBy(x => x).Select(g => $"{g.Key}={g.Count()}")));
                            failed |= badFirst + missing + reverted != 0;
                            if (excluded)
                            {
                                CheckLayer(layer, level, group);
                                Check(badFirst + missing + reverted == 0, "protected history capture kept the original stripe");
                            }
                        }
                        continue;
                    }
                    List<StampTrial> trials = [];
                    int count = excluded ? 2 : 10, blackCopy = 0, doubleCopy = 0, plainCopy = 0;
                    int measured = -1;
                    for (int i = 0; i < count; i++)
                    {
                        PlaceCover();
                        Pump(90);
                        Verify(true);
                        if (level == 125 && late) FilterCover(layer, cover, true);
                        int next = old == 128 ? 96 : 128;
                        sign = -sign;
                        SendMessage(hwnd, 0x8005, next, sign);
                        Pump(100 + i * 7 % 33);
                        Verify(true);
                        if (ReadStamp(dst, point, sign) != null)
                            throw new InvalidOperationException("Opaque cover did not hide the stripe");
                        measured = Channel(0);
                        if (measured != coverGray || Channel(9) != measured || Channel(17) != measured ||
                            Channel(24) != measured || Channel(30) != measured)
                            throw new InvalidOperationException($"Cover gray mismatch, expected {coverGray}, read {measured}");
                        Stamp? first = null;
                        int firstBlack = 0;
                        Stamp? Read()
                        {
                            var sample = ReadStamp(dst, point, sign);
                            // Reuse that BitBlt. A gray 64 copy at alpha 64 lifts the
                            // fixed black mark to 16 or 32 and preserves a 191 gap.
                            if (sample == null && level == 125 && measured != 0)
                            {
                                int black = Channel(9);
                                if (Math.Abs(black - 16) <= 4 || Math.Abs(black - 32) <= 4)
                                {
                                    int white = Channel(17);
                                    if (Math.Abs(white - black - 191) <= 8)
                                        sample = new Stamp(Channel(0), white, Channel(sign > 0 ? 24 : 30),
                                            Channel(sign > 0 ? 30 : 24));
                                }
                            }
                            if (first == null && sample != null)
                            {
                                first = sample;
                                firstBlack = Channel(9);
                            }
                            return sample;
                        }
                        trials.Add(ObserveStamp(hwnd, Read, StampModels(expected, old, next), Reveal));
                        // Report disjoint subsets without changing the shared classification.
                        if (level == 125 && trials[^1].First == StampKind.Unknown && first is { } s)
                        {
                            bool BlendedWith(int solid)
                            {
                                int Mix(int x) => (191 * x + 64 * solid + 127) / 255;
                                return Math.Abs(firstBlack - Mix(0)) <= 4 &&
                                    s.Near(new Stamp(Mix(next), Mix(255), Mix(0), Mix(255)));
                            }
                            if (BlendedWith(0)) blackCopy++;
                            else if (BlendedWith(2 * measured)) doubleCopy++;
                            else if (BlendedWith(measured)) plainCopy++;
                        }
                        old = next;
                        Verify(false);
                        if (level == 125 && late) FilterCover(layer, cover, false);
                        if (!trials[^1].Settled) break;
                    }
                    string label = $"{action} level={level}% excluded={excluded}";
                    int wrong = trials.Count(t => t.Wrong), lost = trials.Count(t => t.Lost);
                    int relapse = trials.Count(t => t.Reverted), unsettled = trials.Count(t => !t.Settled);
                    string kinds = string.Join(" ", trials.GroupBy(t => t.First).Select(g => $"{g.Key}={g.Count()}"));
                    Console.WriteLine($"UNCOVER {label} n={trials.Count}/{count} wrong-first={wrong} " +
                        $"wrong-after-flush={trials.Count(t => t.WrongAfterFlush)} reverted={relapse} lost-marker={lost} " +
                        $"unsettled={unsettled} foreground-sampled={focus != 0} cover-gray={measured} " +
                        $"unknown-black-copy={blackCopy} unknown-double-cover={doubleCopy} unknown-plain-cover={plainCopy} {kinds}");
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

        StampTrial ObserveHistory(int previous, int latest, int delay, int expected, int source, int sign,
            Action reveal, string group, out string kind)
        {
            var correct = ExpectedStamp(expected, source, source);
            var models = new Dictionary<StampKind, Stamp> { [StampKind.Correct] = correct };
            if (expected != 100) models.Add(StampKind.NewBare, ExpectedStamp(100, source, source));
            var clock = new Stopwatch();
            double confirmed = 0, held = 0;
            bool Covered(int gray)
            {
                ReadStripe(dst, point, StampWidth);
                return Channel(0) == gray && Channel(9) == gray && Channel(17) == gray &&
                    Channel(24) == gray && Channel(30) == gray;
            }
            void Change()
            {
                // The reader owns both CAPTUREBLT observations and the move.
                // No dispatcher transfer or extra frame wait after confirmation.
                if (!Covered(previous)) throw new InvalidOperationException("First cover color missing");
                clock.Start();
                if (SendMessage(front, SetCoverGray, latest, 0) == 0)
                    throw new InvalidOperationException("Second cover paint request failed");
                while (!Covered(latest))
                    if (clock.ElapsedMilliseconds > 600) throw new TimeoutException("Second cover color missing");
                confirmed = clock.Elapsed.TotalMilliseconds;
                while (clock.Elapsed.TotalMilliseconds - confirmed < delay) Thread.Sleep(1);
                if (delay != 0 && !Covered(latest)) throw new InvalidOperationException("Second cover color changed");
            }
            Stamp? first = null;
            int reference = -1;
            Stamp? Read()
            {
                // A stale gray raises the black reference above ReadStripe's
                // usual cutoff. Inspect all five cells from that same copy.
                ReadStripe(dst, point, StampWidth);
                int black = Channel(9);
                var s = new Stamp(Channel(0), Channel(17), Channel(sign > 0 ? 24 : 30), Channel(sign > 0 ? 30 : 24));
                if (black == latest && s == new Stamp(latest, latest, latest, latest)) return null;
                if (s.Near(correct) && Math.Abs(black) > 4)
                    throw new InvalidOperationException("Inconsistent fixed and changing black marks");
                if (first == null) { first = s; reference = black; }
                return s;
            }
            var result = ObserveStamp(hwnd, Read, models, () =>
            {
                held = clock.Elapsed.TotalMilliseconds - confirmed;
                reveal();
            }, Change);
            if (first is not { } sample) throw new InvalidOperationException("No stripe after cover move");
            bool Blend(int solid)
            {
                int Mix(int x) => (191 * x + 64 * solid + 127) / 255;
                return Math.Abs(reference - Mix(0)) <= 4 &&
                    sample.Near(new Stamp(Mix(source), Mix(255), Mix(0), Mix(255)));
            }
            kind = result.First != StampKind.Unknown ? result.First.ToString() :
                Blend(2 * previous) ? "Previous" : Blend(2 * latest) ? "Latest" :
                Blend(previous) ? "PreviousPlain" : Blend(latest) ? "LatestPlain" :
                Blend(0) ? "BlackCopy" : "Other";
            Console.WriteLine($"COVER-HISTORY {group} previous={previous} latest={latest} " +
                $"confirmed-ms={confirmed:F2} held-ms={held:F2} first={kind} " +
                $"cells={sample.Gray},{reference},{sample.White},{sample.NewBlack},{sample.NewWhite} " +
                $"first-ms={result.FirstAt:F2} correct-ms={result.CorrectAt:F2} settled={result.Settled}");
            return result;
        }
    }
}
