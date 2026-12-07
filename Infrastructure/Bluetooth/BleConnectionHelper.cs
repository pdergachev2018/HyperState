using System;
using System.Threading;
using System.Threading.Tasks;
using HyperState.Core.Models;
using HyperState.Infrastructure.Diagnostics;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace HyperState.Infrastructure.Bluetooth;

/// <summary>
/// Shared BLE GATT connection helpers with automatic sleep/resume BLE advertisement cache warm-up,
/// Public/Random address type resolution, and safe GATT service disposal.
/// </summary>
internal static class BleConnectionHelper
{
    public static async Task<(BluetoothLEDevice? Device, GattDeviceServicesResult? ServicesResult)> ConnectAndGetServiceAsync(
        ulong bluetoothAddress,
        Guid serviceUuid,
        AppLogger logger,
        CancellationToken cancellationToken,
        bool allowCacheWarmup = true)
    {
        // 1. Fast path: try direct connection using Windows' cached address info.
        var (device, servicesResult) = await TryConnectOnceAsync(bluetoothAddress, null, serviceUuid, cancellationToken);
        if (device is not null && servicesResult is not null && servicesResult.Status == GattCommunicationStatus.Success)
            return (device, servicesResult);

        DisposeServices(servicesResult);
        device?.Dispose();

        // 2. Wake-from-sleep fallback (polling only): Windows clears its BLE advertisement cache after sleep/hibernate,
        // causing unbonded devices to return null/Unreachable until a fresh advertisement is observed.
        BluetoothAddressType? observedType = null;
        if (allowCacheWarmup)
        {
            logger.Info($"Direct BLE connect failed for {DeviceInfo.FormatAddress(bluetoothAddress)}; warming BLE cache with targeted scan...");
            observedType = await WaitForAdvertisementAsync(
                bluetoothAddress,
                TimeSpan.FromSeconds(4),
                logger,
                cancellationToken);

            if (observedType.HasValue)
            {
                BluetoothAddressType? typeToUse = observedType.Value == BluetoothAddressType.Unspecified
                    ? null
                    : observedType.Value;

                (device, servicesResult) = await TryConnectOnceAsync(bluetoothAddress, typeToUse, serviceUuid, cancellationToken);
                if (device is not null && servicesResult is not null && servicesResult.Status == GattCommunicationStatus.Success)
                    return (device, servicesResult);

                DisposeServices(servicesResult);
                device?.Dispose();
            }
        }

        // 3. Final fallback: explicitly try Random address type (if not already tried above).
        if (observedType != BluetoothAddressType.Random)
        {
            (device, servicesResult) = await TryConnectOnceAsync(bluetoothAddress, BluetoothAddressType.Random, serviceUuid, cancellationToken);
            if (device is not null && servicesResult is not null && servicesResult.Status == GattCommunicationStatus.Success)
                return (device, servicesResult);

            DisposeServices(servicesResult);
            device?.Dispose();
        }

        logger.Warn($"BLE device {DeviceInfo.FormatAddress(bluetoothAddress)} not found or unreachable.");
        return (null, null);
    }

    private static async Task<(BluetoothLEDevice? Device, GattDeviceServicesResult? ServicesResult)> TryConnectOnceAsync(
        ulong bluetoothAddress,
        BluetoothAddressType? addressType,
        Guid serviceUuid,
        CancellationToken cancellationToken)
    {
        BluetoothLEDevice? device = addressType.HasValue
            ? await BluetoothLEDevice.FromBluetoothAddressAsync(bluetoothAddress, addressType.Value).AsTask(cancellationToken)
            : await BluetoothLEDevice.FromBluetoothAddressAsync(bluetoothAddress).AsTask(cancellationToken);

        if (device is null)
            return (null, null);

        GattDeviceServicesResult servicesResult = await device
            .GetGattServicesForUuidAsync(serviceUuid, BluetoothCacheMode.Uncached)
            .AsTask(cancellationToken);

        return (device, servicesResult);
    }

    private static async Task<BluetoothAddressType?> WaitForAdvertisementAsync(
        ulong targetAddress,
        TimeSpan timeout,
        AppLogger logger,
        CancellationToken cancellationToken)
    {
        var tcs = new TaskCompletionSource<BluetoothAddressType>(TaskCreationOptions.RunContinuationsAsynchronously);
        var watcher = new BluetoothLEAdvertisementWatcher
        {
            ScanningMode = BluetoothLEScanningMode.Active
        };

        void OnReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
        {
            if (args.BluetoothAddress == targetAddress)
            {
                tcs.TrySetResult(args.BluetoothAddressType);
            }
        }

        watcher.Received += OnReceived;
        try
        {
            watcher.Start();

            using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var delayTask = Task.Delay(timeout, delayCts.Token);
            var completed = await Task.WhenAny(tcs.Task, delayTask);
            if (completed == tcs.Task)
            {
                delayCts.Cancel();
                var addrType = await tcs.Task;
                logger.Info($"Observed fresh BLE advertisement for {DeviceInfo.FormatAddress(targetAddress)} (type={addrType}).");
                return addrType;
            }

            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.Warn($"Targeted BLE advertisement scan failed: {ex.Message}");
            return null;
        }
        finally
        {
            try { watcher.Stop(); } catch { }
            watcher.Received -= OnReceived;
        }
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
