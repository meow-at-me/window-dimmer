using System;
using System.IO;
using System.Text.Json;
using System.Runtime.InteropServices;

namespace WindowDimmer;

[Flags]
internal enum Mods : uint
{
    None = 0, Alt = 1, Ctrl = 2, Shift = 4,
    CtrlAlt = Ctrl | Alt, AltShift = Alt | Shift, CtrlShift = Ctrl | Shift
}

internal enum Appearance { System, Light, Dark }

internal sealed class Settings
{
    private static readonly string FileName = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WindowDimmer", "settings.json");
    private static readonly string StartupLink = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Startup, Environment.SpecialFolderOption.DoNotVerify),
        "Window Dimmer.lnk");
    public Appearance Theme { get; set; } = Appearance.System;
    public Mods Wheel { get; set; } = Mods.AltShift;
    public Mods Keys { get; set; } = Mods.CtrlAlt;
    public bool ShowLevel { get; set; } = true;

    internal static string Label(Mods value) => value switch
    {
        Mods.AltShift => "Alt + Shift",
        Mods.CtrlAlt => "Ctrl + Alt",
        Mods.CtrlShift => "Ctrl + Shift",
        _ => "Off"
    };

    internal static readonly Mods[] Choices = [Mods.AltShift, Mods.CtrlAlt, Mods.CtrlShift, Mods.None];

    internal static Settings Load(string? path = null)
    {
        try
        {
            var result = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path ?? FileName));
            if (result != null && Enum.IsDefined(result.Theme) && Array.IndexOf(Choices, result.Wheel) >= 0 &&
                Array.IndexOf(Choices, result.Keys) >= 0) return result;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    internal bool Save(string? path = null)
    {
        path ??= FileName;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this));
            File.Move(path + ".tmp", path, true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static bool AtLogin() => File.Exists(StartupLink);

    internal static bool SetAtLogin(bool enabled, string? linkPath = null)
    {
        linkPath ??= StartupLink;
        object? shell = null, shortcut = null;
        try
        {
            if (!enabled)
            {
                File.Delete(linkPath);
                return true;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(linkPath)!);
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null || Environment.ProcessPath == null) return false;
            shell = Activator.CreateInstance(shellType);
            shortcut = ((dynamic)shell!).CreateShortcut(linkPath);
            dynamic link = shortcut;
            link.TargetPath = Environment.ProcessPath;
            link.WorkingDirectory = Path.GetDirectoryName(Environment.ProcessPath);
            link.Arguments = "--background";
            link.Save();
            return File.Exists(linkPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or COMException or
            System.Security.SecurityException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        { return false; }
        finally
        {
            if (shortcut != null) Marshal.ReleaseComObject(shortcut);
            if (shell != null) Marshal.ReleaseComObject(shell);
        }
    }
}
