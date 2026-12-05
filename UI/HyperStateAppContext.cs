using System;
using System.Collections.Generic;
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
/// Main WinForms application context coordinating the taskbar widget, context menu,
/// periodic BLE polling, device discovery, localization, and Windows startup integration.
/// </summary>
public sealed class HyperStateAppContext : ApplicationContext
{
    private readonly BatteryMonitorService _monitorService;
    private readonly IStartupManager _startupManager;
    private readonly LocalizationManager _loc;
    private readonly AppLogger _logger;
    private readonly CancellationTokenSource _shutdownCts = new();

    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _refreshItem;
    private readonly ToolStripMenuItem _devicesItem;
    private readonly ToolStripMenuItem _settingsMenu;
    private readonly ToolStripMenuItem _languageMenu;
    private readonly List<ToolStripMenuItem> _languageItems = new();
    private readonly ToolStripMenuItem _startupItem;
    private readonly ToolStripMenuItem _enableLogItem;
    private readonly ToolStripMenuItem _openLogItem;
    private readonly ToolStripMenuItem _aboutItem;
    private readonly ToolStripMenuItem _exitItem;

    private readonly TaskbarBatteryWidget _widget;
    private readonly System.Windows.Forms.Timer _pollTimer;

    private DevicesForm? _devicesForm;
    private AboutForm? _aboutForm;
    private bool _isBusy;
    private PollResult? _lastPollResult;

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

        _widget = new TaskbarBatteryWidget(_menu, () => _ = PollNowAsync(), _logger);

        _loc.LanguageChanged += OnLanguageChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        ApplyLocalizedStrings();
        _widget.UpdateState(null, false, GetCurrentCategory(), _loc.Get("Status_Connecting"));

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
            RenderLastState();
        }
    }

    private void ApplyLocalizedStrings()
    {
        _refreshItem.Text = _loc.Get("Menu_RefreshNow");
        _devicesItem.Text = $"{_loc.Get("Devices_Title")}...";
        _settingsMenu.Text = _loc.Get("Menu_Settings");
        _languageMenu.Text = _loc.Get("Menu_Language");
        _startupItem.Text = _loc.Get("Menu_StartWithWindows");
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
            _widget.UpdateState(null, false, GetCurrentCategory(), _loc.Get("Status_Connecting"));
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
            var result = await _monitorService.PollCurrentDeviceAsync(_shutdownCts.Token);
            _lastPollResult = result;
            RenderLastState();
        }
        catch (OperationCanceledException)
        {
            // Shutting down cleanly.
        }
        catch (Exception ex)
        {
            _logger.Error("Unhandled error while polling battery.", ex);
            _lastPollResult = PollResult.Failure(PollErrorKind.UnexpectedError, ex.GetType().Name);
            RenderLastState();
        }
        finally
        {
            _isBusy = false;
        }
    }

    private DeviceCategory GetCurrentCategory() =>
        _monitorService.GetSelectedDevice()?.Category ?? _monitorService.Settings.SelectedDeviceCategory;

    private void RenderLastState()
    {
        var category = GetCurrentCategory();

        if (_lastPollResult is null)
        {
            _widget.UpdateState(null, false, category, _loc.Get("Status_Connecting"));
            return;
        }

        var selected = _monitorService.GetSelectedDevice();
        string deviceName = selected?.Name ?? "HyperState";

        if (_lastPollResult.IsSuccess && _lastPollResult.Reading is { } reading)
        {
            string tooltip = reading.IsCharging
                ? _loc.Format("Status_BatteryCharging", deviceName, reading.Percent)
                : _loc.Format("Status_Battery", deviceName, reading.Percent);
            _widget.UpdateState(reading.Percent, reading.IsCharging, category, tooltip);
            return;
        }

        string errorTooltip = _lastPollResult.ErrorKind switch
        {
            PollErrorKind.NoDeviceSelected => _loc.Get("Status_NoDevice"),
            PollErrorKind.DeviceNotFound => _loc.Format("Status_Offline", deviceName),
            PollErrorKind.AuthTimeout => _loc.Format("Status_Error", _loc.Get("Error_AuthTimeout")),
            PollErrorKind.ReadTimeout => _loc.Format("Status_Error", _loc.Get("Error_ReadTimeout")),
            PollErrorKind.GattError => _loc.Format("Status_Error", _loc.Format("Error_Gatt", _lastPollResult.ErrorDetail ?? "Unknown")),
            _ => _loc.Format("Status_Error", _loc.Format("Error_Unexpected", _lastPollResult.ErrorDetail ?? "Unknown"))
        };

        _widget.UpdateState(null, false, category, errorTooltip);
    }

    private void ExitApp()
    {
        _shutdownCts.Cancel();
        _loc.LanguageChanged -= OnLanguageChanged;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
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
