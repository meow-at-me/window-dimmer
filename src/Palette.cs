using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace WindowDimmer;

internal static class Palette
{
    public static bool IsDark(Appearance theme)
    {
        if (theme != Appearance.System) return theme == Appearance.Dark;
        try
        {
            return Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is 0;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            return false;
        }
    }

    public static void Apply(FrameworkElement target, Appearance theme)
    {
        bool dark = IsDark(theme);
        void Set(string key, string day, string night)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? night : day));
            brush.Freeze();
            target.Resources[key] = brush;
        }
        Set("Canvas", "#FFFFFF", "#0D0D0D");
        Set("Ink", "#0A0A0A", "#FAFAFA");
        Set("Muted", "#656565", "#A1A1A1");
        Set("Rim", "#E5E5E5", "#2B2B2B");
        Set("Track", "#DEDEDE", "#303030");
        Set("Accent", "#171717", "#EDEDED");
    }
}
