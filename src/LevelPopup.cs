using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Windows.Threading;
using static WindowDimmer.Native;

namespace WindowDimmer;

// The indicator is a single click-through bitmap. No WPF window, focusable
// controls or rendering thread are needed for a tray-only session.
internal sealed class LevelPopup : NativeWindow
{
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(nint hwnd, nint dest,
        ref Native.Point origin, ref Native.Point size, nint src, ref Native.Point offset, uint key, ref uint blend, uint flags);

    private const int DismissAfterMs = 950;
    private readonly DispatcherTimer _timer = new();
    private long _displayedAt;
    private bool _dark;
    private int _lastLevel;
    private uint _dpi;
    private Native.Point _position;
    private readonly Font _symbol = new("Segoe MDL2 Assets", 20, GraphicsUnit.Pixel);
    private readonly Font _digits = new("Segoe UI Semibold", 17, GraphicsUnit.Pixel);
    private Bitmap? _canvas;
    public bool IsVisible => IsWindowVisible(Handle);

    public LevelPopup()
    {
        CreateHandle(new CreateParams
        {
            Style = unchecked((int)0x80000000), // WS_POPUP
            ExStyle = ExToolWindow | ExNoActivate | 0x80000 | 0x20, // layered, transparent
            Width = 1, Height = 1
        });
        int disableTransitions = 1;
        DwmSetWindowAttribute(Handle, 3, ref disableTransitions, sizeof(int));
        _timer.Tick += (_, _) =>
        {
            double remaining = DismissAfterMs - System.Diagnostics.Stopwatch.GetElapsedTime(_displayedAt).TotalMilliseconds;
            if (remaining <= 0) Dismiss();
            else _timer.Interval = TimeSpan.FromMilliseconds(Math.Ceiling(remaining));
        };
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x84) { message.Result = -1; return; } // HTTRANSPARENT
        if (message.Msg == 0x21) { message.Result = 3; return; }  // MA_NOACTIVATE
        base.WndProc(ref message);
    }

    // Reuse a single canvas during a burst. Dismiss releases its pixel storage.
    internal Bitmap Render(int level, bool dark, float scale)
    {
        int width = (int)Math.Round(202 * scale), height = (int)Math.Round(56 * scale);
        if (_canvas == null || _canvas.Width != width || _canvas.Height != height)
        {
            _canvas?.Dispose();
            _canvas = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        }
        using var g = Graphics.FromImage(_canvas);
        g.Clear(Color.Transparent);
        g.ScaleTransform(scale, scale);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var ink = new SolidBrush(Color.FromArgb(230, dark ? Color.FromArgb(13, 13, 13) : Color.White));
        using var rim = new Pen(dark ? Color.FromArgb(43, 43, 43) : Color.FromArgb(229, 229, 229));
        using var path = new GraphicsPath();
        void Fill(RectangleF rect, float radius, Pen? border = null)
        {
            path.Reset();
            path.AddRoundedRectangle(rect, new SizeF(radius, radius));
            g.FillPath(ink, path);
            if (border != null) g.DrawPath(border, path);
        }
        Fill(new RectangleF(.5f, .5f, 201, 55), 14, rim);
        ink.Color = dark ? Color.FromArgb(48, 48, 48) : Color.FromArgb(222, 222, 222);
        Fill(new RectangleF(46, 26, 88, 4), 2);
        ink.Color = dark ? Color.WhiteSmoke : Color.FromArgb(17, 17, 17);
        Fill(new RectangleF(46, 26, 88f * level / Brightness.Maximum, 4), 2);
        using var align = new StringFormat { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Center };
        g.DrawString("\uE706", _symbol, ink, new RectangleF(9, 4, 30, 48), align);
        align.Alignment = StringAlignment.Far;
        g.DrawString($"{level}%", _digits, ink, new RectangleF(134, 4, 57, 48), align);
        return _canvas;
    }

    private bool PaintLevel(int level, bool dark, uint dpi, Native.Point origin)
    {
        var bitmap = Render(level, dark, dpi / 96f);
        var size = new Native.Point(bitmap.Width, bitmap.Height);
        Native.Point offset = default;
        uint blend = 0x01FF0000; // AC_SRC_OVER, full opacity, per-pixel alpha
        nint image = bitmap.GetHbitmap(Color.FromArgb(0));
        nint dc = CreateCompatibleDC(0);
        nint old = dc == 0 ? 0 : SelectObject(dc, image);
        try
        {
            if (old == 0 || !UpdateLayeredWindow(Handle, 0, ref origin, ref size, dc, ref offset, 0, ref blend, 2)) return false;
            (_lastLevel, _dark, _dpi) = (level, dark, dpi);
            return true;
        }
        finally
        {
            if (old != 0) SelectObject(dc, old);
            if (dc != 0) DeleteDC(dc);
            DeleteObject(image);
        }
    }

    internal void Prepare(Appearance theme)
    {
        if (!IsVisible && ExcludeOwnLayer(Handle))
            PaintLevel(100, Palette.IsDark(theme), Math.Max(96, GetDpiForWindow(Handle)), default);
    }

    public void Display(Target target, int level, Appearance theme = Appearance.System)
    {
        if (!ExcludeOwnLayer(Handle)) { Dismiss(); return; }
        var monitor = MonitorFromWindow(target.Hwnd, 2);
        var area = Monitor(monitor).Bounds;
        var visible = Frame(target.Hwnd).Intersect(area);
        if (visible.Width <= 0 || visible.Height <= 0) { Dismiss(); return; }
        bool dark = IsVisible ? _dark : Palette.IsDark(theme);
        if (MonitorFromWindow(Handle, 2) != monitor)
        {
            Dismiss();
            SetWindowPos(Handle, 0, visible.Left, visible.Top, 0, 0, NoSize | NoActivate | NoZOrder);
        }
        uint dpi = Math.Max(96, GetDpiForWindow(Handle));
        int width = (int)Math.Round(202 * dpi / 96d), height = (int)Math.Round(56 * dpi / 96d);
        var point = new Native.Point(
            Math.Clamp(visible.Left + (visible.Width - width) / 2, area.Left, Math.Max(area.Left, area.Right - width)),
            Math.Clamp(visible.Top + (visible.Height - height) / 2, area.Top, Math.Max(area.Top, area.Bottom - height)));
        if ((_lastLevel != level || _dark != dark || _dpi != dpi) && !PaintLevel(level, dark, dpi, point))
        {
            Dismiss();
            return;
        }
        // Repainting a visible indicator does not need another show or z-order change.
        if (!IsVisible || _position != point)
        {
            if (!SetWindowPos(Handle, Topmost, point.X, point.Y, 0, 0, NoSize | NoActivate | Show))
            {
                Dismiss();
                return;
            }
            _position = point;
        }
        // Only the first display schedules work. A tick checks the most recent display.
        _displayedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!_timer.IsEnabled)
        {
            _timer.Interval = TimeSpan.FromMilliseconds(DismissAfterMs);
            _timer.Start();
        }
    }

    public void Dismiss()
    {
        _timer.Stop();
        if (IsVisible) ShowWindow(Handle, 0);
        _canvas?.Dispose();
        _canvas = null;
    }

    public void Close()
    {
        Dismiss();
        _symbol.Dispose();
        _digits.Dispose();
        DestroyHandle();
    }
}
