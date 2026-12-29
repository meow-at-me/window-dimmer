using System;
using static WindowDimmer.Native;

namespace WindowDimmer;

internal static class PanelPlacement
{
    internal static Rect WorkArea(nint monitor)
    {
        var work = Monitor(monitor).Work;
        if (work.Width > 0 && work.Height > 0) return work;
        // A display can disappear between MonitorFromPoint and GetMonitorInfo.
        var primary = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea;
        return primary is { Width: > 0, Height: > 0 } area
            ? new Rect(area.Left, area.Top, area.Right, area.Bottom)
            : new Rect(0, 0, 434, 632);
    }

    // Monitor bounds and the current frame are physical pixels. WPF sizes are DIPs.
    internal static Rect Fit(Rect work, Rect? current, double scale, int requestedHeight)
    {
        scale = Math.Max(1, scale);
        int margin = (int)Math.Round(12 * scale);
        int width = Math.Min((int)Math.Round(410 * scale), Math.Max(1, work.Width - 2 * margin));
        int height = Math.Min((int)Math.Round(requestedHeight * scale), Math.Max(1, work.Height - 2 * margin));
        int x = current?.Left ?? work.Right - width - margin;
        int y = (current?.Bottom ?? work.Bottom - margin) - height;
        x = Math.Clamp(x, work.Left, work.Right - width);
        y = Math.Clamp(y, work.Top, work.Bottom - height);
        return new Rect(x, y, x + width, y + height);
    }
}
