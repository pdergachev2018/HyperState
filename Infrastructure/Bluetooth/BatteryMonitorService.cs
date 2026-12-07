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
/// Coordinates multi-device pinning, discovery, and MTA background polling across all registered <see cref="IBatteryProvider"/>s.
/// </summary>
public sealed class BatteryMonitorService
{
    public const int MaxPinnedDevices = 4;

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
        MigrateLegacySingleDeviceIfNeeded();
    }

    public IReadOnlyList<DeviceInfo> GetPinnedDevices()
    {
        var result = new List<DeviceInfo>();
        foreach (var entry in Settings.PinnedDevices.Take(MaxPinnedDevices))
        {
            if (entry.BluetoothAddress == 0)
                continue;

            string providerId = string.IsNullOrWhiteSpace(entry.ProviderId)
                ? _orderedProviders.First().Id
                : entry.ProviderId;
            string providerName = _providersById.TryGetValue(providerId, out var provider)
                ? provider.DisplayName
                : providerId;
            string name = string.IsNullOrWhiteSpace(entry.Name)
                ? DeviceInfo.FormatAddress(entry.BluetoothAddress)
                : entry.Name;
            DeviceCategory category = entry.Category != DeviceCategory.Unknown
                ? entry.Category
                : DeviceCategoryDetector.FromName(name);

            result.Add(new DeviceInfo(entry.BluetoothAddress, name, providerId, providerName, category));
        }

        return result;
    }

    public void SetPinnedDevices(IEnumerable<DeviceInfo> devices)
    {
        var unique = devices
            .GroupBy(d => d.BluetoothAddress)
            .Select(g => g.First())
            .Take(MaxPinnedDevices)
            .ToList();

        Settings.PinnedDevices = unique.Select(d => new PinnedDeviceSetting
        {
            BluetoothAddress = d.BluetoothAddress,
            Name = d.Name,
            ProviderId = d.ProviderId,
            Category = d.Category
        }).ToList();

        // Keep legacy fields synchronized with the primary device for clean forward/backward readability.
        var primary = unique.FirstOrDefault();
        Settings.SelectedDeviceAddress = primary?.BluetoothAddress;
        Settings.SelectedDeviceName = primary?.Name;
        Settings.SelectedProviderId = primary?.ProviderId;
        Settings.SelectedDeviceCategory = primary?.Category ?? DeviceCategory.Headphones;

        _settingsStore.Save(Settings);
        _logger.Info($"Updated pinned devices ({unique.Count}): {string.Join(", ", unique.Select(d => $"{d.Name} [{d.ProviderId}]"))}");
    }

    public void SaveSettings() => _settingsStore.Save(Settings);

    public async Task<IReadOnlyList<DeviceInfo>> ScanDevicesAsync(CancellationToken cancellationToken)
    {
        var found = await _discoveryService.DiscoverAsync(TimeSpan.FromSeconds(4), cancellationToken);
        DiscoveredDevices = found;

        // First-run convenience: auto-pin the highest-priority discovered device when none are configured yet.
        if (Settings.PinnedDevices.Count == 0 && found.Count > 0)
        {
            SetPinnedDevices(new[] { found[0] });
        }

        return found;
    }

    public async Task<IReadOnlyList<DeviceBatteryStatus>> PollPinnedDevicesAsync(CancellationToken cancellationToken)
    {
        if (Settings.PinnedDevices.Count == 0)
        {
            await ScanDevicesAsync(cancellationToken);
        }

        var pinned = GetPinnedDevices();
        if (pinned.Count == 0)
            return Array.Empty<DeviceBatteryStatus>();

        var statuses = new List<DeviceBatteryStatus>(pinned.Count);
        foreach (var device in pinned)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!_providersById.TryGetValue(device.ProviderId, out var provider))
            {
                provider = _orderedProviders.First();
            }

            // Run WinRT BLE / HID calls strictly on an MTA threadpool thread, sequentially to avoid BLE radio contention.
            var result = await Task.Run(() => provider.ReadBatteryAsync(device.BluetoothAddress, cancellationToken), cancellationToken);
            statuses.Add(new DeviceBatteryStatus(device, result));
        }

        return statuses;
    }

    private void MigrateLegacySingleDeviceIfNeeded()
    {
        if (Settings.PinnedDevices.Count > 0 || !Settings.SelectedDeviceAddress.HasValue)
            return;

        string name = string.IsNullOrWhiteSpace(Settings.SelectedDeviceName)
            ? DeviceInfo.FormatAddress(Settings.SelectedDeviceAddress.Value)
            : Settings.SelectedDeviceName;
        string providerId = Settings.SelectedProviderId ?? _orderedProviders.First().Id;
        DeviceCategory category = Settings.SelectedDeviceCategory != DeviceCategory.Unknown
            ? Settings.SelectedDeviceCategory
            : DeviceCategoryDetector.FromName(name);

        Settings.PinnedDevices.Add(new PinnedDeviceSetting
        {
            BluetoothAddress = Settings.SelectedDeviceAddress.Value,
            Name = name,
            ProviderId = providerId,
            Category = category
        });
        _settingsStore.Save(Settings);
        _logger.Info($"Migrated v1.0 device '{name}' into PinnedDevices.");
    }
}
