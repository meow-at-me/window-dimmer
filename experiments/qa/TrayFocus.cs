using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Forms = System.Windows.Forms;
using static WindowDimmer.Native;

namespace WindowDimmer.Tests;

internal static partial class Program
{
    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint processId);

    private static void TrayFocus(string variant)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("DIMMER_RUNNER") != "github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS") != "Windows" ||
            !Environment.UserInteractive || variant is not ("control" or "fixed"))
            throw new InvalidOperationException("Tray activation requires an isolated hosted Windows runner.");

        // Both editors belong to this process, outside the packaged application.
        using var a = new Forms.Form { Text = "Tray fixture A", Width = 360, Height = 240, TopMost = true };
        using var b = new Forms.Form { Text = "Tray fixture B", Width = 360, Height = 240, TopMost = true };
        using var first = new Forms.TextBox { Multiline = true, Dock = Forms.DockStyle.Fill };
        using var second = new Forms.TextBox { Multiline = true, Dock = Forms.DockStyle.Fill };
        a.Controls.Add(first);
        b.Controls.Add(second);
        static bool Focused(Forms.Form form, Forms.TextBox field) =>
            IsWindowVisible(form.Handle) && field.Focused && GetForegroundWindow() == form.Handle;
        static void SelectEditor(Forms.Form form, Forms.TextBox field)
        {
            if (!form.Visible) form.Show();
            if (!IsWindowVisible(form.Handle)) ShowWindow(form.Handle, 5);
            form.Activate();
            SetForegroundWindow(form.Handle);
            field.Focus();
            Pump(100);
            Check(Focused(form, field), "external editor has keyboard focus");
        }
        // Give each condition a new background process with no panel yet.
        // Exercise the switch on a fresh WebView2 profile before the control.
        foreach (bool switched in new[] { true, false })
        {
            const string instance = @"Local\WindowDimmer.Open.v1";
            if (EventWaitHandle.TryOpenExisting(instance, out var previous))
            {
                previous.Dispose();
                throw new InvalidOperationException("Another Window Dimmer instance exists.");
            }
            SelectEditor(a, first);
            string token = Guid.NewGuid().ToString("N");
            EventWaitHandle Marker(string name) => new(false, EventResetMode.ManualReset,
                @"Local\WindowDimmer.TrayQA." + token + "." + name);
            using var registered = Marker("registered");
            using var entered = Marker("entered");
            using var resume = Marker("resume");
            using var opened = Marker("opened");
            using var ready = Marker("ready");
            var start = new ProcessStartInfo(Path.GetFullPath("artifacts/release/WindowDimmer.exe"), "--background")
                { UseShellExecute = false };
            start.Environment["DIMMER_TRAY_TOKEN"] = token;
            using var app = Process.Start(start) ?? throw new InvalidOperationException("Packaged app did not start.");
            int activations = 0;
            EventProc observe = (_, _, _, _, _, _, _) => activations++;
            nint hook = SetWinEventHook(3, 3, 0, observe, (uint)app.Id, 0, 0);
            try
            {
                Check(hook != 0, "observe foreground transitions to the packaged process only");
                void Until(Func<bool> done, string stage, int limit = 15000)
                {
                    var clock = Stopwatch.StartNew();
                    while (true)
                    {
                        Forms.Application.DoEvents();
                        if (app.HasExited || clock.ElapsedMilliseconds > limit)
                            throw new TimeoutException($"Tray probe {stage} failed, exited={app.HasExited}");
                        if (done()) break;
                        Thread.Sleep(2);
                    }
                }
                Until(() => registered.WaitOne(0), "instrumented background registration");
                using var signal = EventWaitHandle.OpenExisting(instance);
                Check(Focused(a, first) && signal.Set(), "request the first tray open from editor A");
                Until(() => entered.WaitOne(0), "CreatePanel entry");
                Check(Focused(a, first) && activations == 0 && !opened.WaitOne(0) && !ready.WaitOne(0),
                    "A still owns focus when creation blocks");
                if (switched) SelectEditor(b, second);
                var editor = switched ? b : a;
                var field = switched ? second : first;
                bool lost = false;
                void Lost(object? sender, EventArgs e) => lost = true;
                editor.Deactivate += Lost;
                field.LostFocus += Lost;
                // The requesting process owns the foreground. Grant the same permission
                // in both cases so a Windows refusal cannot masquerade as the fix.
                Check(Focused(editor, field) && AllowSetForegroundWindow((uint)app.Id),
                    "grant foreground permission only to this packaged EXE");
                var age = Stopwatch.StartNew();
                if (!resume.Set()) throw new InvalidOperationException("Could not resume panel creation.");
                Until(() => opened.WaitOne(0), "OpenPanel return");
                double openMs = age.Elapsed.TotalMilliseconds;
                nint panel = 0;
                EnumWindows((h, _) =>
                {
                    GetWindowThreadProcessId(h, out var pid);
                    if (pid == app.Id && IsWindowVisible(h) && ClassOf(h).StartsWith("HwndWrapper[", StringComparison.Ordinal)
                        && GetWindowRect(h, out var bounds) && bounds.Width > 200 && bounds.Height > 100) panel = h;
                    return true;
                }, 0);
                Check(panel != 0, "real WPF panel is visible");
                Until(() => ready.WaitOne(0), "WebView2 first push", 20000);
                double readyMs = age.Elapsed.TotalMilliseconds;
                Pump(300);
                bool panelActive = GetForegroundWindow() == panel;
                bool retained = !lost && activations == 0 && Focused(editor, field);
                bool activated = lost && activations > 0 && panelActive;
                bool expectActivation = !switched || variant == "control";
                Console.WriteLine($"TRAY-FOCUS variant={variant} switched={switched} panel-active={panelActive} " +
                    $"editor-retained={retained} lost={lost} foreground-events={activations} " +
                    $"resume-to-open-ms={openMs:F2} resume-to-ready-ms={readyMs:F2}");
                Check(IsWindowVisible(panel) && (expectActivation ? activated : retained),
                    !switched ? "unchanged foreground permits normal activation" :
                    expectActivation ? "control reproduced focus theft from B" : "fixed build preserved B throughout");
                editor.Deactivate -= Lost;
                field.LostFocus -= Lost;
                Check(signal.Set() && app.WaitForExit(8000) && app.ExitCode == 0, "packaged app quit normally");
            }
            finally
            {
                if (hook != 0) UnhookWinEvent(hook);
                GC.KeepAlive(observe);
                resume.Set();
                if (!app.HasExited) app.Kill(entireProcessTree: true);
            }
        }
        Console.WriteLine($"TRAY-FOCUS SUMMARY variant={variant} matched=2/2");
    }
}
