using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using static WindowDimmer.Native;

namespace WindowDimmer;

internal readonly record struct Target(nint Hwnd, uint Pid, uint ThreadId)
{
    public bool Alive => Hwnd != 0 && Pid != 0 && ThreadId != 0 &&
        GetWindowThreadProcessId(Hwnd, out uint pid) == ThreadId && pid == Pid;
}

internal sealed record WindowItem(Target Target, string Title, string App, string? IconPath);

internal static class WindowCatalog
{
    [ThreadStatic] private static char[]? _className;
    private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "#32768",
        "tooltips_class32", "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow",
        "MultitaskingViewFrame", "TaskListThumbnailWnd", "DV2ControlHost",
        "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland", "Xaml_WindowedPopupClass"
    };

    public static Target Identify(nint hwnd, bool allowOwn = false)
    {
        if (hwnd == 0 || !IsWindowVisible(hwnd)) return default;
        uint tid = GetWindowThreadProcessId(hwnd, out uint pid);
        if (tid == 0 || (!allowOwn && pid == Environment.ProcessId)) return default;

        int ex = ExStyle(hwnd);
        if ((ex & ExNoActivate) != 0 || GetWindowTextLength(hwnd) == 0 || Cloaked(hwnd)) return default;
        // The mouse hook also sees partial wheel steps. Inspect just the
        // returned characters without creating a class name string per packet.
        var buffer = _className ??= new char[256];
        int length = GetClassName(hwnd, buffer, buffer.Length);
        if (length == 0 || !AcceptsClass(buffer.AsSpan(0, length), ex)) return default;
        return new Target(hwnd, pid, tid);
    }

    internal static bool AcceptsClass(ReadOnlySpan<char> name, int ex)
    {
        if (Ignored.GetAlternateLookup<ReadOnlySpan<char>>().Contains(name)) return false;
        // Some independent messenger chat windows use the tool window style.
        return (ex & (ExToolWindow | ExAppWindow)) != ExToolWindow ||
            name.StartsWith("EVA_", StringComparison.Ordinal);
    }

    public static List<WindowItem> List() => List([]);

    public static List<WindowItem> List(IReadOnlyList<WindowItem> previous)
    {
        var windows = new List<WindowItem>();
        var apps = new Dictionary<uint, (string Name, string? Path)>();
        // Never reopen a process just to read its executable path on every poll.
        // Reuse metadata only while the original window identity is still valid.
        foreach (var item in previous)
            if (item.IconPath != null && !apps.ContainsKey(item.Target.Pid) && item.Target.Alive)
                apps.Add(item.Target.Pid, (item.App, item.IconPath));
        var title = new StringBuilder(512);
        EnumWindows((hwnd, _) =>
        {
            var target = Identify(hwnd);
            if (target == default) return true;
            title.Clear();
            GetWindowText(hwnd, title, title.Capacity);
            string caption = title.ToString().Trim();
            if (caption.Length == 0) return true;
            if (!apps.TryGetValue(target.Pid, out var info))
            {
                info = Lookup(target.Pid);
                apps.Add(target.Pid, info);
            }
            windows.Add(new WindowItem(target, caption, info.Name, info.Path));
            return true;
        }, 0);
        return windows;
    }

    private static (string, string?) Lookup(uint pid)
    {
        string name = "Windows";
        string? path = null;
        try
        {
            using var app = Process.GetProcessById((int)pid);
            string process = app.ProcessName;
            name = process.ToLowerInvariant() switch
            {
                "chrome" => "Chrome", "msedge" => "Microsoft Edge", "kakaotalk" => "KakaoTalk",
                "powerpnt" => "PowerPoint", "winword" => "Word", "excel" => "Excel",
                "explorer" => "File Explorer", "notepad" => "Notepad", "code" => "Visual Studio Code",
                "applicationframehost" => "Windows", "firefox" => "Firefox", _ => process
            };
            path = app.MainModule?.FileName;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or
            System.ComponentModel.Win32Exception or NotSupportedException) { }
        return (name, path);
    }
}
