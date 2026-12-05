using System;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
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
/// Battery provider for wireless headsets using the JieLi RCSP BLE protocol
/// (e.g. HATOR Hypergang 3 Wireless and other Zhuhai Jieli chipset headsets exposing GATT service 0xAE00).
/// </summary>
public sealed class JieLiRcspBatteryProvider : IBatteryProvider
{
    public const string ProviderId = "jieli-rcsp";
    private const ushort JieLiCompanyId = 0x05D6;

    private static readonly Guid RcspServiceUuid = Guid.Parse("0000ae00-0000-1000-8000-00805f9b34fb");
    private static readonly Guid WriteCharUuid   = Guid.Parse("0000ae01-0000-1000-8000-00805f9b34fb");
    private static readonly Guid NotifyCharUuid  = Guid.Parse("0000ae02-0000-1000-8000-00805f9b34fb");
    private static readonly byte[] PassPacket    = { 0x02, 0x70, 0x61, 0x73, 0x73 }; // "\x02pass"

    private readonly AppLogger _logger;
    private int _sequenceNumber;

    public JieLiRcspBatteryProvider(AppLogger logger)
    {
        _logger = logger;
    }

    public string Id => ProviderId;

    public string DisplayName => "JieLi RCSP";

    public Guid ServiceUuid => RcspServiceUuid;

    public int Priority => 100;

    public bool MatchesAdvertisement(BluetoothLEAdvertisementReceivedEventArgs advertisement)
    {
        if (advertisement.Advertisement.ServiceUuids.Contains(RcspServiceUuid))
            return true;

        foreach (var mfg in advertisement.Advertisement.ManufacturerData)
        {
            if (mfg.CompanyId == JieLiCompanyId)
                return true;
        }

        return false;
    }

    public async Task<PollResult> ReadBatteryAsync(ulong bluetoothAddress, CancellationToken cancellationToken)
    {
        _logger.Info($"[JieLi] Poll start for {DeviceInfo.FormatAddress(bluetoothAddress)} (thread={Environment.CurrentManagedThreadId}, apartment={Thread.CurrentThread.GetApartmentState()})");

        BluetoothLEDevice? device = null;
        GattDeviceServicesResult? servicesResult = null;

        try
        {
            (device, servicesResult) = await BleConnectionHelper.ConnectAndGetServiceAsync(
                bluetoothAddress,
                RcspServiceUuid,
                _logger,
                cancellationToken);

            if (device is null)
                return PollResult.Failure(PollErrorKind.DeviceNotFound);

            if (servicesResult is null || servicesResult.Status != GattCommunicationStatus.Success)
                return PollResult.Failure(PollErrorKind.GattError, servicesResult?.Status.ToString() ?? "Unreachable");

            var service = servicesResult.Services.FirstOrDefault();
            if (service is null)
                return PollResult.Failure(PollErrorKind.GattError, "Service 0xAE00 not found");

            var charsResult = await service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached).AsTask(cancellationToken);
            _logger.Info($"[JieLi] GetCharacteristicsAsync: Status={charsResult.Status}, Count={charsResult.Characteristics.Count}");
            if (charsResult.Status != GattCommunicationStatus.Success)
                return PollResult.Failure(PollErrorKind.GattError, charsResult.Status.ToString());

            var writeChar = charsResult.Characteristics.FirstOrDefault(c => c.Uuid == WriteCharUuid);
            var notifyChar = charsResult.Characteristics.FirstOrDefault(c => c.Uuid == NotifyCharUuid);
            if (writeChar is null || notifyChar is null)
                return PollResult.Failure(PollErrorKind.GattError, "AE01/AE02 missing");

            using var gattSession = await GattSession.FromDeviceIdAsync(device.BluetoothDeviceId).AsTask(cancellationToken);
            _logger.Info($"[JieLi] GattSession: MaxPduSize={gattSession?.MaxPduSize}, Status={gattSession?.SessionStatus}");

            var authTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var advNotifyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var batteryTcs = new TaskCompletionSource<BatteryReading>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool advCharging = false;

            void OnValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
            {
                try
                {
                    byte[] data = args.CharacteristicValue.ToArray();
                    string preview = BitConverter.ToString(data, 0, Math.Min(data.Length, 48));
                    _logger.Info($"[JieLi] RX [{data.Length}B]: {preview}{(data.Length > 48 ? "..." : "")}");

                    if (data.Length == 17 && data[0] == 0x01)
                    {
                        _ = WritePacketAsync(writeChar, PassPacket, "auth pass");
                    }
                    else if (data.Length == 17 && data[0] == 0x00)
                    {
                        byte[] encrypted = JieLiRcspAuth.EncryptChallenge(data);
                        _ = WritePacketAsync(writeChar, encrypted, "auth response");
                    }
                    else if (data.Length == 5 && data[0] == 0x02 && data[1] == 0x70)
                    {
                        _logger.Info("[JieLi] Auth handshake completed.");
                        authTcs.TrySetResult(true);
                    }
                    else if (data.Length >= 5 && data[0] == 0xFE && data[1] == 0xDC && data[2] == 0xBA && data[4] == 0xC2)
                    {
                        if (data.Length >= 25)
                        {
                            byte advBattery = data[22];
                            advCharging = (advBattery & 0x80) != 0;
                            _logger.Info($"[JieLi] 0xC2 adv battery=0x{advBattery:X2} (advCharging={advCharging})");
                        }

                        advNotifyTcs.TrySetResult(true);
                    }
                    else if (data.Length >= 13 && data[0] == 0xFE && data[1] == 0xDC && data[2] == 0xBA && data[4] == 0x07)
                    {
                        if (TryParseBatteryTlv(data, out byte raw))
                        {
                            bool isCharging = ((raw & 0x80) != 0) || advCharging;
                            int percent = Math.Clamp(raw & 0x7F, 0, 100);
                            _logger.Info($"[JieLi] Battery parsed: raw=0x{raw:X2}, percent={percent}%, charging={isCharging}");
                            batteryTcs.TrySetResult(new BatteryReading(percent, isCharging, DateTimeOffset.UtcNow, ProviderId));
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.Error("[JieLi] Exception in OnValueChanged.", ex);
                }
            }

            notifyChar.ValueChanged += OnValueChanged;

            try
            {
                var cccdResult = await notifyChar
                    .WriteClientCharacteristicConfigurationDescriptorWithResultAsync(
                        GattClientCharacteristicConfigurationDescriptorValue.Notify)
                    .AsTask(cancellationToken);

                if (cccdResult.Status != GattCommunicationStatus.Success)
                    return PollResult.Failure(PollErrorKind.GattError, $"CCCD {cccdResult.Status}");

                byte[] authInit = new byte[17];
                authInit[0] = 0x00;
                RandomNumberGenerator.Fill(authInit.AsSpan(1, 16));

                var authWriteStatus = await WritePacketAsync(writeChar, authInit, "auth init", cancellationToken);
                if (authWriteStatus != GattCommunicationStatus.Success)
                    return PollResult.Failure(PollErrorKind.GattError, $"Auth write {authWriteStatus}");

                if (!await WaitWithTimeoutAsync(authTcs.Task, TimeSpan.FromSeconds(5), cancellationToken))
                    return PollResult.Failure(PollErrorKind.AuthTimeout);

                // Wait briefly for the post-auth 0xC2 status packet so the headset accepts GetSystemInfo immediately.
                await WaitWithTimeoutAsync(advNotifyTcs.Task, TimeSpan.FromMilliseconds(600), cancellationToken);
                await Task.Delay(80, cancellationToken);

                byte[] batteryQuery = BuildGetSystemInfoPacket(NextSequenceNumber(), batteryOnly: true);
                var queryStatus = await WritePacketAsync(writeChar, batteryQuery, "GetSystemInfo(battery)", cancellationToken);
                if (queryStatus != GattCommunicationStatus.Success)
                    return PollResult.Failure(PollErrorKind.GattError, $"SysInfo write {queryStatus}");

                if (!await WaitWithTimeoutAsync(batteryTcs.Task, TimeSpan.FromSeconds(2), cancellationToken))
                {
                    byte[] fullQuery = BuildGetSystemInfoPacket(NextSequenceNumber(), batteryOnly: false);
                    var retryStatus = await WritePacketAsync(writeChar, fullQuery, "GetSystemInfo(full)", cancellationToken);
                    if (retryStatus != GattCommunicationStatus.Success)
                        return PollResult.Failure(PollErrorKind.GattError, $"SysInfo retry {retryStatus}");

                    if (!await WaitWithTimeoutAsync(batteryTcs.Task, TimeSpan.FromSeconds(3), cancellationToken))
                        return PollResult.Failure(PollErrorKind.ReadTimeout);
                }

                return PollResult.Success(await batteryTcs.Task);
            }
            finally
            {
                notifyChar.ValueChanged -= OnValueChanged;
            }
        }
        catch (OperationCanceledException)
        {
            return PollResult.Failure(PollErrorKind.ReadTimeout, "Cancelled");
        }
        catch (Exception ex)
        {
            _logger.Error("[JieLi] Unexpected error during poll.", ex);
            return PollResult.Failure(PollErrorKind.UnexpectedError, ex.GetType().Name);
        }
        finally
        {
            BleConnectionHelper.DisposeServices(servicesResult);
            device?.Dispose();
        }
    }

    private byte NextSequenceNumber()
    {
        int next = Interlocked.Increment(ref _sequenceNumber);
        byte sn = (byte)(next % 255);
        return sn == 0 ? (byte)1 : sn;
    }

    private static byte[] BuildGetSystemInfoPacket(byte sequenceNumber, bool batteryOnly) =>
        batteryOnly
            ? new byte[] { 0xFE, 0xDC, 0xBA, 0xC0, 0x07, 0x00, 0x06, sequenceNumber, 0xFF, 0x00, 0x00, 0x00, 0x01, 0xEF }
            : new byte[] { 0xFE, 0xDC, 0xBA, 0xC0, 0x07, 0x00, 0x06, sequenceNumber, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xEF };

    private static bool TryParseBatteryTlv(byte[] data, out byte rawBattery)
    {
        int index = 10;
        while (index + 2 < data.Length)
        {
            int length = data[index];
            if (length < 2 || index + length >= data.Length)
                break;

            byte type = data[index + 1];
            if (type == 0x00)
            {
                rawBattery = data[index + 2];
                return true;
            }

            index += length + 1;
        }

        rawBattery = 0;
        return false;
    }

    private async Task<GattCommunicationStatus> WritePacketAsync(
        GattCharacteristic characteristic,
        byte[] payload,
        string label,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await characteristic
                .WriteValueWithResultAsync(payload.AsBuffer(), GattWriteOption.WriteWithoutResponse)
                .AsTask(cancellationToken);

            _logger.Info($"[JieLi] TX {label} [{payload.Length}B] -> {result.Status}");
            return result.Status;
        }
        catch (Exception ex)
        {
            _logger.Error($"[JieLi] TX {label} failed.", ex);
            return GattCommunicationStatus.ProtocolError;
        }
    }

    private static async Task<bool> WaitWithTimeoutAsync(Task task, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var delayTask = Task.Delay(timeout, delayCts.Token);
        var completed = await Task.WhenAny(task, delayTask);
        if (completed == task)
        {
            delayCts.Cancel();
            return true;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return false;
    }
}
