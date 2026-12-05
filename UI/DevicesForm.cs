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
using Microsoft.Win32;

namespace HyperState.UI;

/// <summary>
/// Non-closing Windows 11-styled device picker window allowing live wireless scanning
/// (BLE, JieLi RCSP, Windows Bluetooth PnP, Logitech HID++, XInput) without dismissing the UI.
/// </summary>
public sealed class DevicesForm : Form
{
    private readonly BatteryMonitorService _monitorService;
    private readonly LocalizationManager _loc;
    private readonly Func<DeviceInfo, Task> _onDeviceSelected;
    private readonly CancellationTokenSource _formCts = new();

    private readonly ListBox _deviceList;
    private readonly Label _statusLabel;
    private readonly Button _scanButton;
    private readonly Button _selectButton;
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
        Func<DeviceInfo, Task> onDeviceSelected)
    {
        _monitorService = monitorService;
        _loc = loc;
        _onDeviceSelected = onDeviceSelected;
        _darkMode = !IsLightAppTheme();

        _bgColor = _darkMode ? Color.FromArgb(32, 32, 32) : Color.FromArgb(249, 249, 249);
        _surfaceColor = _darkMode ? Color.FromArgb(40, 40, 40) : Color.White;
        _fgColor = _darkMode ? Color.FromArgb(242, 242, 242) : Color.FromArgb(24, 24, 24);
        _mutedColor = _darkMode ? Color.FromArgb(168, 168, 168) : Color.FromArgb(96, 96, 96);
        _accentColor = _darkMode ? Color.FromArgb(96, 205, 255) : Color.FromArgb(0, 103, 192);
        _selectedRowColor = _darkMode ? Color.FromArgb(58, 58, 62) : Color.FromArgb(230, 240, 250);
        _borderColor = _darkMode ? Color.FromArgb(70, 70, 70) : Color.FromArgb(204, 204, 204);
        Color buttonBg = _darkMode ? Color.FromArgb(48, 48, 48) : Color.FromArgb(236, 236, 236);

        Text = _loc.Get("Devices_Title");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(460, 360);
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
            Text = _loc.Get("Devices_Hint"),
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular),
            ForeColor = _fgColor,
            Location = new Point(20, 16),
            Size = new Size(420, 22)
        };

        _deviceList = new ListBox
        {
            Location = new Point(20, 44),
            Size = new Size(420, 230),
            DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = 46,
            IntegralHeight = false,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = _surfaceColor,
            ForeColor = _fgColor
        };
        _deviceList.DrawItem += OnDrawDeviceItem;
        _deviceList.SelectedIndexChanged += (_, _) =>
        {
            if (_selectButton is not null)
                _selectButton.Enabled = _deviceList.SelectedItem is DeviceInfo;
        };
        _deviceList.DoubleClick += (_, _) => ConfirmSelection();

        _statusLabel = new Label
        {
            Text = string.Empty,
            Font = new Font("Segoe UI", 8.8f, FontStyle.Regular),
            ForeColor = _mutedColor,
            Location = new Point(20, 282),
            Size = new Size(420, 20)
        };

        _scanButton = CreateStyledButton(_loc.Get("Devices_Scan"), new Point(20, 310), new Size(116, 32), buttonBg);
        _scanButton.Click += async (_, _) => await RunScanAsync();

        _selectButton = CreateStyledButton(_loc.Get("Devices_Select"), new Point(242, 310), new Size(94, 32), buttonBg);
        _selectButton.Enabled = false;
        _selectButton.Click += (_, _) => ConfirmSelection();

        _closeButton = CreateStyledButton(_loc.Get("About_Close"), new Point(346, 310), new Size(94, 32), buttonBg);
        _closeButton.Click += (_, _) => Close();

        AcceptButton = _selectButton;
        CancelButton = _closeButton;

        Controls.AddRange(new Control[]
        {
            hintLabel,
            _deviceList,
            _statusLabel,
            _scanButton,
            _selectButton,
            _closeButton
        });

        PopulateList();

        // Always perform a fresh scan on open so disconnected Bluetooth devices don't linger as active.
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

    private void PopulateList()
    {
        var selected = _monitorService.GetSelectedDevice();
        var merged = new List<DeviceInfo>();

        // Once a live scan has completed, show freshly discovered compatible devices
        // (dropping stale incompatible entries that were saved previously).
        if (_hasCompletedScan)
        {
            merged.AddRange(_monitorService.DiscoveredDevices);
        }
        else
        {
            if (selected is not null)
                merged.Add(selected);

            foreach (var device in _monitorService.DiscoveredDevices)
            {
                if (merged.All(existing => existing.BluetoothAddress != device.BluetoothAddress))
                    merged.Add(device);
            }
        }

        ulong? previouslyHighlighted = (_deviceList.SelectedItem as DeviceInfo)?.BluetoothAddress ?? selected?.BluetoothAddress;

        _deviceList.BeginUpdate();
        _deviceList.Items.Clear();
        foreach (var device in merged)
        {
            _deviceList.Items.Add(device);
        }
        _deviceList.EndUpdate();

        int indexToSelect = -1;
        if (previouslyHighlighted.HasValue)
        {
            for (int i = 0; i < _deviceList.Items.Count; i++)
            {
                if (_deviceList.Items[i] is DeviceInfo d && d.BluetoothAddress == previouslyHighlighted.Value)
                {
                    indexToSelect = i;
                    break;
                }
            }
        }

        if (indexToSelect < 0 && _deviceList.Items.Count > 0)
            indexToSelect = 0;

        if (indexToSelect >= 0)
            _deviceList.SelectedIndex = indexToSelect;

        _selectButton.Enabled = _deviceList.SelectedItem is DeviceInfo;

        if (!_isScanning)
        {
            _statusLabel.Text = merged.Count == 0
                ? _loc.Get("Menu_NoDevicesFound")
                : _loc.Format("Devices_FoundCount", merged.Count);
        }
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
        if (_deviceList.SelectedItem is not DeviceInfo device)
            return;

        _monitorService.SelectDevice(device);
        _ = _onDeviceSelected(device);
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

        bool isRowSelected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
        var activeDevice = _monitorService.GetSelectedDevice();
        bool isActive = activeDevice is not null && activeDevice.BluetoothAddress == device.BluetoothAddress;

        using (var bgBrush = new SolidBrush(isRowSelected ? _selectedRowColor : _surfaceColor))
        {
            g.FillRectangle(bgBrush, e.Bounds);
        }

        // Device category icon on left
        string glyph = TaskbarBatteryWidget.GetDeviceGlyph(device.Category);
        using var iconFont = CreateFluentIconFont(18f);
        using var iconBrush = new SolidBrush(isActive ? _accentColor : _fgColor);
        var iconRect = new Rectangle(e.Bounds.Left + 12, e.Bounds.Top + 10, 28, 28);
        g.DrawString(glyph, iconFont, iconBrush, iconRect);

        // Device name (bold) + active badge
        using var nameFont = new Font("Segoe UI", 9.8f, FontStyle.Bold);
        using var subFont = new Font("Segoe UI", 8.5f, FontStyle.Regular);
        using var fgBrush = new SolidBrush(_fgColor);
        using var mutedBrush = new SolidBrush(_mutedColor);
        using var accentBrush = new SolidBrush(_accentColor);

        int textLeft = e.Bounds.Left + 46;
        int textWidth = e.Bounds.Width - 56;
        var nameRect = new Rectangle(textLeft, e.Bounds.Top + 6, textWidth, 20);
        var subRect = new Rectangle(textLeft, e.Bounds.Top + 25, textWidth, 18);

        using var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(device.Name, nameFont, fgBrush, nameRect, sf);

        string subText = isActive
            ? $"{device.ProviderDisplayName}  •  {_loc.Get("Devices_Active")}"
            : device.ProviderDisplayName;
        g.DrawString(subText, subFont, isActive ? accentBrush : mutedBrush, subRect, sf);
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

    private static bool IsLightAppTheme()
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
