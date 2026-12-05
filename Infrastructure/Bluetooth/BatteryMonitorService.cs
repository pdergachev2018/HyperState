using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HyperState.Core.Abstractions;
using HyperState.Core.Models;
using HyperState.Core.Settings;
using HyperState.Infrastructure.Diagnostics;

namespace HyperState.Infrastructure.Bluetooth;

/// <summary>
/// Coordinates device selection, discovery, and MTA background polling across all registered <see cref="IBatteryProvider"/>s.
/// </summary>
public sealed class BatteryMonitorService
{
    private readonly IReadOnlyDictionary<string, IBatteryProvider> _providersById;
    private readonly IReadOnlyList<IBatteryProvider> _orderedProviders;
    private readonly IDeviceDiscoveryService _discoveryService;
    private readonly ISettingsStore _settingsStore;
    private readonly AppLogger _logger;

    public AppSettings Settings { get; }
    public IReadOnlyList<DeviceInfo> DiscoveredDevices { get; private set; } = Array.Empty<DeviceInfo>();

    public BatteryMonitorService(
        IEnumerable<IBatteryProvider> providers,
        IDeviceDiscoveryService discoveryService,
        ISettingsStore settingsStore,
        AppLogger logger)
    {
        _orderedProviders = providers.OrderByDescending(p => p.Priority).ToArray();
        _providersById = _orderedProviders.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        _discoveryService = discoveryService;
        _settingsStore = settingsStore;
        _logger = logger;
        Settings = _settingsStore.Load();
    }

    public DeviceInfo? GetSelectedDevice()
    {
        if (!Settings.SelectedDeviceAddress.HasValue)
            return null;

        string providerId = Settings.SelectedProviderId ?? _orderedProviders.First().Id;
        string providerName = _providersById.TryGetValue(providerId, out var provider)
            ? provider.DisplayName
            : providerId;

        string name = string.IsNullOrWhiteSpace(Settings.SelectedDeviceName)
            ? DeviceInfo.FormatAddress(Settings.SelectedDeviceAddress.Value)
            : Settings.SelectedDeviceName;

        DeviceCategory category = Settings.SelectedDeviceCategory != DeviceCategory.Unknown
            ? Settings.SelectedDeviceCategory
            : DeviceCategoryDetector.FromName(name);

        return new DeviceInfo(Settings.SelectedDeviceAddress.Value, name, providerId, providerName, category);
    }

    public void SelectDevice(DeviceInfo device)
    {
        Settings.SelectedDeviceAddress = device.BluetoothAddress;
        Settings.SelectedDeviceName = device.Name;
        Settings.SelectedProviderId = device.ProviderId;
        Settings.SelectedDeviceCategory = device.Category;
        _settingsStore.Save(Settings);
        _logger.Info($"Selected device: '{device.Name}' ({device.FormattedAddress}) [{device.ProviderId}, {device.Category}]");
    }

    public void SaveSettings() => _settingsStore.Save(Settings);

    public async Task<IReadOnlyList<DeviceInfo>> ScanDevicesAsync(CancellationToken cancellationToken)
    {
        var found = await _discoveryService.DiscoverAsync(TimeSpan.FromSeconds(4), cancellationToken);
        DiscoveredDevices = found;

        // Auto-select the highest-priority discovered device when no device has been configured yet.
        if (!Settings.SelectedDeviceAddress.HasValue && found.Count > 0)
        {
            SelectDevice(found[0]);
        }

        return found;
    }

    public async Task<PollResult> PollCurrentDeviceAsync(CancellationToken cancellationToken)
    {
        // First-run convenience: auto-discover if no device is saved yet.
        if (!Settings.SelectedDeviceAddress.HasValue)
        {
            await ScanDevicesAsync(cancellationToken);
        }

        var selected = GetSelectedDevice();
        if (selected is null)
            return PollResult.Failure(PollErrorKind.NoDeviceSelected);

        if (!_providersById.TryGetValue(selected.ProviderId, out var provider))
        {
            provider = _orderedProviders.First();
        }

        // Run WinRT BLE calls strictly on an MTA threadpool thread, never on WinForms STA.
        return await Task.Run(() => provider.ReadBatteryAsync(selected.BluetoothAddress, cancellationToken), cancellationToken);
    }
}
