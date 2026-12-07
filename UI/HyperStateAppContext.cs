using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using HyperState.Core.Abstractions;
using HyperState.Core.Models;
using HyperState.Infrastructure.Bluetooth;
using HyperState.Infrastructure.Diagnostics;
using HyperState.Localization;
using Microsoft.Win32;

namespace HyperState.UI;

/// <summary>
/// Main WinForms application context coordinating the multi-device taskbar widget,
/// themed context menu, periodic polling, low-battery notifications, sleep/resume recovery,
/// localization, and Windows startup integration.
/// </summary>
public sealed class HyperStateAppContext : ApplicationContext
{
    private const int LowBatteryThresholdPercent = 15;
    private const int LowBatteryResetPercent = 20;

    private readonly BatteryMonitorService _monitorService;
    private readonly IStartupManager _startupManager;
    private readonly LocalizationManager _loc;
    private readonly AppLogger _logger;
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly HashSet<ulong> _lowBatteryNotifiedAddresses = new();

    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _refreshItem;
    private readonly ToolStripMenuItem _devicesItem;
    private readonly ToolStripMenuItem _settingsMenu;
    private readonly ToolStripMenuItem _languageMenu;
    private readonly List<ToolStripMenuItem> _languageItems = new();
    private readonly ToolStripMenuItem _startupItem;
    private readonly ToolStripMenuItem _lowBatteryAlertItem;
    private readonly ToolStripMenuItem _enableLogItem;
    private readonly ToolStripMenuItem _openLogItem;
    private readonly ToolStripMenuItem _aboutItem;
    private readonly ToolStripMenuItem _exitItem;

    private readonly TaskbarBatteryWidget _widget;
    private readonly System.Windows.Forms.Timer _pollTimer;

    private DevicesForm? _devicesForm;
    private AboutForm? _aboutForm;
    private bool _isBusy;
    private IReadOnlyList<DeviceBatteryStatus>? _lastStatuses;

    public HyperStateAppContext(
        BatteryMonitorService monitorService,
        IStartupManager startupManager,
        LocalizationManager localization,
        AppLogger logger)
    {
        _monitorService = monitorService;
        _startupManager = startupManager;
        _loc = localization;
        _logger = logger;

        _loc.SetLanguage(_monitorService.Settings.Language);

        _menu = new ContextMenuStrip();
        _refreshItem = new ToolStripMenuItem(string.Empty, null, async (_, _) => await PollNowAsync());
        _devicesItem = new ToolStripMenuItem(string.Empty, null, (_, _) => ShowDevicesDialog());
        _settingsMenu = new ToolStripMenuItem();
        _languageMenu = new ToolStripMenuItem();

        foreach (var lang in LocalizationManager.SupportedLanguages)
        {
            var item = CreateLanguageItem(lang);
            _languageItems.Add(item);
            _languageMenu.DropDownItems.Add(item);
        }

        _startupItem = new ToolStripMenuItem
        {
            CheckOnClick = true,
            Checked = _startupManager.IsEnabled()
        };
        _startupItem.CheckedChanged += OnStartupCheckedChanged;

        _lowBatteryAlertItem = new ToolStripMenuItem
        {
            CheckOnClick = true,
            Checked = _monitorService.Settings.LowBatteryNotificationsEnabled
        };
        _lowBatteryAlertItem.CheckedChanged += OnLowBatteryAlertCheckedChanged;

        _enableLogItem = new ToolStripMenuItem
        {
            CheckOnClick = true,
            Checked = _monitorService.Settings.DebugLoggingEnabled
        };
        _enableLogItem.CheckedChanged += OnDebugLogCheckedChanged;

        _openLogItem = new ToolStripMenuItem(string.Empty, null, (_, _) => _logger.OpenLogFile())
        {
            Visible = _monitorService.Settings.DebugLoggingEnabled
        };

        _settingsMenu.DropDownItems.Add(_languageMenu);
        _settingsMenu.DropDownItems.Add(_startupItem);
        _settingsMenu.DropDownItems.Add(_lowBatteryAlertItem);
        _settingsMenu.DropDownItems.Add(new ToolStripSeparator());
        _settingsMenu.DropDownItems.Add(_enableLogItem);
        _settingsMenu.DropDownItems.Add(_openLogItem);

        _aboutItem = new ToolStripMenuItem(string.Empty, null, (_, _) => ShowAboutDialog());
        _exitItem = new ToolStripMenuItem(string.Empty, null, (_, _) => ExitApp());

        _menu.Items.Add(_refreshItem);
        _menu.Items.Add(_devicesItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_settingsMenu);
        _menu.Items.Add(_aboutItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_exitItem);

        ThemedMenuRenderer.ApplyTheme(_menu);

        _widget = new TaskbarBatteryWidget(_menu, () => _ = PollNowAsync(), _logger);

        _loc.LanguageChanged += OnLanguageChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        ApplyLocalizedStrings();
        RenderConnectingState();

        _logger.Info($"HyperState started. Apartment={Thread.CurrentThread.GetApartmentState()}, Language={_loc.LanguageCode}, LightTaskbar={TaskbarBatteryWidget.IsLightTaskbar()}");

        _pollTimer = new System.Windows.Forms.Timer
        {
            Interval = Math.Clamp(_monitorService.Settings.PollIntervalSeconds, 15, 600) * 1000
        };
        _pollTimer.Tick += async (_, _) => await PollNowAsync();
        _pollTimer.Start();

        _ = PollNowAsync();
    }

    private ToolStripMenuItem CreateLanguageItem(LanguageOption lang)
    {
        var item = new ToolStripMenuItem(lang.NativeName) { Tag = lang.Code };
        item.Click += (_, _) =>
        {
            _monitorService.Settings.Language = lang.Code;
            _monitorService.SaveSettings();
            _loc.SetLanguage(lang.Code);
        };
        return item;
    }

    private void OnStartupCheckedChanged(object? sender, EventArgs e)
    {
        _startupManager.SetEnabled(_startupItem.Checked);
    }

    private void OnLowBatteryAlertCheckedChanged(object? sender, EventArgs e)
    {
        _monitorService.Settings.LowBatteryNotificationsEnabled = _lowBatteryAlertItem.Checked;
        _monitorService.SaveSettings();
    }

    private void OnDebugLogCheckedChanged(object? sender, EventArgs e)
    {
        bool enabled = _enableLogItem.Checked;
        _monitorService.Settings.DebugLoggingEnabled = enabled;
        _monitorService.SaveSettings();
        _logger.IsEnabled = enabled;
        _openLogItem.Visible = enabled;
        if (enabled)
        {
            _logger.Info("Debug logging enabled by user.");
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        ApplyLocalizedStrings();
        RenderLastState();
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color)
        {
            ThemedMenuRenderer.ApplyTheme(_menu);
            RenderLastState();
        }
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (_shutdownCts.IsCancellationRequested || _widget.IsDisposed)
            return;

        void HandleOnUiThread()
        {
            if (_shutdownCts.IsCancellationRequested || _widget.IsDisposed)
                return;

            if (e.Mode == PowerModes.Suspend)
            {
                _logger.Info("System suspending; pausing battery poll timer.");
                _pollTimer.Stop();
            }
            else if (e.Mode == PowerModes.Resume)
            {
                _logger.Info("System resumed from sleep; scheduling automatic reconnect.");
                _pollTimer.Start();
                _ = ReconnectAfterResumeAsync();
            }
        }

        if (_widget.IsHandleCreated && _widget.InvokeRequired)
        {
            try { _widget.BeginInvoke(HandleOnUiThread); }
            catch { /* widget disposing */ }
        }
        else
        {
            HandleOnUiThread();
        }
    }

    private async Task ReconnectAfterResumeAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(4), _shutdownCts.Token);
            await PollNowAsync();

            bool anyFailed = _lastStatuses is null || _lastStatuses.Count == 0 || _lastStatuses.Any(s => !s.Result.IsSuccess);
            if (anyFailed)
            {
                await Task.Delay(TimeSpan.FromSeconds(8), _shutdownCts.Token);
                await PollNowAsync();
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down cleanly.
        }
    }

    private void ApplyLocalizedStrings()
    {
        _refreshItem.Text = _loc.Get("Menu_RefreshNow");
        _devicesItem.Text = $"{_loc.Get("Devices_Title")}...";
        _settingsMenu.Text = _loc.Get("Menu_Settings");
        _languageMenu.Text = _loc.Get("Menu_Language");
        _startupItem.Text = _loc.Get("Menu_StartWithWindows");
        _lowBatteryAlertItem.Text = _loc.Get("Menu_LowBatteryAlert");
        _enableLogItem.Text = _loc.Get("Menu_EnableDebugLog");
        _openLogItem.Text = _loc.Get("Menu_OpenLog");
        _aboutItem.Text = _loc.Get("Menu_About");
        _exitItem.Text = _loc.Get("Menu_Exit");

        foreach (var item in _languageItems)
        {
            item.Checked = string.Equals(item.Tag as string, _loc.LanguageCode, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void ShowDevicesDialog()
    {
        if (_devicesForm is { IsDisposed: false })
        {
            _devicesForm.Activate();
            return;
        }

        _devicesForm = new DevicesForm(_monitorService, _loc, async _ =>
        {
            _lastStatuses = null;
            RenderConnectingState();
            await PollNowAsync();
        });
        _devicesForm.FormClosed += (_, _) => _devicesForm = null;
        _devicesForm.Show();
    }

    private void ShowAboutDialog()
    {
        if (_aboutForm is { IsDisposed: false })
        {
            _aboutForm.Activate();
            return;
        }

        _aboutForm = new AboutForm(_loc);
        _aboutForm.FormClosed += (_, _) => _aboutForm = null;
        _aboutForm.Show();
    }

    private async Task PollNowAsync()
    {
        if (_isBusy || _shutdownCts.IsCancellationRequested)
            return;

        _isBusy = true;
        try
        {
            var statuses = await _monitorService.PollPinnedDevicesAsync(_shutdownCts.Token);
            _lastStatuses = statuses;
            EvaluateLowBatteryAlerts(statuses);
            RenderLastState();
        }
        catch (OperationCanceledException)
        {
            // Shutting down cleanly.
        }
        catch (Exception ex)
        {
            _logger.Error("Unhandled error while polling battery.", ex);
            RenderConnectingState(_loc.Format("Status_Error", _loc.Format("Error_Unexpected", ex.GetType().Name)));
        }
        finally
        {
            _isBusy = false;
        }
    }

    private void EvaluateLowBatteryAlerts(IReadOnlyList<DeviceBatteryStatus> statuses)
    {
        if (!_monitorService.Settings.LowBatteryNotificationsEnabled)
            return;

        foreach (var status in statuses)
        {
            if (!status.Result.IsSuccess || status.Result.Reading is not { } reading)
                continue;

            ulong address = status.Device.BluetoothAddress;

            if (reading.IsCharging || reading.Percent > LowBatteryResetPercent)
            {
                _lowBatteryNotifiedAddresses.Remove(address);
                continue;
            }

            if (reading.Percent <= LowBatteryThresholdPercent && _lowBatteryNotifiedAddresses.Add(address))
            {
                string title = _loc.Get("Notify_LowBatteryTitle");
                string body = _loc.Format("Notify_LowBatteryBody", status.Device.Name, reading.Percent);
                _logger.Info($"Triggering low battery alert for '{status.Device.Name}' ({reading.Percent}%).");
                _ = ShowTransientBalloonAsync(title, body);
            }
        }
    }

    private async Task ShowTransientBalloonAsync(string title, string message)
    {
        try
        {
            using var notifier = new NotifyIcon
            {
                Icon = TryLoadAppIcon(),
                Text = "HyperState",
                Visible = true
            };

            notifier.ShowBalloonTip(5000, title, message, ToolTipIcon.Warning);

            // Brief pause so Windows 11 commits the notification to Action Center, then hide immediately
            // so no duplicate tray icon remains on the taskbar.
            await Task.Delay(700, _shutdownCts.Token);
            notifier.Visible = false;
        }
        catch (OperationCanceledException)
        {
            // App closing.
        }
        catch (Exception ex)
        {
            _logger.Warn($"Failed to display low battery notification: {ex.Message}");
        }
    }

    private static Icon TryLoadAppIcon()
    {
        if (!string.IsNullOrWhiteSpace(Environment.ProcessPath))
        {
            try
            {
                var extracted = Icon.ExtractAssociatedIcon(Environment.ProcessPath);
                if (extracted is not null)
                    return extracted;
            }
            catch { /* fallback below */ }
        }

        return SystemIcons.Information;
    }

    private void RenderConnectingState(string? overrideTooltip = null)
    {
        var pinned = _monitorService.GetPinnedDevices();
        var slots = pinned.Count > 0
            ? pinned.Select(d => new TaskbarDeviceSlot(d.Category, null, false)).ToArray()
            : new[] { new TaskbarDeviceSlot(_monitorService.Settings.SelectedDeviceCategory, null, false) };

        _widget.UpdateSlots(slots, overrideTooltip ?? _loc.Get("Status_Connecting"));
    }

    private void RenderLastState()
    {
        if (_lastStatuses is null)
        {
            RenderConnectingState();
            return;
        }

        if (_lastStatuses.Count == 0)
        {
            _widget.UpdateSlots(
                new[] { new TaskbarDeviceSlot(DeviceCategory.Headphones, null, false) },
                _loc.Get("Status_NoDevice"));
            return;
        }

        var slots = new List<TaskbarDeviceSlot>(_lastStatuses.Count);
        var tooltipLines = new List<string>(_lastStatuses.Count);

        foreach (var status in _lastStatuses)
        {
            if (status.Result.IsSuccess && status.Result.Reading is { } reading)
            {
                slots.Add(new TaskbarDeviceSlot(status.Device.Category, reading.Percent, reading.IsCharging));
                tooltipLines.Add(reading.IsCharging
                    ? _loc.Format("Status_BatteryCharging", status.Device.Name, reading.Percent)
                    : _loc.Format("Status_Battery", status.Device.Name, reading.Percent));
            }
            else
            {
                slots.Add(new TaskbarDeviceSlot(status.Device.Category, null, false));
                string errLine = status.Result.ErrorKind switch
                {
                    PollErrorKind.DeviceNotFound => _loc.Format("Status_Offline", status.Device.Name),
                    PollErrorKind.AuthTimeout    => $"{status.Device.Name}: {_loc.Get("Error_AuthTimeout")}",
                    PollErrorKind.ReadTimeout    => $"{status.Device.Name}: {_loc.Get("Error_ReadTimeout")}",
                    PollErrorKind.GattError      => $"{status.Device.Name}: {_loc.Format("Error_Gatt", status.Result.ErrorDetail ?? "Unknown")}",
                    _                            => $"{status.Device.Name}: {_loc.Format("Error_Unexpected", status.Result.ErrorDetail ?? "Unknown")}"
                };
                tooltipLines.Add(errLine);
            }
        }

        _widget.UpdateSlots(slots, string.Join(Environment.NewLine, tooltipLines));
    }

    private void ExitApp()
    {
        _shutdownCts.Cancel();
        _loc.LanguageChanged -= OnLanguageChanged;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _pollTimer.Stop();
        _pollTimer.Dispose();
        _devicesForm?.Close();
        _devicesForm?.Dispose();
        _aboutForm?.Close();
        _aboutForm?.Dispose();
        _widget.Dispose();
        _menu.Dispose();
        _shutdownCts.Dispose();
        Application.Exit();
    }
}
