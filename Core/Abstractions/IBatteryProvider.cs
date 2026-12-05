using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using HyperState.Core.Models;
using Windows.Devices.Bluetooth.Advertisement;

namespace HyperState.Core.Abstractions;

/// <summary>
/// Pluggable battery provider for a specific wireless device protocol.
/// Implement this interface to add support for additional vendors, GATT profiles, or OS APIs.
/// </summary>
public interface IBatteryProvider
{
    /// <summary>Unique stable identifier persisted in user settings (e.g. "jieli-rcsp", "windows-bt-pnp", "ble-battery").</summary>
    string Id { get; }

    /// <summary>Human-readable protocol/vendor name displayed in the device picker.</summary>
    string DisplayName { get; }

    /// <summary>Primary GATT service UUID exposed by compatible BLE devices, or <see cref="Guid.Empty"/> for non-GATT providers.</summary>
    Guid ServiceUuid { get; }

    /// <summary>Relative matching priority when a device supports multiple providers (higher wins).</summary>
    int Priority { get; }

    /// <summary>
    /// Fast heuristic check against a BLE advertisement packet to identify candidate devices
    /// before opening a GATT connection.
    /// </summary>
    bool MatchesAdvertisement(BluetoothLEAdvertisementReceivedEventArgs advertisement);

    /// <summary>
    /// Optional direct device discovery for OS-level providers (such as Windows Bluetooth Classic PnP)
    /// that do not rely on BLE GATT scanning.
    /// </summary>
    Task<IReadOnlyList<DeviceInfo>> DiscoverDirectlyAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DeviceInfo>>(Array.Empty<DeviceInfo>());

    /// <summary>
    /// Connects to or queries the device at <paramref name="bluetoothAddress"/> and reads its current battery level.
    /// </summary>
    Task<PollResult> ReadBatteryAsync(ulong bluetoothAddress, CancellationToken cancellationToken);
}
