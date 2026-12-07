using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using HyperState.Core.Models;
using HyperState.Infrastructure.Diagnostics;
using HyperState.Native;
using Microsoft.Win32;

namespace HyperState.UI;

/// <summary>
/// Display snapshot for a single device slot rendered inside <see cref="TaskbarBatteryWidget"/>.
/// </summary>
public sealed record TaskbarDeviceSlot(
    DeviceCategory Category,
    int? Percent,
    bool IsCharging);

/// <summary>
/// Native-styled Windows 11 taskbar widget rendering one or more pinned wireless devices
/// side-by-side with device-appropriate Fluent icons, optional charging bolts, and color-coded percentages.
/// Embedded directly inside Shell_TrayWnd as a layered WS_CHILD window.
/// </summary>
public sealed class TaskbarBatteryWidget : Form
{
    private const string ChargingBoltGlyph = "\uE945";

    private readonly ContextMenuStrip _menu;
    private readonly Action _onRefreshRequested;
    private readonly AppLogger _logger;
    private readonly System.Windows.Forms.Timer _dockTimer;
    private readonly ToolTip _toolTip;

    private IReadOnlyList<TaskbarDeviceSlot> _slots = new[] { new TaskbarDeviceSlot(DeviceCategory.Headphones, null, false) };
    private bool _isHovered;
    private bool _isEmbeddedChild;
    private IntPtr _parentTaskbarHwnd = IntPtr.Zero;
    private Rectangle _lastBounds = Rectangle.Empty;

    public TaskbarBatteryWidget(ContextMenuStrip menu, Action onRefreshRequested, AppLogger logger)
    {
        _menu = menu;
        _onRefreshRequested = onRefreshRequested;
        _logger = logger;

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;

        _toolTip = new ToolTip
        {
            AutoPopDelay = 6000,
            InitialDelay = 400,
            ReshowDelay = 200,
            ShowAlways = true
        };

        MouseEnter += (_, _) =>
        {
            _isHovered = true;
            RenderAndDock(forceRedraw: true);
        };
        MouseLeave += (_, _) =>
        {
            _isHovered = false;
            RenderAndDock(forceRedraw: true);
        };
        MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Right)
            {
                Win32Native.SetForegroundWindow(Handle);
                _menu.Show(Cursor.Position);
            }
            else if (e.Button == MouseButtons.Left)
            {
                _onRefreshRequested();
            }
        };

        _dockTimer = new System.Windows.Forms.Timer { Interval = 250 };
        _dockTimer.Tick += (_, _) => RenderAndDock(forceRedraw: false);
        _dockTimer.Start();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Win32Native.WsExLayered | Win32Native.WsExToolWindow | Win32Native.WsExNoActivate;
            return cp;
        }
    }

    public void UpdateSlots(IReadOnlyList<TaskbarDeviceSlot> slots, string tooltipText)
    {
        _slots = slots.Count > 0
            ? slots
            : new[] { new TaskbarDeviceSlot(DeviceCategory.Headphones, null, false) };

        _toolTip.SetToolTip(this, tooltipText);
        RenderAndDock(forceRedraw: true);
    }

    internal static string GetDeviceGlyph(DeviceCategory category) =>
        category switch
        {
            DeviceCategory.Headphones => "\uE7F6",
            DeviceCategory.Keyboard   => "\uE765",
            DeviceCategory.Mouse      => "\uE962",
            DeviceCategory.Gamepad    => "\uE7FC",
            DeviceCategory.Speaker    => "\uE7F5",
            DeviceCategory.Pen        => "\uEE56",
            _                         => "\uE702"
        };

    public static bool IsLightTaskbar()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is int value && value == 1;
        }
        catch
        {
            return false;
        }
    }

    private void EnsureAttachedToTaskbar(IntPtr taskbarHwnd)
    {
        if (!IsHandleCreated)
            CreateHandle();

        if (_parentTaskbarHwnd == taskbarHwnd && _isEmbeddedChild && Win32Native.GetParent(Handle) == taskbarHwnd)
            return;

        int style = Win32Native.GetWindowLong(Handle, Win32Native.GwlStyle);
        style = (style & ~(Win32Native.WsPopup | Win32Native.WsCaption | Win32Native.WsThickFrame)) | Win32Native.WsChild;
        Win32Native.SetWindowLong(Handle, Win32Native.GwlStyle, style);

        int exStyle = Win32Native.GetWindowLong(Handle, Win32Native.GwlExStyle);
        exStyle = (exStyle & ~Win32Native.WsExTopMost) | Win32Native.WsExLayered | Win32Native.WsExToolWindow | Win32Native.WsExNoActivate;
        Win32Native.SetWindowLong(Handle, Win32Native.GwlExStyle, exStyle);

        Win32Native.SetParent(Handle, taskbarHwnd);
        bool embedded = Win32Native.GetParent(Handle) == taskbarHwnd;

        if (!embedded)
        {
            int fallbackStyle = (Win32Native.GetWindowLong(Handle, Win32Native.GwlStyle) & ~Win32Native.WsChild) | Win32Native.WsPopup;
            Win32Native.SetWindowLong(Handle, Win32Native.GwlStyle, fallbackStyle);

            int fallbackEx = Win32Native.GetWindowLong(Handle, Win32Native.GwlExStyle)
                | Win32Native.WsExTopMost | Win32Native.WsExLayered | Win32Native.WsExToolWindow | Win32Native.WsExNoActivate;
            Win32Native.SetWindowLong(Handle, Win32Native.GwlExStyle, fallbackEx);
        }

        _parentTaskbarHwnd = taskbarHwnd;
        _isEmbeddedChild = embedded;
        _lastBounds = Rectangle.Empty;

        _logger.Info($"TaskbarWidget attached to Shell_TrayWnd=0x{taskbarHwnd.ToInt64():X} (embeddedChild={embedded}, lastErr={Marshal.GetLastWin32Error()})");
    }

    private void RenderAndDock(bool forceRedraw)
    {
        if (IsDisposed)
            return;

        IntPtr taskbarHwnd = Win32Native.FindWindow("Shell_TrayWnd", null);
        if (taskbarHwnd == IntPtr.Zero || !Win32Native.IsWindowVisible(taskbarHwnd))
        {
            if (IsHandleCreated && Win32Native.IsWindowVisible(Handle))
                Win32Native.ShowWindow(Handle, Win32Native.SwHide);
            return;
        }

        if (!Win32Native.GetWindowRect(taskbarHwnd, out var taskbarRect) || taskbarRect.Height <= 0 || taskbarRect.Width <= 0)
        {
            if (IsHandleCreated && Win32Native.IsWindowVisible(Handle))
                Win32Native.ShowWindow(Handle, Win32Native.SwHide);
            return;
        }

        EnsureAttachedToTaskbar(taskbarHwnd);

        uint dpi = GetTaskbarDpi(taskbarHwnd);
        float scale = Math.Clamp(dpi / 96f, 1f, 3f);

        int widgetHeight = Math.Clamp((int)Math.Round(38f * scale), 24, Math.Max(24, taskbarRect.Height - (int)Math.Round(6f * scale)));
        int widgetWidth = MeasureTotalWidth(scale);

        IntPtr trayNotifyHwnd = Win32Native.FindWindowEx(taskbarHwnd, IntPtr.Zero, "TrayNotifyWnd", null);
        int screenX = trayNotifyHwnd != IntPtr.Zero && Win32Native.GetWindowRect(trayNotifyHwnd, out var trayRect) && trayRect.Width > 0
            ? trayRect.Left - widgetWidth - (int)Math.Round(4f * scale)
            : taskbarRect.Right - widgetWidth - (int)Math.Round(180f * scale);

        screenX = Math.Clamp(screenX, taskbarRect.Left + 4, taskbarRect.Right - widgetWidth - 4);
        int screenY = taskbarRect.Top + (taskbarRect.Height - widgetHeight) / 2;

        int posX = _isEmbeddedChild ? screenX - taskbarRect.Left : screenX;
        int posY = _isEmbeddedChild ? screenY - taskbarRect.Top : screenY;

        var targetBounds = new Rectangle(posX, posY, widgetWidth, widgetHeight);
        bool boundsChanged = targetBounds != _lastBounds;
        bool wasHidden = !Win32Native.IsWindowVisible(Handle);

        if (wasHidden)
        {
            Win32Native.ShowWindow(Handle, Win32Native.SwShowNoActivate);
            forceRedraw = true;
        }

        if (forceRedraw || boundsChanged)
        {
            _lastBounds = targetBounds;
            using var bitmap = RenderWidgetBitmap(widgetWidth, widgetHeight, scale);
            ApplyLayeredBitmap(bitmap, posX, posY);
        }

        bool needsZOrder = _isEmbeddedChild
            ? Win32Native.GetWindow(Handle, Win32Native.GwHwndPrev) != IntPtr.Zero
            : !IsAboveTaskbar(taskbarHwnd);

        if (forceRedraw || boundsChanged || wasHidden || needsZOrder)
        {
            IntPtr insertAfter = _isEmbeddedChild ? Win32Native.HwndTop : Win32Native.HwndTopMost;
            uint flags = Win32Native.SwpNoActivate | Win32Native.SwpShowWindow | (boundsChanged ? Win32Native.SwpFrameChanged : 0);
            Win32Native.SetWindowPos(Handle, insertAfter, posX, posY, widgetWidth, widgetHeight, flags);
        }
    }

    private int MeasureTotalWidth(float scale)
    {
        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        using var sf = CreateTypographicFormat();
        using var iconFont = CreateFluentIconFont(16f * scale);
        using var boltFont = CreateFluentIconFont(12f * scale);
        using var textFont = CreateUiTextFont(12.5f * scale);

        float contentWidth = MeasureSlotsWidth(g, sf, iconFont, boltFont, textFont, scale);
        float padX = 16f * scale;
        return (int)Math.Ceiling(contentWidth + padX);
    }

    private float MeasureSlotsWidth(
        Graphics g,
        StringFormat sf,
        Font iconFont,
        Font boltFont,
        Font textFont,
        float scale)
    {
        float slotSpacing = 12f * scale;
        float total = 0f;

        for (int i = 0; i < _slots.Count; i++)
        {
            if (i > 0) total += slotSpacing;
            total += MeasureSingleSlot(g, sf, iconFont, boltFont, textFont, _slots[i], scale);
        }

        return total;
    }

    private static float MeasureSingleSlot(
        Graphics g,
        StringFormat sf,
        Font iconFont,
        Font boltFont,
        Font textFont,
        TaskbarDeviceSlot slot,
        float scale)
    {
        string glyph = GetDeviceGlyph(slot.Category);
        string text = slot.Percent.HasValue ? $"{slot.Percent.Value}%" : "--";

        var iconSize = g.MeasureString(glyph, iconFont, PointF.Empty, sf);
        var textSize = g.MeasureString(text, textFont, PointF.Empty, sf);

        bool showBolt = slot.IsCharging && slot.Percent.HasValue;
        float boltWidth = showBolt
            ? (1f * scale + g.MeasureString(ChargingBoltGlyph, boltFont, PointF.Empty, sf).Width)
            : 0f;
        float gap = (showBolt ? 4f : 5f) * scale;

        return iconSize.Width + boltWidth + gap + textSize.Width;
    }

    private Bitmap RenderWidgetBitmap(int width, int height, float scale)
    {
        bool lightTaskbar = IsLightTaskbar();

        var bmp = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        // Alpha=1 ensures mouse hover/click hit-testing works across the pill even when idle.
        Color pillColor = _isHovered
            ? (lightTaskbar ? Color.FromArgb(18, 0, 0, 0) : Color.FromArgb(22, 255, 255, 255))
            : Color.FromArgb(1, 0, 0, 0);

        using (var bgBrush = new SolidBrush(pillColor))
        {
            FillRoundedRect(g, bgBrush, new RectangleF(1f, 1f, width - 2f, height - 2f), 4f * scale);
        }

        using var sf = CreateTypographicFormat();
        using var iconFont = CreateFluentIconFont(16f * scale);
        using var boltFont = CreateFluentIconFont(12f * scale);
        using var textFont = CreateUiTextFont(12.5f * scale);

        Color boltColor = lightTaskbar
            ? Color.FromArgb(16, 148, 46)
            : Color.FromArgb(76, 208, 96);
        using var boltBrush = new SolidBrush(boltColor);

        float contentWidth = MeasureSlotsWidth(g, sf, iconFont, boltFont, textFont, scale);
        float x = (width - contentWidth) / 2f;
        float slotSpacing = 12f * scale;

        for (int i = 0; i < _slots.Count; i++)
        {
            if (i > 0)
            {
                x += slotSpacing;
            }

            var slot = _slots[i];

            Color iconColor = !slot.Percent.HasValue
                ? (lightTaskbar ? Color.FromArgb(125, 125, 125) : Color.FromArgb(155, 155, 155))
                : (lightTaskbar ? Color.FromArgb(24, 24, 24) : Color.White);

            Color textColor = !slot.Percent.HasValue
                ? (lightTaskbar ? Color.FromArgb(120, 120, 120) : Color.FromArgb(165, 165, 165))
                : slot.Percent.Value < 25
                    ? (lightTaskbar ? Color.FromArgb(215, 35, 35) : Color.FromArgb(255, 82, 82))
                    : slot.Percent.Value < 50
                        ? (lightTaskbar ? Color.FromArgb(196, 136, 0) : Color.FromArgb(255, 214, 51))
                        : (lightTaskbar ? Color.FromArgb(24, 24, 24) : Color.White);

            using var iconBrush = new SolidBrush(iconColor);
            using var textBrush = new SolidBrush(textColor);

            string glyph = GetDeviceGlyph(slot.Category);
            string text = slot.Percent.HasValue ? $"{slot.Percent.Value}%" : "--";

            var iconSize = g.MeasureString(glyph, iconFont, PointF.Empty, sf);
            var boltSize = g.MeasureString(ChargingBoltGlyph, boltFont, PointF.Empty, sf);
            var textSize = g.MeasureString(text, textFont, PointF.Empty, sf);

            bool showBolt = slot.IsCharging && slot.Percent.HasValue;
            float gap = (showBolt ? 4f : 5f) * scale;

            float iconY = (height - iconSize.Height) / 2f;
            float boltY = (height - boltSize.Height) / 2f;
            float textY = (height - textSize.Height) / 2f - 0.5f * scale;

            g.DrawString(glyph, iconFont, iconBrush, x, iconY, sf);
            x += iconSize.Width;

            if (showBolt)
            {
                x += 1f * scale;
                g.DrawString(ChargingBoltGlyph, boltFont, boltBrush, x, boltY, sf);
                x += boltSize.Width;
            }

            x += gap;
            g.DrawString(text, textFont, textBrush, x, textY, sf);
            x += textSize.Width;
        }

        return bmp;
    }

    private void ApplyLayeredBitmap(Bitmap bitmap, int x, int y)
    {
        IntPtr screenDc = Win32Native.GetDC(IntPtr.Zero);
        IntPtr memDc = Win32Native.CreateCompatibleDC(screenDc);
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldBitmap = IntPtr.Zero;

        try
        {
            hBitmap = bitmap.GetHbitmap(Color.FromArgb(0));
            oldBitmap = Win32Native.SelectObject(memDc, hBitmap);

            var size = new Win32Native.Size { Cx = bitmap.Width, Cy = bitmap.Height };
            var sourcePoint = new Win32Native.Point { X = 0, Y = 0 };
            var destPoint = new Win32Native.Point { X = x, Y = y };
            var blend = new Win32Native.BlendFunction
            {
                BlendOp = Win32Native.AcSrcOver,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = Win32Native.AcSrcAlpha
            };

            Win32Native.UpdateLayeredWindow(
                Handle,
                screenDc,
                ref destPoint,
                ref size,
                memDc,
                ref sourcePoint,
                0,
                ref blend,
                Win32Native.UlwAlpha);
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero) Win32Native.SelectObject(memDc, oldBitmap);
            if (hBitmap != IntPtr.Zero) Win32Native.DeleteObject(hBitmap);
            Win32Native.DeleteDC(memDc);
            Win32Native.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private bool IsAboveTaskbar(IntPtr taskbarHwnd)
    {
        IntPtr cursor = taskbarHwnd;
        for (int i = 0; i < 256 && cursor != IntPtr.Zero; i++)
        {
            cursor = Win32Native.GetWindow(cursor, Win32Native.GwHwndPrev);
            if (cursor == Handle)
                return true;
        }

        return false;
    }

    private static uint GetTaskbarDpi(IntPtr hwnd)
    {
        try
        {
            uint dpi = Win32Native.GetDpiForWindow(hwnd);
            if (dpi >= 96) return dpi;
        }
        catch { }

        return 96;
    }

    private static Font CreateFluentIconFont(float pixelSize, FontStyle style = FontStyle.Regular)
    {
        foreach (string family in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
        {
            using var probe = new Font(family, pixelSize, style, GraphicsUnit.Pixel);
            if (string.Equals(probe.Name, family, StringComparison.OrdinalIgnoreCase))
                return new Font(family, pixelSize, style, GraphicsUnit.Pixel);
        }

        return new Font("Segoe UI Symbol", pixelSize, style, GraphicsUnit.Pixel);
    }

    private static Font CreateUiTextFont(float pixelSize, FontStyle style = FontStyle.Regular)
    {
        foreach (string family in new[] { "Segoe UI Variable Text", "Segoe UI" })
        {
            using var probe = new Font(family, pixelSize, style, GraphicsUnit.Pixel);
            if (string.Equals(probe.Name, family, StringComparison.OrdinalIgnoreCase))
                return new Font(family, pixelSize, style, GraphicsUnit.Pixel);
        }

        return new Font("Segoe UI", pixelSize, style, GraphicsUnit.Pixel);
    }

    private static StringFormat CreateTypographicFormat()
    {
        var sf = (StringFormat)StringFormat.GenericTypographic.Clone();
        sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
        return sf;
    }

    private static void FillRoundedRect(Graphics g, Brush brush, RectangleF rect, float radius)
    {
        float diameter = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
        using var path = new GraphicsPath();
        path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90);
        path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
        path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        g.FillPath(brush, path);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _dockTimer.Stop();
            _dockTimer.Dispose();
            _toolTip.Dispose();

            if (IsHandleCreated && _isEmbeddedChild)
            {
                Win32Native.SetParent(Handle, IntPtr.Zero);
            }
        }

        base.Dispose(disposing);
    }
}
