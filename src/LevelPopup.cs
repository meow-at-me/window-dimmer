using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace WindowDimmer;

internal sealed class LevelPopup : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(950) };
    private readonly TextBlock _number;
    private readonly Border _bar;
    private readonly nint _handle;
    private readonly TextBlock _sun;
    private readonly Border _track;
    private readonly HwndSource _source;
    private bool? _dark;

    public LevelPopup()
    {
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        IsHitTestVisible = false;
        Width = 202;
        Height = 56;

        _number = new TextBlock
        {
            Foreground = Brushes.White, FontSize = 17, FontWeight = FontWeights.SemiBold,
            Width = 55, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center
        };
        _bar = new Border { HorizontalAlignment = HorizontalAlignment.Left, Height = 6, CornerRadius = new(3) };
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        row.Children.Add(_sun = new TextBlock { Text = "\uE706", FontSize = 20, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(_track = new Border { Child = _bar, Height = 6, Width = 88, CornerRadius = new(3), Margin = new Thickness(10, 0, 0, 0) });
        row.Children.Add(_number);
        var box = new Border { BorderThickness = new(1), CornerRadius = new(14), Child = row };
        Content = box;
        box.SetResourceReference(Border.BackgroundProperty, "Canvas");
        box.SetResourceReference(Border.BorderBrushProperty, "Rim");
        _number.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        _sun.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        _track.SetResourceReference(Border.BackgroundProperty, "Track");
        _bar.SetResourceReference(Border.BackgroundProperty, "Accent");
        _handle = new WindowInteropHelper(this).EnsureHandle();
        _source = HwndSource.FromHwnd(_handle)!;
        _source.AddHook(PassThrough);
        Native.MakePassive(_handle);
        _timer.Tick += (_, _) => Dismiss();
    }

    private void StyleFor(Appearance theme)
    {
        bool dark = Palette.IsDark(theme);
        if (_dark == dark) return;
        _dark = dark;
        Palette.Apply(this, dark ? Appearance.Dark : Appearance.Light);
        var surface = ((SolidColorBrush)Resources["Canvas"]).Clone();
        surface.Opacity = 0.90;
        surface.Freeze();
        Resources["Canvas"] = surface;
    }

    internal void Prepare(Appearance theme)
    {
        if (IsVisible) return;
        StyleFor(theme);
        Native.ExcludeOwnLayer(_handle);
        _number.Text = "100%";
        // Resolve fonts, templates and layout while still hidden.
        var box = (Border)Content;
        box.Measure(new Size(Width, Height));
        box.Arrange(new Rect(0, 0, Width, Height));
        box.UpdateLayout();
    }

    private nint PassThrough(nint hwnd, int msg, nint w, nint l, ref bool handled)
    {
        if (msg == 0x84) { handled = true; return -1; }
        return 0;
    }

    public void Display(Target target, int level, Appearance theme = Appearance.System)
    {
        if (!Native.ExcludeOwnLayer(_handle)) { Dismiss(); return; }
        if (!IsVisible) StyleFor(theme);
        var frame = Native.Frame(target.Hwnd);
        var screen = Native.Monitor(Native.MonitorFromWindow(target.Hwnd, 2)).Bounds;
        var visible = frame.Intersect(screen);
        if (visible.Width <= 0 || visible.Height <= 0) return;
        _number.Text = $"{level}%";
        _bar.Width = 88d * level / Brightness.Maximum;
        double scale = Native.GetDpiForWindow(_handle) / 96d;
        void Position()
        {
            int width = (int)Math.Round(Width * scale), height = (int)Math.Round(Height * scale);
            int x = Math.Clamp(visible.Left + (visible.Width - width) / 2, screen.Left, Math.Max(screen.Left, screen.Right - width));
            int y = Math.Clamp(visible.Top + (visible.Height - height) / 2, screen.Top, Math.Max(screen.Top, screen.Bottom - height));
            Native.SetWindowPos(_handle, Native.Topmost, x, y, 0, 0, Native.NoSize | Native.NoActivate);
        }
        Position();
        if (!IsVisible) Show();
        scale = Native.GetDpiForWindow(_handle) / 96d;
        Position();
        _timer.Stop();
        _timer.Start();
    }

    public void Dismiss() { _timer.Stop(); Hide(); }
}
