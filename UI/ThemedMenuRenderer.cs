using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Microsoft.Win32;

namespace HyperState.UI;

/// <summary>
/// Windows 11 Dark/Light aware <see cref="ToolStripProfessionalRenderer"/> for the taskbar context menu.
/// </summary>
public sealed class ThemedMenuRenderer : ToolStripProfessionalRenderer
{
    private readonly bool _darkMode;
    private readonly Color _surface;
    private readonly Color _hover;
    private readonly Color _border;
    private readonly Color _separator;
    private readonly Color _text;
    private readonly Color _mutedText;
    private readonly Color _accent;

    public ThemedMenuRenderer(bool darkMode)
        : base(new ThemedColorTable(darkMode))
    {
        _darkMode = darkMode;
        RoundedEdges = false;

        _surface   = darkMode ? Color.FromArgb(44, 44, 44)   : Color.FromArgb(249, 249, 249);
        _hover     = darkMode ? Color.FromArgb(62, 62, 66)   : Color.FromArgb(234, 234, 234);
        _border    = darkMode ? Color.FromArgb(68, 68, 72)   : Color.FromArgb(212, 212, 212);
        _separator = darkMode ? Color.FromArgb(68, 68, 72)   : Color.FromArgb(224, 224, 224);
        _text      = darkMode ? Color.FromArgb(242, 242, 242) : Color.FromArgb(24, 24, 24);
        _mutedText = darkMode ? Color.FromArgb(145, 145, 145) : Color.FromArgb(130, 130, 130);
        _accent    = darkMode ? Color.FromArgb(96, 205, 255) : Color.FromArgb(0, 103, 192);
    }

    public static bool IsLightAppTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value == 1;
        }
        catch
        {
            return false;
        }
    }

    public static void ApplyTheme(ContextMenuStrip menu)
    {
        bool darkMode = !IsLightAppTheme();
        var renderer = new ThemedMenuRenderer(darkMode);
        menu.Renderer = renderer;
        menu.Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);
        menu.Padding = new Padding(4, 5, 4, 5);
        ApplyToToolStrip(menu, darkMode);
    }

    private static void ApplyToToolStrip(ToolStrip strip, bool darkMode)
    {
        Color surface = darkMode ? Color.FromArgb(44, 44, 44) : Color.FromArgb(249, 249, 249);
        Color text = darkMode ? Color.FromArgb(242, 242, 242) : Color.FromArgb(24, 24, 24);

        strip.BackColor = surface;
        strip.ForeColor = text;

        foreach (ToolStripItem item in strip.Items)
        {
            item.ForeColor = text;
            if (item is ToolStripMenuItem menuItem && menuItem.HasDropDownItems)
            {
                menuItem.DropDown.Padding = new Padding(4, 5, 4, 5);
                ApplyToToolStrip(menuItem.DropDown, darkMode);
            }
        }
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var brush = new SolidBrush(_surface);
        e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var pen = new Pen(_border, 1f);
        var rect = new Rectangle(0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
        e.Graphics.DrawRectangle(pen, rect);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled)
            return;

        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2);
        using var path = CreateRoundedRect(rect, 4);
        using var brush = new SolidBrush(_hover);
        e.Graphics.FillPath(brush, path);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? _text : _mutedText;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var r = e.ImageRectangle;
        float cx = r.Left + r.Width / 2f;
        float cy = r.Top + r.Height / 2f;

        using var pen = new Pen(_accent, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        e.Graphics.DrawLines(pen, new[]
        {
            new PointF(cx - 4.5f, cy),
            new PointF(cx - 1.2f, cy + 3.2f),
            new PointF(cx + 4.8f, cy - 3.2f)
        });
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = e.Item?.Enabled == false ? _mutedText : _text;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        int y = e.Item.Height / 2;
        using var pen = new Pen(_separator, 1f);
        e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
    }

    private static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private sealed class ThemedColorTable : ProfessionalColorTable
    {
        private readonly Color _surface;
        private readonly Color _border;

        public ThemedColorTable(bool darkMode)
        {
            _surface = darkMode ? Color.FromArgb(44, 44, 44) : Color.FromArgb(249, 249, 249);
            _border  = darkMode ? Color.FromArgb(68, 68, 72) : Color.FromArgb(212, 212, 212);
        }

        public override Color ToolStripDropDownBackground => _surface;
        public override Color ImageMarginGradientBegin => _surface;
        public override Color ImageMarginGradientMiddle => _surface;
        public override Color ImageMarginGradientEnd => _surface;
        public override Color MenuBorder => _border;
        public override Color MenuItemBorder => Color.Transparent;
        public override Color MenuItemSelected => Color.Transparent;
    }
}
