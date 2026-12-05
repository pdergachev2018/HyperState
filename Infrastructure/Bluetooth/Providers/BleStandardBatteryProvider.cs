using System;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using HyperState.Core.Abstractions;
using HyperState.Core.Models;
using HyperState.Infrastructure.Diagnostics;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace HyperState.Infrastructure.Bluetooth.Providers;

/// <summary>
/// Universal battery provider for any BLE headset or peripheral implementing the
/// standard Bluetooth SIG Battery Service (UUID 0x180F, Battery Level 0x2A19, optional Power State 0x2A1A).
/// </summary>
public sealed class BleStandardBatteryProvider : IBatteryProvider
{
    public const string ProviderId = "ble-battery";

    private static readonly Guid BatteryServiceUuid     = Guid.Parse("0000180f-0000-1000-8000-00805f9b34fb");
    private static readonly Guid BatteryLevelCharUuid   = Guid.Parse("00002a19-0000-1000-8000-00805f9b34fb");
    private static readonly Guid BatteryPowerStateUuid  = Guid.Parse("00002a1a-0000-1000-8000-00805f9b34fb");

    private readonly AppLogger _logger;

    public BleStandardBatteryProvider(AppLogger logger)
    {
        _logger = logger;
    }

    public string Id => ProviderId;

    public string DisplayName => "BLE Battery Service";

    public Guid ServiceUuid => BatteryServiceUuid;

    public int Priority => 50;

    public bool MatchesAdvertisement(BluetoothLEAdvertisementReceivedEventArgs advertisement) =>
        advertisement.Advertisement.ServiceUuids.Contains(BatteryServiceUuid);

    public async Task<PollResult> ReadBatteryAsync(ulong bluetoothAddress, CancellationToken cancellationToken)
    {
        _logger.Info($"[BLE-BAS] Poll start for {DeviceInfo.FormatAddress(bluetoothAddress)}");

        BluetoothLEDevice? device = null;
        GattDeviceServicesResult? servicesResult = null;

        try
        {
            (device, servicesResult) = await BleConnectionHelper.ConnectAndGetServiceAsync(
                bluetoothAddress,
                BatteryServiceUuid,
                _logger,
                cancellationToken);

            if (device is null)
                return PollResult.Failure(PollErrorKind.DeviceNotFound);

            if (servicesResult is null || servicesResult.Status != GattCommunicationStatus.Success)
                return PollResult.Failure(PollErrorKind.GattError, servicesResult?.Status.ToString() ?? "Unreachable");

            var service = servicesResult.Services.FirstOrDefault();
            if (service is null)
                return PollResult.Failure(PollErrorKind.GattError, "Service 0x180F not found");

            var charsResult = await service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached).AsTask(cancellationToken);
            if (charsResult.Status != GattCommunicationStatus.Success)
                return PollResult.Failure(PollErrorKind.GattError, charsResult.Status.ToString());

            var levelChar = charsResult.Characteristics.FirstOrDefault(c => c.Uuid == BatteryLevelCharUuid);
            if (levelChar is null)
                return PollResult.Failure(PollErrorKind.GattError, "Characteristic 0x2A19 missing");

            var readResult = await levelChar.ReadValueAsync(BluetoothCacheMode.Uncached).AsTask(cancellationToken);
            if (readResult.Status != GattCommunicationStatus.Success || readResult.Value is null || readResult.Value.Length == 0)
                return PollResult.Failure(PollErrorKind.GattError, $"Read {readResult.Status}");

            byte[] levelBytes = readResult.Value.ToArray();
            int percent = Math.Clamp((int)levelBytes[0], 0, 100);

            bool isCharging = false;
            var powerStateChar = charsResult.Characteristics.FirstOrDefault(c => c.Uuid == BatteryPowerStateUuid);
            if (powerStateChar is not null)
            {
                var stateResult = await powerStateChar.ReadValueAsync(BluetoothCacheMode.Uncached).AsTask(cancellationToken);
                if (stateResult.Status == GattCommunicationStatus.Success && stateResult.Value is { Length: >= 1 })
                {
                    byte stateByte = stateResult.Value.ToArray()[0];
                    // Bluetooth BAS 0x2A1A: bits 4-5 == 0b11 indicates Charging.
                    isCharging = ((stateByte >> 4) & 0x03) == 0x03;
                }
            }

            _logger.Info($"[BLE-BAS] Battery parsed: percent={percent}%, charging={isCharging}");
            return PollResult.Success(new BatteryReading(percent, isCharging, DateTimeOffset.UtcNow, ProviderId));
        }
        catch (OperationCanceledException)
        {
            return PollResult.Failure(PollErrorKind.ReadTimeout, "Cancelled");
        }
        catch (Exception ex)
        {
            _logger.Error("[BLE-BAS] Unexpected error during poll.", ex);
            return PollResult.Failure(PollErrorKind.UnexpectedError, ex.GetType().Name);
        }
        finally
        {
            BleConnectionHelper.DisposeServices(servicesResult);
            device?.Dispose();
        }
    }
}
