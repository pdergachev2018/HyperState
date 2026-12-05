using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using HyperState.Core.Abstractions;
using HyperState.Core.Models;
using HyperState.Infrastructure.Diagnostics;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Enumeration;

namespace HyperState.Infrastructure.Bluetooth.Providers;

/// <summary>
/// Universal battery provider using Windows' native PnP Bluetooth battery property
/// (<c>DEVPKEY_Bluetooth_Battery</c>, <c>{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2</c>).
/// Supports paired Bluetooth Classic headsets (HFP), keyboards, mice, gamepads, and speakers
/// without requiring custom BLE GATT protocols.
/// </summary>
public sealed partial class WindowsBluetoothPnPBatteryProvider : IBatteryProvider
{
    public const string ProviderId = "windows-bt-pnp";

    private const string BatteryPropertyKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";
    private const string DeviceInstanceIdKey = "System.Devices.DeviceInstanceId";
    private const string ContainerIdKey = "System.Devices.ContainerId";
    private const string ConnectedKey = "System.Devices.Connected";
    private const string AepCategoryKey = "System.Devices.Aep.Category";

    private static readonly string[] RequestedProperties =
    {
        BatteryPropertyKey,
        DeviceInstanceIdKey,
        ContainerIdKey,
        ConnectedKey,
        AepCategoryKey
    };

    private static readonly string[] AudioSuffixesToStrip =
    {
        " Hands-Free AG Audio",
        " Hands-Free HF Audio",
        " Hands-Free",
        " Stereo",
        " Avrcp Transport",
        " LE"
    };

    private readonly AppLogger _logger;

    public WindowsBluetoothPnPBatteryProvider(AppLogger logger)
    {
        _logger = logger;
    }

    public string Id => ProviderId;

    public string DisplayName => "Windows Bluetooth";

    public Guid ServiceUuid => Guid.Empty;

    public int Priority => 75;

    public bool MatchesAdvertisement(BluetoothLEAdvertisementReceivedEventArgs advertisement) => false;

    public async Task<IReadOnlyList<DeviceInfo>> DiscoverDirectlyAsync(CancellationToken cancellationToken)
    {
        var discovered = new Dictionary<ulong, DeviceInfo>();

        try
        {
            var nodes = await FindBatteryNodesAsync(cancellationToken);
            foreach (var node in nodes)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Ignore disconnected PnP nodes so stale cached battery values aren't surfaced.
                if (node.Properties.TryGetValue(ConnectedKey, out object? connObj) && connObj is bool nodeConn && !nodeConn)
                    continue;

                if (!TryExtractBluetoothAddress(node, out ulong address) || address == 0)
                    continue;

                if (discovered.ContainsKey(address))
                    continue;

                var resolved = await ResolveNameAndCategoryAsync(address, node, cancellationToken);
                if (resolved is null)
                    continue;

                var (cleanName, category) = resolved.Value;
                discovered[address] = new DeviceInfo(address, cleanName, ProviderId, DisplayName, category);
                _logger.Info($"[WinBT-PnP] Discovered '{cleanName}' ({DeviceInfo.FormatAddress(address)}), category={category}.");
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Warn($"[WinBT-PnP] PnP discovery failed: {ex.Message}");
        }

        return discovered.Values.ToList();
    }

    public async Task<PollResult> ReadBatteryAsync(ulong bluetoothAddress, CancellationToken cancellationToken)
    {
        _logger.Info($"[WinBT-PnP] Poll start for {DeviceInfo.FormatAddress(bluetoothAddress)}");

        try
        {
            bool? isConnected = await CheckConnectionStatusAsync(bluetoothAddress, cancellationToken);
            if (isConnected == false)
            {
                _logger.Info($"[WinBT-PnP] Device {DeviceInfo.FormatAddress(bluetoothAddress)} is currently disconnected.");
                return PollResult.Failure(PollErrorKind.DeviceNotFound);
            }

            var nodes = await FindBatteryNodesAsync(cancellationToken);
            foreach (var node in nodes)
            {
                if (!TryExtractBluetoothAddress(node, out ulong address) || address != bluetoothAddress)
                    continue;

                // If Windows explicitly reports this PnP node as disconnected, skip stale cached battery values.
                if (node.Properties.TryGetValue(ConnectedKey, out object? connObj) && connObj is bool nodeConn && !nodeConn)
                    continue;

                if (TryReadBatteryByte(node, out int percent))
                {
                    _logger.Info($"[WinBT-PnP] Battery read: {percent}%");
                    return PollResult.Success(new BatteryReading(percent, false, DateTimeOffset.UtcNow, ProviderId));
                }
            }

            return PollResult.Failure(PollErrorKind.DeviceNotFound);
        }
        catch (OperationCanceledException)
        {
            return PollResult.Failure(PollErrorKind.ReadTimeout, "Cancelled");
        }
        catch (Exception ex)
        {
            _logger.Error("[WinBT-PnP] Error reading PnP battery property.", ex);
            return PollResult.Failure(PollErrorKind.UnexpectedError, ex.GetType().Name);
        }
    }

    private static async Task<List<DeviceInformation>> FindBatteryNodesAsync(CancellationToken cancellationToken)
    {
        const string aqsFilter = "System.Devices.Present:=System.StructuredQueryType.Boolean#True";
        var allPresent = await DeviceInformation
            .FindAllAsync(aqsFilter, RequestedProperties, DeviceInformationKind.Device)
            .AsTask(cancellationToken);

        var result = new List<DeviceInformation>();
        foreach (var info in allPresent)
        {
            if (!TryReadBatteryByte(info, out _))
                continue;

            if (info.Properties.TryGetValue(DeviceInstanceIdKey, out object? idObj) &&
                idObj is string instanceId &&
                (instanceId.StartsWith("BTHENUM\\", StringComparison.OrdinalIgnoreCase) ||
                 instanceId.StartsWith("BTHLE\\", StringComparison.OrdinalIgnoreCase) ||
                 instanceId.StartsWith("BTHLEDEVICE\\", StringComparison.OrdinalIgnoreCase)))
            {
                result.Add(info);
            }
        }

        return result;
    }

    private static bool TryReadBatteryByte(DeviceInformation info, out int percent)
    {
        percent = 0;
        if (!info.Properties.TryGetValue(BatteryPropertyKey, out object? value) || value is null)
            return false;

        try
        {
            int raw = Convert.ToInt32(value, CultureInfo.InvariantCulture);
            if (raw < 0 || raw > 100)
                return false;

            percent = raw;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryExtractBluetoothAddress(DeviceInformation info, out ulong address)
    {
        address = 0;
        if (!info.Properties.TryGetValue(DeviceInstanceIdKey, out object? idObj) || idObj is not string instanceId)
            return false;

        // Matches standard Windows Bluetooth instance IDs:
        // BTHENUM\{0000111e-...}_..._AABBCCDDEEFF\... or BTHLE\DEV_AABBCCDDEEFF\...
        var match = BluetoothMacRegex().Match(instanceId);
        if (!match.Success)
            return false;

        return ulong.TryParse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out address);
    }

    private static async Task<bool?> CheckConnectionStatusAsync(ulong address, CancellationToken cancellationToken)
    {
        try
        {
            using var classicDevice = await BluetoothDevice.FromBluetoothAddressAsync(address).AsTask(cancellationToken);
            if (classicDevice is not null)
                return classicDevice.ConnectionStatus == BluetoothConnectionStatus.Connected;
        }
        catch { /* try BLE */ }

        try
        {
            using var bleDevice = await BluetoothLEDevice.FromBluetoothAddressAsync(address).AsTask(cancellationToken);
            if (bleDevice is not null)
                return bleDevice.ConnectionStatus == BluetoothConnectionStatus.Connected;
        }
        catch { /* fall back to PnP node state */ }

        return null;
    }

    private static async Task<(string Name, DeviceCategory Category)?> ResolveNameAndCategoryAsync(
        ulong address,
        DeviceInformation pnpNode,
        CancellationToken cancellationToken)
    {
        // Verify the physical device is actually connected (checks both Classic Bluetooth and BLE).
        bool? liveConnected = await CheckConnectionStatusAsync(address, cancellationToken);
        if (liveConnected != true)
            return null;

        string name = CleanFriendlyName(pnpNode.Name);
        BluetoothClassOfDevice? cod = null;

        try
        {
            using var classicDevice = await BluetoothDevice.FromBluetoothAddressAsync(address).AsTask(cancellationToken);
            if (classicDevice is not null)
            {
                // Exclude smartphones (Phone Link) and other PCs — they are not wireless peripherals and often fail battery reads.
                if (classicDevice.ClassOfDevice?.MajorClass is BluetoothMajorClass.Phone
                    or BluetoothMajorClass.Computer
                    or BluetoothMajorClass.NetworkAccessPoint)
                {
                    return null;
                }

                if (!string.IsNullOrWhiteSpace(classicDevice.Name))
                    name = CleanFriendlyName(classicDevice.Name);
                cod = classicDevice.ClassOfDevice;
            }
        }
        catch { /* ignore */ }

        try
        {
            using var bleDevice = await BluetoothLEDevice.FromBluetoothAddressAsync(address).AsTask(cancellationToken);
            if (bleDevice is not null)
            {
                if (bleDevice.Appearance?.RawValue is >= 0x0040 and <= 0x00BF)
                    return null;

                if (string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(bleDevice.Name))
                    name = CleanFriendlyName(bleDevice.Name);
            }
        }
        catch { /* ignore */ }

        IEnumerable<string>? aepCategories = null;
        if (pnpNode.Properties.TryGetValue(AepCategoryKey, out object? catObj))
        {
            aepCategories = catObj switch
            {
                string[] arr => arr,
                IEnumerable<string> seq => seq,
                string single => new[] { single },
                _ => null
            };
        }

        if (aepCategories is not null &&
            aepCategories.Any(c => c.Contains("Phone", StringComparison.OrdinalIgnoreCase) ||
                                   c.Contains("Computer", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(name))
            name = DeviceInfo.FormatAddress(address);

        DeviceCategory category = DeviceCategoryDetector.Resolve(
            name,
            classOfDevice: cod,
            aepCategories: aepCategories);

        return (name, category);
    }

    private static string CleanFriendlyName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return string.Empty;

        string cleaned = rawName.Trim();
        foreach (string suffix in AudioSuffixesToStrip)
        {
            if (cleaned.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                cleaned = cleaned[..^suffix.Length].Trim();
            }
        }

        return cleaned;
    }

    [GeneratedRegex(@"(?:DEV_|_|&)([0-9A-Fa-f]{12})(?:\\|&|_|$)", RegexOptions.CultureInvariant)]
    private static partial Regex BluetoothMacRegex();
}
