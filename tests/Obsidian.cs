using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    private static void Obsidian()
    {
        string? executable = new[] {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Obsidian\Obsidian.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Obsidian\Obsidian.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Obsidian\Obsidian.exe")
        }.FirstOrDefault(File.Exists);
        if (executable == null || Process.GetProcessesByName("Obsidian").Length != 0)
        {
            Console.WriteLine("SKIP Obsidian (unavailable or already open)");
            return;
        }
        Console.WriteLine("Obsidian " + FileVersionInfo.GetVersionInfo(executable).ProductVersion);
        var folder = Directory.CreateTempSubdirectory("WindowDimmer-Notes-");
        string name = "DimmerVault-" + Guid.NewGuid().ToString("N")[..8];
        string vault = Path.Combine(folder.FullName, name);
        string roaming = Path.Combine(folder.FullName, "Roaming");
        string profile = Path.Combine(roaming, "obsidian");
        string config = Path.Combine(vault, ".obsidian");
        Directory.CreateDirectory(config);
        Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(vault, "DimmerMain.md"), "# Main note\n\nFirst document");
        File.WriteAllText(Path.Combine(vault, "DimmerOther.md"), "# Second note\n\nSeparate window");
        string vaultId = Guid.NewGuid().ToString("N")[..16];
        File.WriteAllText(Path.Combine(profile, vaultId + ".json"), "{}");
        File.WriteAllText(Path.Combine(profile, "obsidian.json"), JsonSerializer.Serialize(new
        {
            updateDisabled = true,
            vaults = new Dictionary<string, object> {
                [vaultId] = new {path = vault, ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), open = true}
            }
        }));
        static string Id() => Guid.NewGuid().ToString("N")[..16];
        static object Group(string note, string id) => new
        {
            id = Id(), type = "tabs", children = new[] { new
            {
                id, type = "leaf", state = new { type = "markdown", title = note, icon = "lucide-file",
                    state = new { file = note + ".md", mode = "source", source = false } }
            } }
        };
        string active = Id();
        File.WriteAllText(Path.Combine(config, "workspace.json"), JsonSerializer.Serialize(new
        {
            main = new { id = Id(), type = "split", direction = "vertical", children = new[] { Group("DimmerMain", active) } },
            floating = new { id = Id(), type = "floating", children = new[] { new
            {
                id = Id(), type = "window", direction = "vertical", children = new[] { Group("DimmerOther", Id()) },
                x = 40, y = 70, width = 520, height = 420, maximize = false, zoom = 0
            } } },
            active, lastOpenFiles = new[] { "DimmerMain.md", "DimmerOther.md" }
        }));
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden,
            ArgumentList = { "--user-data-dir=" + profile }
        };
        start.Environment["APPDATA"] = roaming;
        start.Environment.Remove("ELECTRON_RUN_AS_NODE");
        using var app = Process.Start(start) ?? throw new InvalidOperationException("Could not start Obsidian");
        using var controller = new Brightness();
        Target first = default, second = default;
        try
        {
            var deadline = Stopwatch.StartNew();
            while (deadline.Elapsed < TimeSpan.FromSeconds(35))
            {
                Pump(250);
                EnumWindows((hwnd, data) =>
                {
                    GetWindowThreadProcessId(hwnd, out var pid);
                    if (pid != app.Id || !ClassOf(hwnd).StartsWith("Chrome_WidgetWin", StringComparison.Ordinal)) return true;
                    var title = new StringBuilder(512);
                    GetWindowText(hwnd, title, title.Capacity);
                    string caption = title.ToString();
                    bool main = caption.Contains("DimmerMain");
                    bool other = caption.Contains("DimmerOther");
                    bool matches = main || other || caption.Contains(name);
                    if (matches && (!IsWindowVisible(hwnd) || IsIconic(hwnd))) ShowWindow(hwnd, 4);
                    var t = WindowCatalog.Identify(hwnd);
                    if (main && t != default) first = t;
                    if (other && t != default) second = t;
                    return true;
                }, 0);
                if (first != default && second != default) break;
                if (app.HasExited) break;
            }
            Pump(800);
            Check(first.Alive && WindowCatalog.List().Any(i => i.Target == first && i.App == "Obsidian"), "Obsidian main note is listed");
            Check(second.Alive && second != first && controller.Level(second) == 100, "Obsidian pop-out opens with its own brightness");
            var work = Monitor(MonitorFromWindow(first.Hwnd, 2)).Work;
            int width = work.Width / 2 - 40;
            SetWindowPos(first.Hwnd, Top, work.Left + 20, work.Top + 60, width, work.Height - 120, NoActivate);
            SetWindowPos(second.Hwnd, Top, work.Left + width + 60, work.Top + 60, width, work.Height - 120, NoActivate);
            Pump(600);
            CheckLiveWindow(controller, first, 60, "Obsidian main");
            CheckLiveWindow(controller, second, 35, "Obsidian pop-out");
            Check(first.Pid == second.Pid && controller.Level(first) == 60 && controller.Level(second) == 35 &&
                IsWindowVisible(controller.Overlay(first)) && IsWindowVisible(controller.Overlay(second)), "independent Obsidian windows");
            ShowWindow(second.Hwnd, 6);
            Pump(600);
            Check(!IsWindowVisible(controller.Overlay(second)) && controller.Level(first) == 60, "Obsidian minimize");
            ShowWindow(second.Hwnd, 9);
            Pump(600);
            Check(IsWindowVisible(controller.Overlay(second)) && controller.Level(second) == 35, "Obsidian restore");
            controller.SetPaused(true);
            Check(!IsWindowVisible(controller.Overlay(first)) && !IsWindowVisible(controller.Overlay(second)), "Obsidian pause");
            controller.SetPaused(false);
            Check(IsWindowVisible(controller.Overlay(first)) && IsWindowVisible(controller.Overlay(second)), "Obsidian resume");
            nint old = controller.Overlay(second);
            PostMessage(second.Hwnd, 0x0010, 0, 0);
            for (int i = 0; i < 70 && second.Alive; i++) Pump(100);
            Pump(400);
            Check(!IsWindow(old) && controller.Level(first) == 60 && controller.Count == 1, "closing Obsidian pop-out preserves the main window");
            controller.Reset();
            Check(controller.Count == 0, "Obsidian reset");
        }
        finally
        {
            controller.Reset();
            if (second.Alive) PostMessage(second.Hwnd, 0x0010, 0, 0);
            if (first.Alive) PostMessage(first.Hwnd, 0x0010, 0, 0);
            if (!app.HasExited && !app.WaitForExit(6000))
            {
                app.Kill(entireProcessTree: true);
                app.WaitForExit(3500);
            }
            if (folder.Parent?.FullName.TrimEnd(Path.DirectorySeparatorChar) ==
                Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)
                && folder.Name.StartsWith("WindowDimmer-Notes-", StringComparison.Ordinal))
            {
                try { folder.Delete(recursive: true); }
                catch (IOException) { Console.WriteLine("The temporary Obsidian profile is still in use."); }
            }
        }
    }
}
