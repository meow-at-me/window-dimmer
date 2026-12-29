using System.Drawing;
using System.Windows.Forms;

namespace WindowDimmer;

internal sealed class TrayRenderer(Settings settings) : ToolStripProfessionalRenderer
{
    private bool _dark;
    private Color Surface => _dark ? Color.FromArgb(13, 13, 13) : Color.White;
    private Color Ink => _dark ? Color.FromArgb(250, 250, 250) : Color.FromArgb(10, 10, 10);
    private Color Border => _dark ? Color.FromArgb(43, 43, 43) : Color.FromArgb(229, 229, 229);

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        _dark = Palette.IsDark(settings.Theme);
        e.Graphics.Clear(Surface);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var pen = new Pen(Border);
        e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected) return;
        using var brush = new SolidBrush(_dark ? Color.FromArgb(41, 41, 41) : Color.FromArgb(243, 243, 243));
        e.Graphics.FillRectangle(brush, 2, 0, e.Item.Width - 4, e.Item.Height);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = Ink;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var pen = new Pen(Border);
        int y = e.Item.Height / 2;
        e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
    }
}
