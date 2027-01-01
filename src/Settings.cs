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
    // Shift followed by Alt can open the foreground app's system menu, even
    // without a wheel hook. Keep explicit saved choices when loading settings.
    public Mods Wheel { get; set; } = Mods.CtrlShift;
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
        var settings = new Settings();
        try
        {
            using var file = File.OpenRead(path ?? FileName);
            if (file.Length > 64 * 1024) return settings;
            using var doc = JsonDocument.Parse(file);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return settings;
            // A corrupt field must not silently re-enable an unrelated shortcut.
            if (root.TryGetProperty(nameof(Theme), out var theme) && theme.ValueKind == JsonValueKind.Number
                && theme.TryGetInt32(out var id) && Enum.IsDefined((Appearance)id))
                settings.Theme = (Appearance)id;
            if (root.TryGetProperty(nameof(ShowLevel), out var show) &&
                show.ValueKind is JsonValueKind.True or JsonValueKind.False)
                settings.ShowLevel = show.GetBoolean();
            Mods ReadMods(string key, Mods fallback) =>
                root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
                value.TryGetUInt32(out var flags) && Array.IndexOf(Choices, (Mods)flags) >= 0 ? (Mods)flags : fallback;
            settings.Wheel = ReadMods(nameof(Wheel), settings.Wheel);
            settings.Keys = ReadMods(nameof(Keys), settings.Keys);
        }
        catch (Exception e) when (FileError(e) || e is JsonException) { }
        return settings;
    }

    private static bool FileError(Exception e) => e is IOException or UnauthorizedAccessException or
        System.Security.SecurityException or ArgumentException or NotSupportedException;

    internal bool Save(string? path = null)
    {
        string? pending = null;
        try
        {
            path = Path.GetFullPath(path ?? FileName);
            var directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);
            var temp = Path.Combine(directory, Path.GetRandomFileName());
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                pending = temp;
                JsonSerializer.Serialize(file, this);
            }
            File.Move(pending, path, true);
            pending = null;
            return true;
        }
        catch (Exception e) when (FileError(e)) { return false; }
        finally
        {
            if (pending != null)
                try { File.Delete(pending); } catch (Exception e) when (FileError(e)) { }
        }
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
        catch (Exception e) when (FileError(e) || e is COMException or
            Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        { return false; }
        finally
        {
            if (shortcut != null) Marshal.ReleaseComObject(shortcut);
            if (shell != null) Marshal.ReleaseComObject(shell);
        }
    }
}
