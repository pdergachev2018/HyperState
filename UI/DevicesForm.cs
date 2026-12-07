using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using HyperState.Core.Models;
using HyperState.Infrastructure.Bluetooth;
using HyperState.Localization;
using HyperState.Native;

namespace HyperState.UI;

/// <summary>
/// Non-closing Windows 11-styled device picker window supporting live multi-protocol scanning
/// and pinning up to 4 wireless devices simultaneously to the taskbar widget.
/// </summary>
public sealed class DevicesForm : Form
{
    private readonly BatteryMonitorService _monitorService;
    private readonly LocalizationManager _loc;
    private readonly Func<IReadOnlyList<DeviceInfo>, Task> _onPinnedDevicesApplied;
    private readonly CancellationTokenSource _formCts = new();
    private readonly HashSet<ulong> _checkedAddresses = new();

    private readonly ListBox _deviceList;
    private readonly Label _statusLabel;
    private readonly Button _scanButton;
    private readonly Button _applyButton;
    private readonly Button _closeButton;

    private readonly bool _darkMode;
    private readonly Color _bgColor;
    private readonly Color _surfaceColor;
    private readonly Color _fgColor;
    private readonly Color _mutedColor;
    private readonly Color _accentColor;
    private readonly Color _selectedRowColor;
    private readonly Color _borderColor;

    private bool _isScanning;
    private bool _hasCompletedScan;

    public DevicesForm(
        BatteryMonitorService monitorService,
        LocalizationManager loc,
        Func<IReadOnlyList<DeviceInfo>, Task> onPinnedDevicesApplied)
    {
        _monitorService = monitorService;
        _loc = loc;
        _onPinnedDevicesApplied = onPinnedDevicesApplied;
        _darkMode = !ThemedMenuRenderer.IsLightAppTheme();

        foreach (var pinned in _monitorService.GetPinnedDevices())
        {
            _checkedAddresses.Add(pinned.BluetoothAddress);
        }

        _bgColor = _darkMode ? Color.FromArgb(32, 32, 32) : Color.FromArgb(249, 249, 249);
        _surfaceColor = _darkMode ? Color.FromArgb(40, 40, 40) : Color.White;
        _fgColor = _darkMode ? Color.FromArgb(242, 242, 242) : Color.FromArgb(24, 24, 24);
        _mutedColor = _darkMode ? Color.FromArgb(168, 168, 168) : Color.FromArgb(96, 96, 96);
        _accentColor = _darkMode ? Color.FromArgb(96, 205, 255) : Color.FromArgb(0, 103, 192);
        _selectedRowColor = _darkMode ? Color.FromArgb(56, 56, 60) : Color.FromArgb(232, 241, 250);
        _borderColor = _darkMode ? Color.FromArgb(70, 70, 70) : Color.FromArgb(204, 204, 204);
        Color buttonBg = _darkMode ? Color.FromArgb(48, 48, 48) : Color.FromArgb(236, 236, 236);

        Text = _loc.Get("Devices_Title");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(468, 368);
        BackColor = _bgColor;
        ForeColor = _fgColor;

        if (!string.IsNullOrWhiteSpace(Environment.ProcessPath))
        {
            try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath); }
            catch { /* ignore */ }
        }

        if (_darkMode)
        {
            HandleCreated += (_, _) =>
            {
                int useDark = 1;
                Win32Native.DwmSetWindowAttribute(Handle, Win32Native.DwmwaUseImmersiveDarkMode, ref useDark, sizeof(int));
            };
        }

        var hintLabel = new Label
        {
            Text = _loc.Get("Devices_HintMulti"),
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular),
            ForeColor = _fgColor,
            Location = new Point(20, 16),
            Size = new Size(428, 22)
        };

        _deviceList = new ListBox
        {
            Location = new Point(20, 44),
            Size = new Size(428, 236),
            DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = 48,
            IntegralHeight = false,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = _surfaceColor,
            ForeColor = _fgColor
        };
        _deviceList.DrawItem += OnDrawDeviceItem;
        _deviceList.MouseDown += OnDeviceListMouseDown;
        _deviceList.KeyDown += OnDeviceListKeyDown;

        _statusLabel = new Label
        {
            Text = string.Empty,
            Font = new Font("Segoe UI", 8.8f, FontStyle.Regular),
            ForeColor = _mutedColor,
            Location = new Point(20, 288),
            Size = new Size(428, 20)
        };

        _scanButton = CreateStyledButton(_loc.Get("Devices_Scan"), new Point(20, 316), new Size(116, 32), buttonBg);
        _scanButton.Click += async (_, _) => await RunScanAsync();

        _applyButton = CreateStyledButton(_loc.Get("Devices_Apply"), new Point(250, 316), new Size(94, 32), buttonBg);
        _applyButton.Click += (_, _) => ConfirmSelection();

        _closeButton = CreateStyledButton(_loc.Get("About_Close"), new Point(354, 316), new Size(94, 32), buttonBg);
        _closeButton.Click += (_, _) => Close();

        AcceptButton = _applyButton;
        CancelButton = _closeButton;

        Controls.AddRange(new Control[]
        {
            hintLabel,
            _deviceList,
            _statusLabel,
            _scanButton,
            _applyButton,
            _closeButton
        });

        PopulateList();

        // Always perform a fresh scan on open so disconnected Bluetooth devices don't linger.
        Shown += async (_, _) => await RunScanAsync();
    }

    private Button CreateStyledButton(string text, Point location, Size size, Color backColor)
    {
        var button = new Button
        {
            Text = text,
            Location = location,
            Size = size,
            FlatStyle = FlatStyle.Flat,
            BackColor = backColor,
            ForeColor = _fgColor,
            Cursor = Cursors.Hand
        };
        button.FlatAppearance.BorderColor = _borderColor;
        button.FlatAppearance.BorderSize = 1;
        return button;
    }

    private void OnDeviceListMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left)
            return;

        int index = _deviceList.IndexFromPoint(e.Location);
        if (index < 0 || index >= _deviceList.Items.Count)
            return;

        _deviceList.SelectedIndex = index;
        if (_deviceList.Items[index] is DeviceInfo device)
        {
            ToggleDeviceChecked(device);
        }
    }

    private void OnDeviceListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space && _deviceList.SelectedItem is DeviceInfo device)
        {
            ToggleDeviceChecked(device);
            e.Handled = true;
        }
    }

    private void ToggleDeviceChecked(DeviceInfo device)
    {
        if (_checkedAddresses.Contains(device.BluetoothAddress))
        {
            _checkedAddresses.Remove(device.BluetoothAddress);
        }
        else
        {
            if (_checkedAddresses.Count >= BatteryMonitorService.MaxPinnedDevices)
                return;

            _checkedAddresses.Add(device.BluetoothAddress);
        }

        UpdateApplyButtonState();
        _deviceList.Invalidate();
    }

    private void PopulateList()
    {
        var pinned = _monitorService.GetPinnedDevices();
        var merged = new List<DeviceInfo>();

        if (_hasCompletedScan)
        {
            merged.AddRange(_monitorService.DiscoveredDevices);
            // Prune checked marks for devices that were not found in the fresh scan.
            var discoveredSet = merged.Select(d => d.BluetoothAddress).ToHashSet();
            _checkedAddresses.RemoveWhere(addr => !discoveredSet.Contains(addr));

            // If nothing remains checked after scan and devices were found, pre-check the first one for convenience.
            if (_checkedAddresses.Count == 0 && merged.Count > 0)
            {
                _checkedAddresses.Add(merged[0].BluetoothAddress);
            }
        }
        else
        {
            merged.AddRange(pinned);
            foreach (var device in _monitorService.DiscoveredDevices)
            {
                if (merged.All(existing => existing.BluetoothAddress != device.BluetoothAddress))
                    merged.Add(device);
            }
        }

        _deviceList.BeginUpdate();
        _deviceList.Items.Clear();
        foreach (var device in merged)
        {
            _deviceList.Items.Add(device);
        }
        _deviceList.EndUpdate();

        if (_deviceList.Items.Count > 0 && _deviceList.SelectedIndex < 0)
        {
            _deviceList.SelectedIndex = 0;
        }

        UpdateApplyButtonState();

        if (!_isScanning)
        {
            _statusLabel.Text = merged.Count == 0
                ? _loc.Get("Menu_NoDevicesFound")
                : _loc.Format("Devices_FoundCount", merged.Count);
        }
    }

    private void UpdateApplyButtonState()
    {
        _applyButton.Enabled = _deviceList.Items.Count > 0 && _checkedAddresses.Count > 0;
    }

    private async Task RunScanAsync()
    {
        if (_isScanning || IsDisposed)
            return;

        _isScanning = true;
        _scanButton.Enabled = false;
        _scanButton.Text = _loc.Get("Menu_Scanning");
        _statusLabel.Text = _loc.Get("Status_Scanning");

        try
        {
            await _monitorService.ScanDevicesAsync(_formCts.Token);
            _hasCompletedScan = true;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (!IsDisposed)
            {
                _isScanning = false;
                _scanButton.Enabled = true;
                _scanButton.Text = _loc.Get("Devices_Scan");
                PopulateList();
            }
        }
    }

    private void ConfirmSelection()
    {
        var chosen = _deviceList.Items
            .OfType<DeviceInfo>()
            .Where(d => _checkedAddresses.Contains(d.BluetoothAddress))
            .Take(BatteryMonitorService.MaxPinnedDevices)
            .ToList();

        if (chosen.Count == 0)
            return;

        _monitorService.SetPinnedDevices(chosen);
        _ = _onPinnedDevicesApplied(chosen);
        Close();
    }

    private void OnDrawDeviceItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _deviceList.Items.Count)
            return;

        if (_deviceList.Items[e.Index] is not DeviceInfo device)
            return;

        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        bool isRowFocused = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
        bool isChecked = _checkedAddresses.Contains(device.BluetoothAddress);

        using (var bgBrush = new SolidBrush(isRowFocused ? _selectedRowColor : _surfaceColor))
        {
            g.FillRectangle(bgBrush, e.Bounds);
        }

        // Draw crisp Windows 11 rounded checkbox on the left
        var checkRect = new Rectangle(e.Bounds.Left + 12, e.Bounds.Top + 15, 18, 18);
        using (var checkPath = CreateRoundedRect(checkRect, 4))
        {
            if (isChecked)
            {
                using var fill = new SolidBrush(_accentColor);
                g.FillPath(fill, checkPath);

                Color tickColor = _darkMode ? Color.FromArgb(20, 20, 20) : Color.White;
                using var tickPen = new Pen(tickColor, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                g.DrawLines(tickPen, new[]
                {
                    new PointF(checkRect.Left + 4f, checkRect.Top + 9.2f),
                    new PointF(checkRect.Left + 7.5f, checkRect.Top + 12.8f),
                    new PointF(checkRect.Left + 14f, checkRect.Top + 5.5f)
                });
            }
            else
            {
                using var boxPen = new Pen(_mutedColor, 1.4f);
                g.DrawPath(boxPen, checkPath);
            }
        }

        // Device category icon
        string glyph = TaskbarBatteryWidget.GetDeviceGlyph(device.Category);
        using var iconFont = CreateFluentIconFont(18f);
        using var iconBrush = new SolidBrush(isChecked ? _accentColor : _fgColor);
        var iconRect = new Rectangle(e.Bounds.Left + 40, e.Bounds.Top + 11, 28, 28);
        g.DrawString(glyph, iconFont, iconBrush, iconRect);

        // Device name (bold) + protocol/pinned subtitle
        using var nameFont = new Font("Segoe UI", 9.8f, FontStyle.Bold);
        using var subFont = new Font("Segoe UI", 8.5f, FontStyle.Regular);
        using var fgBrush = new SolidBrush(_fgColor);
        using var mutedBrush = new SolidBrush(_mutedColor);
        using var accentBrush = new SolidBrush(_accentColor);

        int textLeft = e.Bounds.Left + 74;
        int textWidth = e.Bounds.Width - 84;
        var nameRect = new Rectangle(textLeft, e.Bounds.Top + 7, textWidth, 20);
        var subRect = new Rectangle(textLeft, e.Bounds.Top + 26, textWidth, 18);

        using var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(device.Name, nameFont, fgBrush, nameRect, sf);

        string subText = isChecked
            ? $"{device.ProviderDisplayName}  •  {_loc.Get("Devices_Pinned")}"
            : device.ProviderDisplayName;
        g.DrawString(subText, subFont, isChecked ? accentBrush : mutedBrush, subRect, sf);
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

    private static Font CreateFluentIconFont(float pixelSize)
    {
        foreach (string family in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
        {
            using var probe = new Font(family, pixelSize, FontStyle.Regular, GraphicsUnit.Pixel);
            if (string.Equals(probe.Name, family, StringComparison.OrdinalIgnoreCase))
                return new Font(family, pixelSize, FontStyle.Regular, GraphicsUnit.Pixel);
        }

        return new Font("Segoe UI Symbol", pixelSize, FontStyle.Regular, GraphicsUnit.Pixel);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _formCts.Cancel();
            _formCts.Dispose();
        }

        base.Dispose(disposing);
    }
}
