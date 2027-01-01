using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    // --probe --stamp uses only the disposable latency fixture. The last
    // two cells are ordered by their NEW polarity, independent of the trial.
    private const int StampWidth = 31;
    private readonly record struct Stamp(int Gray, int White, int NewBlack, int NewWhite)
    {
        public bool Near(Stamp other, int tolerance = 4) =>
            Math.Abs(Gray - other.Gray) <= tolerance && Math.Abs(White - other.White) <= tolerance &&
            Math.Abs(NewBlack - other.NewBlack) <= tolerance && Math.Abs(NewWhite - other.NewWhite) <= tolerance;
    }

    private static Stamp? ReadStamp(nint dst, Point point, int sign)
    {
        // One BitBlt for gray, fixed references and BOTH changing cells.
        if (ReadStripe(dst, point, StampWidth) < 0) return null;
        int Channel(int x)
        {
            uint c = GetPixel(dst, x, 0);
            if (c == uint.MaxValue) throw new InvalidOperationException("Stamp pixel unavailable");
            int red = (int)(c & 255);
            return Math.Abs(red - (int)(c >> 8 & 255)) <= 4 && Math.Abs(red - (int)(c >> 16 & 255)) <= 4
                ? red : -100;
        }
        int white = Channel(17);
        if (Channel(9) < 0 || white < 110) return null;
        return new Stamp(Channel(0), white, Channel(sign > 0 ? 24 : 30), Channel(sign > 0 ? 30 : 24));
    }

    // Derive the signatures independently of the tested renderer. A 50%
    // black shade uses alpha 128. At 125% the enhanced copy has alpha 64.
    private static Stamp ExpectedStamp(int level, int source, int copy, bool oldSource = false, bool oldCopy = false)
    {
        int Mix(int x, int y) => level switch
        {
            50 => (127 * x + 127) / 255,
            100 => x,
            125 => (191 * x + 64 * Math.Min(255, 2 * y) + 127) / 255,
            _ => throw new ArgumentOutOfRangeException(nameof(level))
        };
        return new(Mix(source, copy), Mix(255, 255), Mix(oldSource ? 255 : 0, oldCopy ? 255 : 0),
            Mix(oldSource ? 0 : 255, oldCopy ? 0 : 255));
    }

    private enum StampKind { Missing, Correct, OldBare, NewBare, OldAdjusted, NewWithOldCopy, OldWithNewCopy, Unknown }

    private static Dictionary<StampKind, Stamp> StampModels(int level, int old, int next)
    {
        var models = new Dictionary<StampKind, Stamp>
        {
            [StampKind.Correct] = ExpectedStamp(level, next, next),
            [StampKind.OldBare] = ExpectedStamp(100, old, old, true)
        };
        if (level != 100)
        {
            models.Add(StampKind.NewBare, ExpectedStamp(100, next, next));
            models.Add(StampKind.OldAdjusted, ExpectedStamp(level, old, old, true, true));
        }
        if (level == 125)
        {
            // 64 -> 128 can give gray 128 with OR without a stale copy.
            // The mixed pair is 64/191, while the bare pair is 0/255.
            models.Add(StampKind.NewWithOldCopy, ExpectedStamp(level, next, old, false, true));
            models.Add(StampKind.OldWithNewCopy, ExpectedStamp(level, old, next, true, false));
        }
        foreach (var a in models)
            foreach (var b in models)
                if (a.Key != b.Key && a.Value.Near(b.Value, 8))
                    throw new InvalidOperationException($"Overlapping stamp signatures {a.Key} and {b.Key}");
        return models;
    }

    private sealed class StampTrial
    {
        public StampKind First;
        public int FirstGray;
        public double FirstAt = -1, CorrectAt = -1;
        public bool Lost, Reverted, Settled, WrongAfterFlush, SameAfterFlush, MixedAtBareGray;
        public bool Wrong => First is not (StampKind.Correct or StampKind.Missing);
    }

    private static StampTrial ObserveStamp(nint hwnd, Func<Stamp?> read, Dictionary<StampKind, Stamp> models,
        Action? trigger = null, Action? prepareOnReader = null)
    {
        var trial = new StampTrial();
        var expected = models[StampKind.Correct];
        StampKind Classify(Stamp sample)
        {
            foreach (var pair in models)
                if (sample.Near(pair.Value)) return pair.Key;
            return StampKind.Unknown;
        }
        ReadOnRestore(hwnd, watch =>
        {
            Task? boundary = null;
            double stable = -1;
            int tail = 0;
            while (watch.ElapsedMilliseconds < 1500)
            {
                // A late worker can undercount persistence. Only count a
                // read STARTED after DwmFlush returned, with no intervening
                // correct or missing sample. Keep polling while it waits.
                bool after = boundary?.IsCompletedSuccessfully == true;
                if (read() is not { } sample)
                {
                    if (trial.FirstAt >= 0) trial.Lost = true;
                    stable = -1;
                    continue;
                }
                double now = watch.Elapsed.TotalMilliseconds;
                if (trial.FirstAt < 0)
                {
                    trial.FirstAt = now;
                    trial.First = Classify(sample);
                    trial.FirstGray = sample.Gray;
                    trial.MixedAtBareGray = trial.First == StampKind.NewWithOldCopy &&
                        Math.Abs(sample.Gray - models[StampKind.NewBare].Gray) <= 4;
                    if (trial.Wrong) boundary = Task.Run(WaitForComposition);
                }
                if (!sample.Near(expected))
                {
                    if (trial.CorrectAt >= 0) trial.Reverted = true;
                    else if (after && !trial.Lost && !trial.WrongAfterFlush)
                    {
                        trial.WrongAfterFlush = true;
                        trial.SameAfterFlush = trial.First != StampKind.Unknown && Classify(sample) == trial.First;
                    }
                    stable = -1;
                    continue;
                }
                if (trial.CorrectAt < 0) trial.CorrectAt = now;
                if (stable < 0) { stable = now; tail = 0; }
                else if (++tail >= 3 && now - stable >= 50) { trial.Settled = true; break; }
                WaitForComposition();
            }
            boundary?.GetAwaiter().GetResult();
        }, trigger, prepareOnReader);
        return trial;
    }

    private static void ProbeStamp(Target target, Point point, bool strict, bool awaitPaint)
    {
        using var controller = new Brightness(_ => true);
        controller.Prepare();
        using var image = new System.Drawing.Bitmap(StampWidth, 1);
        using var graphics = System.Drawing.Graphics.FromImage(image);
        nint dst = graphics.GetHdc(), hwnd = target.Hwnd;
        int[] colors = ProbeColors();
        bool incomplete = false, failed = false;
        try
        {
            foreach (int level in new[] { 50, 100, 125 })
            {
                controller.Set(target, level);
                Pump(300);
                bool Applied() => target.Alive && !IsIconic(hwnd) && IsWindowVisible(hwnd) &&
                    controller.Level(target) == level && (level == 100
                    ? controller.Overlay(target) == 0 : IsWindowVisible(controller.Overlay(target)));
                bool Match(int gray, int polarity) => ReadStamp(dst, point, polarity) is { } stripe &&
                    stripe.Near(ExpectedStamp(level, gray, gray), level == 100 ? 2 : 4);
                foreach (int polarity in new[] { -1, 1 })
                    foreach (int gray in new[] { 64, 80, 96, 112, 128 })
                    {
                        var calibration = SendMessage(hwnd, 0x8005, gray, polarity);
                        Pump(150);
                        if (awaitPaint && (calibration <= 0 || SendMessage(hwnd, 0x8006, 0, 0) != calibration))
                            throw new InvalidOperationException("STAMP missing visible fixture paint acknowledgment");
                        if (!Applied() || !Match(gray, polarity))
                            throw new InvalidOperationException($"STAMP INCONCLUSIVE calibration {level}% gray={gray} sign={polarity}");
                    }
                Console.WriteLine($"STAMP calibrated {level}% both polarities, five grays");
                int old = 128, sign = 1;
                List<StampTrial> trials = [];
                int acknowledged = 0, ackWrong = 0, otherWrong = 0;
                double waited = 0;
                foreach (int next in colors)
                {
                    // Do not attribute a stale copy to an unverified prior state.
                    if (!Applied() || !Match(old, sign)) break;
                    var models = StampModels(level, old, next);
                    RequestShow(hwnd, 6);
                    SpinUntil(() => IsIconic(hwnd) && !IsWindowVisible(controller.Overlay(target)), "stamp minimize");
                    Pump(30);
                    if (ReadStamp(dst, point, sign) != null)
                        throw new InvalidOperationException("STAMP INCONCLUSIVE marked stripe visible while minimized");
                    sign = -sign;
                    var revision = SendMessage(hwnd, 0x8005, next, sign);
                    bool confirmed = false;
                    if (awaitPaint)
                    {
                        // Only the synthetic target can acknowledge its own paint. Minimized
                        // windows may not paint. Count missed acknowledgments and keep the trial.
                        var wait = Stopwatch.StartNew();
                        while (revision > 0 && wait.ElapsedMilliseconds < 45)
                        {
                            if (SendMessage(hwnd, 0x8006, 0, 0) == revision) { acknowledged++; confirmed = true; break; }
                            System.Threading.Thread.Sleep(1);
                        }
                        waited += wait.Elapsed.TotalMilliseconds;
                    }
                    trials.Add(ObserveStamp(hwnd, () => ReadStamp(dst, point, sign), models));
                    if (awaitPaint && trials[^1].Wrong)
                    {
                        if (confirmed) ackWrong++;
                        else otherWrong++;
                    }
                    old = next;
                    Pump(16);
                }
                if (awaitPaint)
                    Console.WriteLine($"SOURCE-PAINT {level}% acknowledged={acknowledged}/{trials.Count} total-wait-ms={waited:F2} " +
                        $"ack-wrong={ackWrong}/{acknowledged} unconfirmed-wrong={otherWrong}/{trials.Count - acknowledged}");
                int wrong = trials.Count(t => t.Wrong);
                int reverted = trials.Count(t => t.Reverted), lost = trials.Count(t => t.Lost);
                int unsettled = trials.Count(t => !t.Settled);
                bool final = Applied() && Match(old, sign);
                bool complete = trials.Count == colors.Length && unsettled == 0 && final;
                bool error = wrong > 0 || reverted > 0 || lost > 0;
                string result = !complete ? "INCOMPLETE" : error ? "MISMATCH" : "CLEAN";
                // Unknown means the fixed marks were present and the first
                // sample was wrong, but no modeled mechanism explains it.
                Console.WriteLine($"STAMP {level}% changed result={result} n={trials.Count}/{colors.Length} wrong-first={wrong} " +
                    $"unknown-first={trials.Count(t => t.First == StampKind.Unknown)} missing-first={trials.Count(t => t.First == StampKind.Missing)} " +
                    $"mixed-at-bare-gray={trials.Count(t => t.MixedAtBareGray)} " +
                    $"wrong-after-flush={trials.Count(t => t.WrongAfterFlush)} reverted={reverted} lost-marker={lost} unsettled={unsettled} final={final}");
                foreach (var group in trials.GroupBy(t => t.First).OrderBy(g => g.Key))
                {
                    string grays = group.Key is StampKind.Missing or StampKind.Unknown ? "unclassified" :
                        string.Join(",", group.GroupBy(t => t.FirstGray).OrderBy(g => g.Key).Select(g => $"{g.Key}x{g.Count()}"));
                    Console.WriteLine($"STAMP-FIRST {level}% {group.Key} n={group.Count()} gray={grays} " +
                        $"wrong-after-flush={group.Count(t => t.WrongAfterFlush)} same-kind-after-flush={group.Count(t => t.SameAfterFlush)}");
                    if (group.First().Wrong)
                        Timing($"{group.Key} to correct", group.Where(t => t.CorrectAt >= 0 && !t.Lost)
                            .Select(t => t.CorrectAt - t.FirstAt));
                }
                void Timing(string label, IEnumerable<double> values)
                {
                    var times = values.ToList();
                    if (times.Count > 0) Report($"stamp {level}% {label}", times);
                }
                Timing("restore to first marked", trials.Where(t => t.FirstAt >= 0).Select(t => t.FirstAt));
                Timing("restore to first correct", trials.Where(t => t.CorrectAt >= 0).Select(t => t.CorrectAt));
                Timing("wrong first to correct", trials.Where(t => t.Wrong && t.CorrectAt >= 0 && !t.Lost)
                    .Select(t => t.CorrectAt - t.FirstAt));
                incomplete |= !complete;
                failed |= error;
                controller.Reset();
            }
            Check(!incomplete, "all stamp trials completed with a stable marked tail");
            if (strict) Check(!failed, "all first stamps correct without regression or lost markers");
        }
        finally { graphics.ReleaseHdc(dst); }
    }
}
