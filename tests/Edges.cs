using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    [DllImport("user32.dll")] private static extern uint GetGuiResources(nint process, uint flag);
    [DllImport("gdi32.dll")] private static extern bool PtInRegion(nint region, int x, int y);
    private static readonly List<string> EdgeFailures = new();
    private static int _edges;

    private static void Expect(bool success, string name)
    {
        _edges++;
        if (!success) EdgeFailures.Add(name);
        Console.WriteLine((success ? "PASS " : "FAIL ") + name);
    }

    private static void HostedWindowEdges()
    {
        const string hostPath = @"C:\Windows\System32\ApplicationFrameHost.exe";
        const string playerPath = @"C:\Apps\Microsoft.Media.Player.exe";
        var apps = new Dictionary<uint, (string Name, string? Path)>
        {
            [10] = ("Windows", hostPath),
            [20] = ("Media Player", playerPath),
            [30] = ("Other", @"C:\Apps\Other.exe")
        };
        var frame = new Target(1, 10, 11);
        var sibling = new Target(2, 10, 12);
        var content = new Target(3, 20, 21);
        var player = WindowCatalog.Describe(frame, "Track", content, apps);
        Expect(player == new WindowItem(frame, "Track", "Media Player", playerPath, content),
            "hosted player keeps the frame target and title with player metadata");
        var other = new Target(4, 30, 31);
        Expect(WindowCatalog.Describe(sibling, "Other", other, apps) ==
            new WindowItem(sibling, "Other", "Windows", hostPath, other),
            "another frame in the same host process does not inherit player metadata");
        Expect(WindowCatalog.Describe(frame, "Track", default, apps) ==
            new WindowItem(frame, "Track", "Windows", hostPath),
            "missing player child restores host metadata");
        Expect(WindowCatalog.AcceptsClass("ApplicationFrameWindow", 0) &&
            !WindowCatalog.AcceptsClass("Windows.UI.Core.CoreWindow", ExAppWindow),
            "only the outer application frame is eligible for adjustment");
    }

    private static void Edges()
    {
        SettingsEdges();
        PlacementEdges();
        HostedWindowEdges();
        var bad = new Target((nint)(-12345), 0, 0);
        Expect(!bad.Alive, "reject stale handle with no owner");
        using var brightness = new Brightness();
        brightness.Set(bad, 20);
        Expect(brightness.Count == 0, "invalid target creates no native state");
        brightness.Reset();
        var work = Monitor(MonitorFromPoint(new Point(0, 0), 2)).Work;
        int x = work.Left + 40, y = work.Top + 60;
        using var a = new Sample(x, y, "Same title");
        using var b = new Sample(x + 155, y + 10, "Same title");
        var t = new Target(a.Handle, (uint)Environment.ProcessId, GetWindowThreadProcessId(a.Handle, out _));
        var other = new Target(b.Handle, t.Pid, t.ThreadId);
        Expect(t.Alive && !new Target(t.Hwnd, t.Pid + 1, t.ThreadId).Alive, "reused handle with different PID");
        Expect(!new Target(t.Hwnd, t.Pid, t.ThreadId + 1).Alive, "reused handle with different thread");
        Expect(WindowCatalog.Identify(t.Hwnd) == default, "exclude own windows");
        Expect(!WindowCatalog.AcceptsClass("sHeLl_TrAyWnD", 0) &&
            !WindowCatalog.AcceptsClass("ProgmanXYZ".AsSpan(0, 7), ExAppWindow) &&
            WindowCatalog.AcceptsClass("ProgmanXYZ", 0), "class filter uses only the returned characters and ignores case");
        Expect(WindowCatalog.AcceptsClass("EVA_Chat", ExToolWindow) &&
            !WindowCatalog.AcceptsClass("eva_Chat", ExToolWindow) &&
            !WindowCatalog.AcceptsClass("Tool", ExToolWindow) &&
            WindowCatalog.AcceptsClass("Tool", ExToolWindow | ExAppWindow), "tool window and chat class rules");
        brightness.Set(t, -1);
        Expect(brightness.Level(t) == 10, "lower limit");
        nint handle = brightness.Overlay(t);
        brightness.Set(t, 10);
        Expect(handle == brightness.Overlay(t) && brightness.Count == 1, "idempotent set");
        brightness.Set(t, int.MaxValue);
        Expect(brightness.Level(t) == 150, "upper limit clamps to the brightest adjustment");
        brightness.Set(t, 100);
        Expect(!IsWindow(handle) && brightness.Count == 0, "return to 100 percent frees layer");
        brightness.Set(t, 60);
        brightness.Set(other, 40);
        Expect(brightness.Count == 2 && brightness.Level(t) == 60 && brightness.Level(other) == 40, "identical window titles");
        a.Hide();
        brightness.Refresh();
        Expect(!IsWindowVisible(brightness.Overlay(t)) && brightness.Level(t) == 60, "hide preserves value");
        a.Show();
        brightness.Refresh();
        Expect(IsWindowVisible(brightness.Overlay(t)), "show restores overlay");
        brightness.SetPaused(true);
        brightness.SetPaused(true);
        Expect(!IsWindowVisible(brightness.Overlay(t)) && !IsWindowVisible(brightness.Overlay(other)), "double pause");
        b.Close();
        brightness.Refresh();
        Expect(!other.Alive && brightness.Count == 1 && brightness.Paused, "destroy during pause");
        brightness.Set(other, 15);
        Expect(brightness.Count == 1, "stale command after close");
        brightness.SetPaused(false);
        Expect(brightness.Level(t) == 60 && IsWindowVisible(brightness.Overlay(t)), "resume after target loss");
        SetWindowPos(a.Handle, Topmost, 0, 0, 0, 0, NoSize | NoMove | NoActivate);
        brightness.Refresh();
        Expect((ExStyle(a.Handle) & ExTopmost) == (ExStyle(brightness.Overlay(t)) & ExTopmost),
            "owned tool window follows actual stacking even if promotion is refused");
        SetWindowPos(a.Handle, NotTopmost, 0, 0, 0, 0, NoSize | NoMove | NoActivate);
        // An ownerless native popup avoids the hidden owner that WinForms creates
        // for a tool window. Verify the target's actual state before the shade's.
        nint popup = CreateWindowEx(ExTopmost, "STATIC", "Topmost sample", 0x80000000,
            x, y, 128, 90, 0, 0, GetModuleHandle(null), 0);
        var popTarget = new Target(popup, t.Pid, GetWindowThreadProcessId(popup, out _));
        try
        {
            ShowWindow(popup, 4);
            brightness.Set(popTarget, 60);
            Console.WriteLine($"Initial native popup {ExStyle(popup):X}, shade {ExStyle(brightness.Overlay(popTarget)):X}");
            Expect((ExStyle(popup) & ExTopmost) != 0 && (ExStyle(brightness.Overlay(popTarget)) & ExTopmost) != 0,
                "initial topmost target and shade");
            foreach (var band in new[] { NotTopmost, Topmost })
            {
                SetWindowPos(popup, band, 0, 0, 0, 0, NoSize | NoMove | NoActivate);
                Pump(360);
                brightness.Refresh();
                bool expected = band == Topmost;
                Console.WriteLine($"Band {band} target={ExStyle(popup):X}, overlay={ExStyle(brightness.Overlay(popTarget)):X}");
                Expect(((ExStyle(popup) & ExTopmost) != 0) == expected &&
                    ((ExStyle(brightness.Overlay(popTarget)) & ExTopmost) != 0) == expected,
                    expected ? "promote with topmost target" : "demote with ordinary target");
            }
        }
        finally
        {
            brightness.Set(popTarget, 100);
            DestroyWindow(popup);
        }
        for (int i = 0; i < 25; i++)
        {
            a.SetBounds(x + i, y + i, 230 + i, 147 + i);
            brightness.Set(t, 10 + i % 18 * 5);
        }
        Pump(450);
        GetWindowRect(brightness.Overlay(t), out var rect);
        Expect(Frame(t.Hwnd) == rect, "move and resize burst with missed events");
        a.SetBounds(-30000, -30000, 260, 160);
        brightness.Refresh();
        Expect(!IsWindowVisible(brightness.Overlay(t)), "fully off display");
        a.SetBounds(x, y, 260, 160);
        brightness.Refresh();
        Expect(IsWindowVisible(brightness.Overlay(t)), "return from off display");
        SetWindowRgn(a.Handle, CreateRectRgn(0, 0, 80, 100), true);
        nint shape = CreateRectRgn(0, 0, 0, 0);
        try
        {
            brightness.Set(t, 65);
            Expect(GetWindowRgn(brightness.Overlay(t), shape) > 1 &&
                PtInRegion(shape, 12, 12) && !PtInRegion(shape, 120, 80), "clip a changed region on the next input before repair");
            brightness.Refresh();
            GetWindowRgn(brightness.Overlay(t), shape);
            Expect(PtInRegion(shape, 12, 12) && !PtInRegion(shape, 120, 80), "custom shape change without resize");
            SetWindowRgn(a.Handle, CreateRectRgn(0, 0, 0, 0), true);
            brightness.Set(t, 60);
            Expect(!IsWindowVisible(brightness.Overlay(t)) || GetWindowRgn(brightness.Overlay(t), shape) == 1,
                "clip an empty region on the next input before repair");
            brightness.Refresh();
            Expect(!IsWindowVisible(brightness.Overlay(t)) || GetWindowRgn(brightness.Overlay(t), shape) == 1, "empty region never darkens the desktop");
            SetWindowRgn(a.Handle, 0, true);
            brightness.Set(t, 55);
            Expect(IsWindowVisible(brightness.Overlay(t)) &&
                (GetWindowRgn(brightness.Overlay(t), shape) == 0 || PtInRegion(shape, 120, 80)),
                "restore the full region on the next input before repair");
            brightness.Refresh();
            Expect(IsWindowVisible(brightness.Overlay(t)) &&
                (GetWindowRgn(brightness.Overlay(t), shape) == 0 || PtInRegion(shape, 120, 80)), "restore rectangular shape");
        }
        finally { DeleteObject(shape); }
        brightness.Set(t, 65);
        nint lost = brightness.Overlay(t);
        DestroyWindow(lost);
        Pump(480);
        Expect(IsWindowVisible(brightness.Overlay(t)) && brightness.Level(t) == 65, "timer repairs a lost native overlay");
        brightness.Reset();
        var beforeUser = GetGuiResources(Process.GetCurrentProcess().Handle, 1);
        var beforeGdi = GetGuiResources(Process.GetCurrentProcess().Handle, 0);
        a.Hide();
        bool clean = true;
        for (int i = 0; i < 120; i++)
        {
            brightness.Set(t, 15 + i % 17 * 5);
            nint h = brightness.Overlay(t);
            brightness.Set(t, 100);
            clean &= !IsWindow(h) && brightness.Count == 0;
        }
        Pump();
        Expect(clean, "120 create/reset cycles release every overlay");
        var userDelta = (long)GetGuiResources(Process.GetCurrentProcess().Handle, 1) - beforeUser;
        var gdiDelta = (long)GetGuiResources(Process.GetCurrentProcess().Handle, 0) - beforeGdi;
        Expect(userDelta < 6 && gdiDelta < 6, $"GUI resource growth after churn (USER {userDelta}, GDI {gdiDelta})");
        brightness.SetPaused(true);
        brightness.Reset();
        brightness.Reset();
        Expect(!brightness.Paused && brightness.Count == 0, "double reset when paused");
        RestoreRetryEdges(x, y);
        OcclusionFailureEdges(x, y);
        Console.WriteLine($"Edge cases: {_edges - EdgeFailures.Count}/{_edges} passed");
        if (EdgeFailures.Count > 0) throw new InvalidOperationException(string.Join(" | ", EdgeFailures));
    }

    private static void OcclusionFailureEdges(int x, int y)
    {
        // Model the interval between a failed paint and the next repair tick.
        // A user reset in that interval must not return the failed host to the pool.
        using var sample = new Sample(x, y, "Filter recovery");
        using var controller = new Brightness();
        var t = new Target(sample.Handle, (uint)Environment.ProcessId,
            GetWindowThreadProcessId(sample.Handle, out _));
        controller.Prepare();
        foreach (bool reset in new[] { true, false })
        {
            controller.Set(t, 125);
            nint host = controller.Overlay(t);
            nint child = ChildOfLayer(host, 0, "Magnifier", null);
            var filter = System.Windows.Forms.NativeWindow.FromHandle(child);
            var flag = filter?.GetType().GetField("_failed",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            if (host == 0 || child == 0 || flag == null) throw new InvalidOperationException("Missing paint filter");
            flag.SetValue(filter, true);
            ShowWindow(host, 0);
            if (reset) controller.Set(t, 100);
            else controller.Refresh();
            Expect(!IsWindow(host) && controller.Level(t) == 100 && (reset || controller.Warning.Length > 0),
                $"failed paint host discarded reset={reset}");
            controller.Set(t, 125);
            var next = controller.Overlay(t);
            Expect(controller.Warning.Length == 0 && IsWindowVisible(next) &&
                GetWindowDisplayAffinity(next, out uint mode) && mode == ExcludeFromCapture,
                $"fresh protected layer after filter failure reset={reset}");
        }
    }

    private static void RestoreRetryEdges(int x, int y)
    {
        // Own-process events are skipped. Simulate just one global sweep, then
        // move again without delivering a location event or calling Refresh.
        using var sample = new Sample(x, y, "Restore retry");
        nint h = sample.Handle;
        var target = new Target(h, (uint)Environment.ProcessId, GetWindowThreadProcessId(h, out _));
        int disable = 1;
        DwmSetWindowAttribute(h, 3, ref disable, sizeof(int));
        void Place(int d)
        {
            if (!SetWindowPos(h, Topmost, x + d, y + d, 220 + d, 125 + d, NoActivate | Show))
                throw new InvalidOperationException("Could not place the restore retry sample");
        }
        long heartbeat = 0, request = 0, first = 0;
        bool checkedVisible = false, deny = false;
        using var b = new Brightness(handle =>
        {
            long now = Stopwatch.GetTimestamp();
            if (request == 0) heartbeat = now;
            else if (first == 0) { first = now; checkedVisible = IsWindowVisible(handle); }
            return !deny && ExcludeOwnLayer(handle);
        });
        foreach (string mode in new[] { "hide", "minimize", "pause", "reset", "deny" })
        {
            b.Reset();
            request = first = 0;
            checkedVisible = deny = false;
            Place(0);
            nint focus = GetForegroundWindow();
            b.Set(target, 125);
            nint layer = b.Overlay(target);
            bool Aligned() => b.Level(target) == 125 && b.Overlay(target) == layer &&
                IsWindowVisible(layer) && IsWindowVisible(GetWindow(layer, 5)) && GetWindow(h, Prev) == layer &&
                GetWindowRect(layer, out var r) && r == Frame(h) && WindowFromPoint(new Point(r.Left + 40, r.Top + 40)) == h &&
                GetWindowDisplayAffinity(layer, out uint mask) && mask == ExcludeFromCapture &&
                GetLayeredWindowAttributes(layer, out _, out byte alpha, out uint flags) && (flags & 2) != 0 &&
                alpha == Shade.Alpha(125) && b.Warning.Length == 0;
            Check(Aligned(), $"retry {mode} protected initial layer");
            // Synchronize with a real 260 ms repair. Time the next protection
            // check before Follow, independently of the cost of resizing.
            heartbeat = 0;
            SpinUntil(() => heartbeat != 0, $"retry {mode} initial repair");
            long repaired = heartbeat;
            Rect old = Frame(h);
            ShowWindow(h, mode == "minimize" ? 7 : 0);
            b.Refresh(checkClip: false);
            Check(!IsWindowVisible(layer), $"retry {mode} hidden before restore");
            ShowWindow(h, 4);
            Place(24);
            Rect transient = Frame(h);
            Check(!IsIconic(h) && IsWindowVisible(h) && transient != old, $"retry {mode} changed bounds");
            request = Stopwatch.GetTimestamp();
            b.Refresh(checkClip: false);
            bool deferred = !IsWindowVisible(layer) && first == 0 && b.Overlay(target) == layer &&
                GetWindowDisplayAffinity(layer, out uint hiddenMask) && hiddenMask == ExcludeFromCapture;
            Expect(deferred, $"retry {mode} skipped transient bounds {transient}, visible={IsWindowVisible(layer)}");
            if (!deferred) continue;
            deny = mode == "deny";
            Place(48);
            Check(Frame(h) != transient, $"retry {mode} final bounds changed");
            if (mode is "pause" or "reset")
            {
                if (mode == "pause") b.SetPaused(true); else b.Reset();
                DispatchFor(TimeSpan.FromMilliseconds(80));
                Expect(first == 0 && !IsWindowVisible(layer) && (mode == "pause"
                    ? b.Paused && b.Level(target) == 125 : b.Count == 0 && !IsWindow(layer)),
                    $"retry {mode} cancelled pending show");
                if (mode == "pause") b.SetPaused(false);
            }
            else
            {
                SpinUntil(() => first != 0, $"retry {mode} missing protection check");
                double ms = Stopwatch.GetElapsedTime(request, first).TotalMilliseconds;
                double sinceRepair = Stopwatch.GetElapsedTime(repaired, first).TotalMilliseconds;
                Expect(!checkedVisible && sinceRepair < 230,
                    $"retry {mode} checked while hidden after {ms:F2} ms, {sinceRepair:F2} ms since repair");
            }
            bool ok = mode switch
            {
                "deny" => !IsWindow(layer) && b.Count == 0 && b.Level(target) == 100 && b.Warning.Contains("capture"),
                "reset" => b.Count == 0 && b.Level(target) == 100 && !IsWindow(layer),
                _ => !b.Paused && first != 0 && !checkedVisible && Aligned()
            };
            Expect(ok && GetForegroundWindow() == focus, $"retry {mode} result level={b.Level(target)} " +
                $"visible={IsWindowVisible(layer)} focus={GetForegroundWindow() == focus} warning={b.Warning}");
        }
    }

    private static void PlacementEdges()
    {
        var left = new Rect(-1920, -140, 0, 900);
        var standard = PanelPlacement.Fit(left, null, 1, 432);
        Expect(standard == new Rect(-422, 456, -12, 888), "secondary display with negative coordinates");
        Expect(PanelPlacement.Fit(left, null, 0, 432) == standard, "unknown DPI defaults to 100 percent");
        var settings = PanelPlacement.Fit(left, standard, 1, 548);
        Expect(settings.Left == standard.Left && settings.Bottom == standard.Bottom && settings.Height == 548,
            "opening settings keeps the lower edge anchored");
        var tiny = new Rect(4, 5, 580, 395);
        var small = PanelPlacement.Fit(tiny, null, 3, 608);
        Expect(tiny.Intersect(small) == small && small.Width > 0 && small.Height > 0, "small work area at 300 percent");
        var detached = PanelPlacement.Fit(left, new Rect(3000, 1800, 3512, 2340), 1.25, 432);
        Expect(left.Intersect(detached) == detached && detached.Height == 540, "detached monitor at 125 percent");
        var clipped = PanelPlacement.Fit(left, new Rect(-2050, -300, -1700, 160), 2, 608);
        Expect(left.Intersect(clipped) == clipped && clipped.Width == 820, "partially offscreen after scale change");
        var fallback = PanelPlacement.WorkArea(0);
        Expect(fallback.Width > 0 && fallback.Height > 0, "invalid monitor falls back to the primary work area");
    }

    private static void SettingsEdges()
    {
        var folder = Directory.CreateTempSubdirectory("Dimmer-settings-");
        string file = Path.Combine(folder.FullName, "prefs.json");
        try
        {
            Expect(Settings.Load(file).Wheel == Mods.CtrlShift, "first run without settings");
            foreach (var pair in new Dictionary<string, string>
            {
                ["empty"] = "", ["truncated"] = "{\"Wheel\":", ["null"] = "null", ["array"] = "[1,2]",
                ["string value"] = "{\"Wheel\":\"None\"}", ["negative enum"] = "{\"Wheel\":-1}",
                ["unsupported flags"] = "{\"Wheel\":7}", ["huge number"] = "{\"Wheel\":99999999999999999999}"
            })
            {
                File.WriteAllText(file, pair.Value);
                var settings = Settings.Load(file);
                Expect(settings.Wheel == Mods.CtrlShift && settings.Keys == Mods.CtrlAlt, "safe defaults for " + pair.Key);
            }
            File.WriteAllText(file, "{\"Theme\":88,\"Wheel\":0,\"Keys\":0,\"ShowLevel\":false}");
            Expect(Settings.Load(file) is { Theme: Appearance.System, Wheel: Mods.None, Keys: Mods.None, ShowLevel: false }, "invalid theme preserves disabled shortcuts");
            File.WriteAllText(file, "{\"Wheel\":\"broken\",\"Keys\":0,\"Theme\":2}");
            Expect(Settings.Load(file) is { Wheel: Mods.CtrlShift, Keys: Mods.None, Theme: Appearance.Dark }, "invalid mouse setting preserves valid keys and theme");
            File.WriteAllText(file, "{\"FutureOption\":true,\"Keys\":0}");
            Expect(Settings.Load(file).Keys == Mods.None, "unknown future fields ignored");
            File.WriteAllText(file, "{\"Keys\":0}" + new string(' ', 65536));
            Expect(Settings.Load(file).Keys == Mods.CtrlAlt, "oversized settings ignored");
            var prefs = new Settings { Wheel = Mods.CtrlAlt };
            Expect(!prefs.Save(Path.Combine(file, "prefs.json")), "unwritable settings directory");
            Expect(!Settings.SetAtLogin(true, Path.Combine(file, "wrong.lnk")), "unwritable startup folder");
            Expect(prefs.Save(file), "successful save after previous failure");
            using (var locked = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Expect(Settings.Load(file).Wheel == Mods.CtrlShift, "locked settings use defaults");
                Expect(!new Settings().Save(file), "locked preferences do not report success");
            }
            Expect(Settings.Load(file).Wheel == Mods.CtrlAlt, "failed write preserves old preferences");
            Expect(folder.GetFiles().Length == 1, "failed write leaves no temporary files");
        }
        finally
        {
            File.Delete(file);
            File.Delete(file + ".tmp");
            if (folder.GetFileSystemInfos().Length == 0) folder.Delete();
        }
    }
}
