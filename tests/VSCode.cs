using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    // Both windows run under one temporary user profile with an empty extension
    // directory except for the small, local editing fixture below.
    private static void Code()
    {
        string? executable = new[] {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Microsoft VS Code\Code.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft VS Code\Code.exe")
        }.FirstOrDefault(File.Exists);
        if (executable == null) { Console.WriteLine("SKIP Visual Studio Code is not installed at a default path"); return; }
        Console.WriteLine("Visual Studio Code " + FileVersionInfo.GetVersionInfo(executable).ProductVersion);
        string marker = "Dimmer-" + Guid.NewGuid().ToString("N")[..8];
        var folder = Directory.CreateTempSubdirectory("WindowDimmer-Code-");
        string path = folder.FullName;
        var profile = Path.Combine(path, "profile");
        var extensions = Path.Combine(path, "extensions");
        string fixture = Path.Combine(extensions, "dimmer.editor-check-0.0.1");
        Directory.CreateDirectory(fixture);
        Directory.CreateDirectory(Path.Combine(profile, "User"));
        File.WriteAllText(Path.Combine(profile, "User", "settings.json"), """
            {"workbench.startupEditor":"none","workbench.tips.enabled":false,"update.mode":"none",
             "telemetry.telemetryLevel":"off","extensions.autoCheckUpdates":false,"window.restoreWindows":"none"}
            """);
        File.WriteAllText(Path.Combine(fixture, "package.json"), """
            {"name":"editor-check","publisher":"dimmer","version":"0.0.1","engines":{"vscode":"^1.90.0"},
             "activationEvents":["onStartupFinished"],"main":"./index.js",
             "capabilities":{"untrustedWorkspaces":{"supported":true}}}
            """);
        File.WriteAllText(Path.Combine(fixture, "index.js"), """
            const vscode = require("vscode"), fs = require("fs"), path = require("path");
            exports.activate = context => {
              const root = path.resolve(__dirname, "../..");
              const timer = setInterval(async () => {
                const editor = vscode.window.activeTextEditor;
                if (!editor) return;
                const file = editor.document.fileName;
                if (path.dirname(file) !== root || !/^Dimmer-[a-f0-9]{8}-[AB]\.txt$/.test(path.basename(file))) return;
                if (!fs.existsSync(file + ".go") || editor.document.getText() !== "Start") return;
                clearInterval(timer);
                const ok = await editor.edit(edit => edit.insert(new vscode.Position(0, 5), " edited"));
                if (ok) await editor.document.save();
              }, 150);
              context.subscriptions.push({ dispose() { clearInterval(timer); } });
            };
            """);
        string first = Path.Combine(path, marker + "-A.txt"), second = Path.Combine(path, marker + "-B.txt");
        Process Open(string file)
        {
            File.WriteAllText(file, "Start");
            var info = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden,
                ArgumentList = { "--user-data-dir", profile, "--extensions-dir", extensions, "--new-window",
                                 "--skip-welcome", "--skip-release-notes", file }
            };
            info.Environment.Remove("ELECTRON_RUN_AS_NODE");
            return Process.Start(info) ?? throw new InvalidOperationException("Could not start Code");
        }
        var sessions = new List<Process>();
        var owned = new List<Target>();
        using var controller = new Brightness();
        Target Find(string file)
        {
            var deadline = Stopwatch.StartNew();
            while (deadline.Elapsed < TimeSpan.FromSeconds(50))
            {
                Pump(200);
                EnumWindows((hwnd, data) =>
                {
                    GetWindowThreadProcessId(hwnd, out var pid);
                    if (!sessions.Any(p => p.Id == pid)) return true;
                    var title = new StringBuilder(512);
                    GetWindowText(hwnd, title, title.Capacity);
                    if (!title.ToString().Contains(Path.GetFileName(file), StringComparison.Ordinal)) return true;
                    if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) ShowWindow(hwnd, 4);
                    return false;
                }, 0);
                var item = WindowCatalog.List().FirstOrDefault(w => w.App == "Visual Studio Code" &&
                    w.Title.Contains(Path.GetFileName(file), StringComparison.Ordinal) && sessions.Any(p => w.Target.Pid == p.Id));
                if (item == null) continue;
                owned.Add(item.Target);
                // Electron may still be positioning its window during initial startup.
                Pump(1200);
                Check(item.Target.Alive, "VS Code lists " + (file == first ? "the first editor" : "the second editor"));
                return item.Target;
            }
            throw new TimeoutException("VS Code test file did not open");
        }
        void Edit(string file, Target target, int level)
        {
            File.WriteAllText(file + ".go", "");
            var deadline = Stopwatch.StartNew();
            while (deadline.Elapsed < TimeSpan.FromSeconds(30))
            {
                Pump(200);
                try { if (File.ReadAllText(file) == "Start edited") break; } catch (IOException) { }
            }
            Check(File.ReadAllText(file) == "Start edited" && controller.Level(target) == level &&
                IsWindowVisible(controller.Overlay(target)), "VS Code edit and save while dimmed to " + level + "%");
        }
        try
        {
            sessions.Add(Open(first));
            var a = Find(first);
            CheckLiveWindow(controller, a, 60, "VS Code A");
            Edit(first, a, 60);
            sessions.Add(Open(second));
            var b = Find(second);
            Check(a != b && a.Pid == b.Pid && controller.Level(b) == 100, "second VS Code window starts at 100%");
            CheckLiveWindow(controller, b, 35, "VS Code B");
            Edit(second, b, 35);
            Check(controller.Level(a) == 60 && controller.Level(b) == 35 && controller.Count == 2,
                "independent VS Code levels");
            ShowWindow(b.Hwnd, 6);
            Pump(520);
            Check(!IsWindowVisible(controller.Overlay(b)) && controller.Level(a) == 60, "VS Code minimize");
            ShowWindow(b.Hwnd, 9);
            Pump(520);
            Check(IsWindowVisible(controller.Overlay(b)) && controller.Level(b) == 35, "VS Code restore");
            controller.SetPaused(true);
            Check(!IsWindowVisible(controller.Overlay(a)) && !IsWindowVisible(controller.Overlay(b)), "VS Code pause");
            controller.SetPaused(false);
            Check(IsWindowVisible(controller.Overlay(a)) && IsWindowVisible(controller.Overlay(b)), "VS Code resume");
            var old = controller.Overlay(b);
            PostMessage(b.Hwnd, 0x0010, 0, 0);
            for (int i = 0; i < 80 && b.Alive; i++) Pump(100);
            Pump(400);
            Check(!b.Alive && !IsWindow(old) && controller.Level(a) == 60 && controller.Count == 1, "closing VS Code B preserves A");
            controller.Set(a, 100);
            Check(controller.Count == 0, "VS Code reset");
        }
        finally
        {
            controller.Reset();
            foreach (var target in owned.Where(t => t.Alive)) PostMessage(target.Hwnd, 0x0010, 0, 0);
            foreach (var session in sessions)
            {
                if (!session.HasExited && !session.WaitForExit(6000))
                {
                    session.Kill(entireProcessTree: true);
                    session.WaitForExit(3500);
                }
                session.Dispose();
            }
            if (folder.Parent?.FullName.TrimEnd(Path.DirectorySeparatorChar) ==
                Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)
                && folder.Name.StartsWith("WindowDimmer-Code-", StringComparison.Ordinal))
            {
                try { folder.Delete(recursive: true); }
                catch (IOException) { Console.WriteLine("The temporary Code profile is still in use."); }
            }
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PostMessage(nint hwnd, uint message, nint w, nint l);
}
