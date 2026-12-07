using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HyperState.Core.Abstractions;
using HyperState.Core.Models;
using HyperState.Infrastructure.Diagnostics;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;

namespace HyperState.Infrastructure.Bluetooth;

/// <summary>
/// Discovers compatible BLE headsets and peripherals from both live BLE advertisements
/// (including unbonded devices such as 2.4 GHz JieLi headsets) and Windows-paired BLE devices.
/// </summary>
public sealed class BleDeviceDiscoveryService : IDeviceDiscoveryService
{
    private readonly IReadOnlyList<IBatteryProvider> _providers;
    private readonly AppLogger _logger;
    private readonly ConcurrentDictionary<ulong, (string Name, IBatteryProvider Provider)> _knownBleDevices = new();

    private sealed class ScanCandidate
    {
        public ulong Address { get; init; }
        public string Name { get; set; } = string.Empty;
        public short BestRssi { get; set; } = short.MinValue;
        public bool IsPaired { get; set; }
        public IBatteryProvider? HintedProvider { get; set; }
    }

    public BleDeviceDiscoveryService(IEnumerable<IBatteryProvider> providers, AppLogger logger)
    {
        _providers = providers.OrderByDescending(p => p.Priority).ToArray();
        _logger = logger;
    }

    public Task<IReadOnlyList<DeviceInfo>> DiscoverAsync(TimeSpan scanDuration, CancellationToken cancellationToken) =>
        Task.Run(() => DiscoverCoreAsync(scanDuration, cancellationToken), cancellationToken);

    private async Task<IReadOnlyList<DeviceInfo>> DiscoverCoreAsync(TimeSpan scanDuration, CancellationToken cancellationToken)
    {
        _logger.Info($"Starting wireless device discovery (BLE scan={scanDuration.TotalSeconds:F1}s)...");
        var confirmed = new ConcurrentDictionary<ulong, DeviceInfo>();

        // 0. Run direct OS-level providers in parallel with strict per-provider timeout so none can block BLE discovery.
        var directTasks = _providers.Select(async provider =>
        {
            using var providerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            providerCts.CancelAfter(TimeSpan.FromSeconds(4));

            try
            {
                var discoverTask = provider.DiscoverDirectlyAsync(providerCts.Token);
                var completed = await Task.WhenAny(discoverTask, Task.Delay(TimeSpan.FromSeconds(4), cancellationToken));
                if (completed != discoverTask)
                {
                    _logger.Warn($"Direct discovery timed out for {provider.Id}.");
                    return;
                }

                var directDevices = await discoverTask;
                foreach (var device in directDevices)
                {
                    confirmed.AddOrUpdate(
                        device.BluetoothAddress,
                        device,
                        (_, existing) => GetPriority(device.ProviderId) > GetPriority(existing.ProviderId) ? device : existing);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.Warn($"Direct discovery cancelled on timeout for {provider.Id}.");
            }
            catch (Exception ex)
            {
                _logger.Warn($"Direct discovery failed for {provider.Id}: {ex.Message}");
            }
        }).ToArray();

        // Run BLE discovery concurrently alongside direct providers.
        var bleTask = DiscoverBleDevicesAsync(confirmed, scanDuration, cancellationToken);
        await Task.WhenAll(directTasks.Append(bleTask));

        var ordered = confirmed.Values
            .OrderByDescending(d => GetPriority(d.ProviderId))
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _logger.Info($"Device discovery finished: {ordered.Count} compatible device(s) found.");
        return ordered;
    }

    private async Task DiscoverBleDevicesAsync(
        ConcurrentDictionary<ulong, DeviceInfo> confirmed,
        TimeSpan scanDuration,
        CancellationToken cancellationToken)
    {
        var gattProviders = _providers.Where(p => p.ServiceUuid != Guid.Empty).ToArray();
        if (gattProviders.Length == 0)
            return;

        var candidates = new ConcurrentDictionary<ulong, ScanCandidate>();

        // 0. Seed previously confirmed BLE devices from this session so devices that briefly pause
        // advertising (e.g. right after a BLE link teardown or while another BT device is active) are still probed.
        foreach (var kv in _knownBleDevices)
        {
            candidates[kv.Key] = new ScanCandidate
            {
                Address = kv.Key,
                Name = kv.Value.Name,
                BestRssi = -50,
                HintedProvider = kv.Value.Provider
            };
        }

        // 1. Collect paired AND currently connected BLE devices (connected BLE devices stop advertising).
        await CollectKnownBleDevicesAsync(candidates, cancellationToken);

        // 2. Scan active BLE advertisements (covers unbonded devices like HATOR Hypergang 3 in 2.4 GHz mode).
        await ScanAdvertisementsAsync(candidates, gattProviders, scanDuration, cancellationToken);

        // 3. Probe promising candidates: provider-matched advertisements first, then paired BLE devices,
        // then nearby named unbonded BLE devices (some headsets advertise only LocalName without service UUIDs).
        var toProbe = candidates.Values
            .Where(c => c.HintedProvider is not null || c.IsPaired || !string.IsNullOrWhiteSpace(c.Name))
            .OrderByDescending(c => c.HintedProvider?.Priority ?? 0)
            .ThenByDescending(c => c.IsPaired ? 1 : 0)
            .ThenByDescending(c => c.BestRssi)
            .Take(15)
            .ToList();

        _logger.Info($"BLE scan complete: {candidates.Count} total seen, probing {toProbe.Count} candidate(s).");

        using var gate = new SemaphoreSlim(3, 3);
        var probeTasks = toProbe.Select(async candidate =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var deviceInfo = await ProbeCandidateAsync(candidate, gattProviders, cancellationToken);
                if (deviceInfo is not null)
                {
                    confirmed.AddOrUpdate(
                        deviceInfo.BluetoothAddress,
                        deviceInfo,
                        (_, existing) => GetPriority(deviceInfo.ProviderId) > GetPriority(existing.ProviderId) ? deviceInfo : existing);
                }
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(probeTasks);
    }

    private int GetPriority(string providerId) =>
        _providers.FirstOrDefault(p => p.Id == providerId)?.Priority ?? 0;

    private async Task CollectKnownBleDevicesAsync(
        ConcurrentDictionary<ulong, ScanCandidate> candidates,
        CancellationToken cancellationToken)
    {
        string[] selectors =
        {
            BluetoothLEDevice.GetDeviceSelectorFromPairingState(true),
            BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected)
        };

        foreach (string selector in selectors)
        {
            try
            {
                var devices = await DeviceInformation.FindAllAsync(selector).AsTask(cancellationToken);

                foreach (var info in devices)
                {
                    try
                    {
                        using var bleDevice = await BluetoothLEDevice.FromIdAsync(info.Id).AsTask(cancellationToken);
                        if (bleDevice is null || bleDevice.BluetoothAddress == 0)
                            continue;

                        candidates.AddOrUpdate(
                            bleDevice.BluetoothAddress,
                            addr => new ScanCandidate
                            {
                                Address = addr,
                                Name = string.IsNullOrWhiteSpace(bleDevice.Name) ? info.Name : bleDevice.Name,
                                IsPaired = true
                            },
                            (_, existing) =>
                            {
                                existing.IsPaired = true;
                                if (string.IsNullOrWhiteSpace(existing.Name))
                                    existing.Name = string.IsNullOrWhiteSpace(bleDevice.Name) ? info.Name : bleDevice.Name;
                                return existing;
                            });
                    }
                    catch
                    {
                        // Skip unreachable/stale BLE entries.
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Warn($"BLE device enumeration skipped: {ex.Message}");
            }
        }
    }

    private async Task ScanAdvertisementsAsync(
        ConcurrentDictionary<ulong, ScanCandidate> candidates,
        IReadOnlyList<IBatteryProvider> gattProviders,
        TimeSpan scanDuration,
        CancellationToken cancellationToken)
    {
        var watcher = new BluetoothLEAdvertisementWatcher
        {
            ScanningMode = BluetoothLEScanningMode.Active
        };

        void OnReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
        {
            try
            {
                IBatteryProvider? matched = gattProviders.FirstOrDefault(p => p.MatchesAdvertisement(args));
                string localName = args.Advertisement.LocalName?.Trim() ?? string.Empty;

                if (matched is null && string.IsNullOrEmpty(localName))
                    return;

                candidates.AddOrUpdate(
                    args.BluetoothAddress,
                    addr => new ScanCandidate
                    {
                        Address = addr,
                        Name = localName,
                        BestRssi = args.RawSignalStrengthInDBm,
                        HintedProvider = matched
                    },
                    (_, existing) =>
                    {
                        if (!string.IsNullOrEmpty(localName))
                            existing.Name = localName;
                        if (args.RawSignalStrengthInDBm > existing.BestRssi)
                            existing.BestRssi = args.RawSignalStrengthInDBm;
                        if (matched is not null && (existing.HintedProvider is null || matched.Priority > existing.HintedProvider.Priority))
                            existing.HintedProvider = matched;
                        return existing;
                    });
            }
            catch
            {
                // Ignore malformed advertisements.
            }
        }

        watcher.Received += OnReceived;
        try
        {
            watcher.Start();
            await Task.Delay(scanDuration, cancellationToken);
        }
        finally
        {
            try { watcher.Stop(); } catch { }
            watcher.Received -= OnReceived;
        }
    }

    private async Task<DeviceInfo?> ProbeCandidateAsync(
        ScanCandidate candidate,
        IReadOnlyList<IBatteryProvider> gattProviders,
        CancellationToken cancellationToken)
    {
        using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        probeCts.CancelAfter(TimeSpan.FromSeconds(6));

        // Try hinted provider first, then remaining GATT providers in priority order.
        var orderedProviders = candidate.HintedProvider is not null
            ? gattProviders.OrderByDescending(p => p.Id == candidate.HintedProvider.Id).ThenByDescending(p => p.Priority)
            : gattProviders.OrderByDescending(p => p.Priority);

        foreach (var provider in orderedProviders)
        {
            BluetoothLEDevice? device = null;
            GattDeviceServicesResult? servicesResult = null;
            try
            {
                (device, servicesResult) = await BleConnectionHelper.ConnectAndGetServiceAsync(
                    candidate.Address,
                    provider.ServiceUuid,
                    _logger,
                    probeCts.Token,
                    allowCacheWarmup: false);

                if (device is not null &&
                    servicesResult is not null &&
                    servicesResult.Status == GattCommunicationStatus.Success &&
                    servicesResult.Services.Count > 0)
                {
                    ushort? appearance = device.Appearance?.RawValue > 0 ? device.Appearance.RawValue : null;

                    // Skip phones (0x0040..0x007F) and computers (0x0080..0x00BF) such as Phone Link smartphones.
                    if (appearance is >= 0x0040 and <= 0x00BF)
                    {
                        _logger.Info($"Skipping phone/computer BLE device '{device.Name}' (appearance=0x{appearance:X4}).");
                        return null;
                    }

                    // For standard BLE Battery Service (0x180F), verify 0x2A19 is actually readable (filters out Phone Link / protected GATT endpoints).
                    if (provider.Id == Providers.BleStandardBatteryProvider.ProviderId)
                    {
                        bool readable = await VerifyBleBatteryReadableAsync(servicesResult.Services[0], probeCts.Token);
                        if (!readable)
                        {
                            _logger.Info($"Skipping BLE device '{device.Name}' ({DeviceInfo.FormatAddress(candidate.Address)}): 0x180F present but 0x2A19 unreadable.");
                            continue;
                        }
                    }

                    string resolvedName = !string.IsNullOrWhiteSpace(candidate.Name)
                        ? candidate.Name
                        : !string.IsNullOrWhiteSpace(device.Name)
                            ? device.Name
                            : DeviceInfo.FormatAddress(candidate.Address);

                    var fallbackCategory = provider.Id == Providers.JieLiRcspBatteryProvider.ProviderId
                        ? DeviceCategory.Headphones
                        : DeviceCategory.Unknown;

                    DeviceCategory category = DeviceCategoryDetector.Resolve(
                        resolvedName,
                        bleAppearance: appearance,
                        fallback: fallbackCategory);

                    _knownBleDevices[candidate.Address] = (resolvedName, provider);
                    _logger.Info($"Confirmed device '{resolvedName}' ({DeviceInfo.FormatAddress(candidate.Address)}) via {provider.DisplayName}, category={category}.");
                    return new DeviceInfo(candidate.Address, resolvedName, provider.Id, provider.DisplayName, category);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.Warn($"Probe timed out for {DeviceInfo.FormatAddress(candidate.Address)} ({provider.Id}).");
                break;
            }
            catch (Exception ex)
            {
                _logger.Warn($"Probe failed for {DeviceInfo.FormatAddress(candidate.Address)} ({provider.Id}): {ex.Message}");
            }
            finally
            {
                BleConnectionHelper.DisposeServices(servicesResult);
                device?.Dispose();
            }
        }

        return null;
    }

    private static async Task<bool> VerifyBleBatteryReadableAsync(GattDeviceService service, CancellationToken ct)
    {
        try
        {
            var charsResult = await service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached).AsTask(ct);
            if (charsResult.Status != GattCommunicationStatus.Success)
                return false;

            var batteryLevelGuid = Guid.Parse("00002a19-0000-1000-8000-00805f9b34fb");
            var levelChar = charsResult.Characteristics.FirstOrDefault(c => c.Uuid == batteryLevelGuid);
            if (levelChar is null)
                return false;

            var readResult = await levelChar.ReadValueAsync(BluetoothCacheMode.Uncached).AsTask(ct);
            return readResult.Status == GattCommunicationStatus.Success && readResult.Value is { Length: >= 1 };
        }
        catch
        {
            return false;
        }
    }
}
