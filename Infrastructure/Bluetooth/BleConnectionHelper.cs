using System;
using System.Threading;
using System.Threading.Tasks;
using HyperState.Infrastructure.Diagnostics;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace HyperState.Infrastructure.Bluetooth;

/// <summary>
/// Shared BLE GATT connection helpers with automatic Public -> Random address fallback and safe disposal.
/// </summary>
internal static class BleConnectionHelper
{
    public static async Task<(BluetoothLEDevice? Device, GattDeviceServicesResult? ServicesResult)> ConnectAndGetServiceAsync(
        ulong bluetoothAddress,
        Guid serviceUuid,
        AppLogger logger,
        CancellationToken cancellationToken)
    {
        BluetoothLEDevice? device = await BluetoothLEDevice
            .FromBluetoothAddressAsync(bluetoothAddress)
            .AsTask(cancellationToken);

        GattDeviceServicesResult? servicesResult = null;
        if (device is not null)
        {
            servicesResult = await device
                .GetGattServicesForUuidAsync(serviceUuid, BluetoothCacheMode.Uncached)
                .AsTask(cancellationToken);

            if (servicesResult.Status == GattCommunicationStatus.Success && servicesResult.Services.Count > 0)
            {
                return (device, servicesResult);
            }
        }

        // Fallback to explicit Random address type if default failed or was unreachable.
        DisposeServices(servicesResult);
        device?.Dispose();

        device = await BluetoothLEDevice
            .FromBluetoothAddressAsync(bluetoothAddress, BluetoothAddressType.Random)
            .AsTask(cancellationToken);

        if (device is null)
        {
            logger.Warn($"BLE device {Core.Models.DeviceInfo.FormatAddress(bluetoothAddress)} not found.");
            return (null, null);
        }

        servicesResult = await device
            .GetGattServicesForUuidAsync(serviceUuid, BluetoothCacheMode.Uncached)
            .AsTask(cancellationToken);

        return (device, servicesResult);
    }

    public static void DisposeServices(GattDeviceServicesResult? servicesResult)
    {
        if (servicesResult?.Services is null)
            return;

        foreach (var service in servicesResult.Services)
        {
            try { service.Dispose(); }
            catch { /* ignore disposal errors */ }
        }
    }
}
