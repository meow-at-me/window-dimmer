using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using static WindowDimmer.Native;

namespace WindowDimmer;

internal readonly record struct Target(nint Hwnd, uint Pid, uint ThreadId)
{
    public bool Alive => Hwnd != 0 && Pid != 0 && ThreadId != 0 &&
        GetWindowThreadProcessId(Hwnd, out uint pid) == ThreadId && pid == Pid;
}

internal sealed record WindowItem(Target Target, string Title, string App, string? IconPath, Target Content = default);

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

    public static Target Identify(nint hwnd, bool allowOwn = false) => Identify(hwnd, allowOwn, out _);

    private static Target Identify(nint hwnd, bool allowOwn, out bool frame)
    {
        frame = false;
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
        frame = buffer.AsSpan(0, length).SequenceEqual("ApplicationFrameWindow");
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
        Dictionary<Target, WindowItem>? frames = null;
        // Never reopen a process just to read its executable path on every poll.
        // Reuse metadata only while the original window identity is still valid.
        foreach (var item in previous)
        {
            if (item.IconPath == null) continue;
            if (item.Content != default)
                (frames ??= [])[item.Target] = item;
            else if (!apps.ContainsKey(item.Target.Pid) && item.Target.Alive)
                apps.Add(item.Target.Pid, (item.App, item.IconPath));
        }
        var title = new StringBuilder(512);
        EnumWindows((hwnd, _) =>
        {
            var target = Identify(hwnd, false, out bool frame);
            if (target == default) return true;
            title.Clear();
            GetWindowText(hwnd, title, title.Capacity);
            string caption = title.ToString().Trim();
            if (caption.Length == 0) return true;
            // One ApplicationFrameHost process can display unrelated apps.
            // Inspect the content window only on panel refresh, never in the input hook.
            var content = frame ? FrameContent(target) : default;
            if (frame && frames != null && frames.TryGetValue(target, out var old) && old.Content == content)
                windows.Add(old.Title == caption ? old : old with { Title = caption });
            else
                windows.Add(Describe(target, caption, content, apps));
            return true;
        }, 0);
        return windows;
    }

    private static Target FrameContent(Target frame)
    {
        nint child = FindWindowEx(frame.Hwnd, 0, "Windows.UI.Core.CoreWindow", null);
        if (child == 0) return default;
        uint tid = GetWindowThreadProcessId(child, out uint pid);
        return tid == 0 || pid == frame.Pid ? default : new Target(child, pid, tid);
    }

    internal static WindowItem Describe(Target target, string title, Target content,
        Dictionary<uint, (string Name, string? Path)> apps)
    {
        (string Name, string? Path) App(uint pid)
        {
            if (!apps.TryGetValue(pid, out var app)) apps.Add(pid, app = Lookup(pid));
            return app;
        }

        var info = content != default && App(content.Pid) is { Name: "Media Player" } player
            ? player : App(target.Pid);
        return new WindowItem(target, title, info.Name, info.Path, content);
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
                "microsoft.media.player" => "Media Player", "applicationframehost" => "Windows",
                "firefox" => "Firefox", _ => process
            };
            path = app.MainModule?.FileName;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or
            System.ComponentModel.Win32Exception or NotSupportedException) { }
        return (name, path);
    }

    // The packaged player EXE has a generic icon. Its Start menu asset ships
    // beside the EXE, in a versioned directory that changes on Store updates.
    internal static string? MediaPlayerIcon(string path)
    {
        if (!path.EndsWith(@"\Microsoft.Media.Player.exe", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(@"\\", StringComparison.Ordinal) || Path.GetDirectoryName(path) is not { } folder ||
            !Path.GetFileName(folder).StartsWith("Microsoft.ZuneMusic_", StringComparison.OrdinalIgnoreCase))
            return null;
        try
        {
            using var asset = File.OpenRead(Path.Combine(folder, @"Assets\MediaPlayerAppList.targetsize-40.png"));
            if (asset.Length is < 24 or > 16384) return null;
            byte[] png = new byte[asset.Length];
            asset.ReadExactly(png);
            ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
            if (!png.AsSpan().StartsWith(signature)) return null;
            return "data:image/png;base64," + Convert.ToBase64String(png);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
