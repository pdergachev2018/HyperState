using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using HyperState.Core.Abstractions;
using HyperState.Core.Models;
using HyperState.Infrastructure.Diagnostics;
using HyperState.Native;
using Windows.Devices.Bluetooth.Advertisement;

namespace HyperState.Infrastructure.Bluetooth.Providers;

/// <summary>
/// Universal battery provider for wireless Xbox / XInput gamepads that report battery state
/// through Windows <c>XInputGetBatteryInformation</c> (e.g. Xbox Wireless Adapter 2.4 GHz or Bluetooth).
/// Controllers reporting <c>BATTERY_TYPE_WIRED</c> are excluded because they do not provide real battery telemetry.
/// </summary>
public sealed class XInputGamepadBatteryProvider : IBatteryProvider
{
    public const string ProviderId = "xinput-gamepad";

    private const uint ErrorSuccess = 0;
    private const byte BatteryTypeAlkaline = 2;
    private const byte BatteryTypeNimh = 3;

    // Synthetic ID namespace outside 48-bit Bluetooth MACs: 0x0002_0000_0000_0000 | slotIndex
    private const ulong SyntheticNamespace = 0x0002_0000_0000_0000UL;

    private readonly AppLogger _logger;

    public XInputGamepadBatteryProvider(AppLogger logger)
    {
        _logger = logger;
    }

    public string Id => ProviderId;

    public string DisplayName => "XInput Wireless";

    public Guid ServiceUuid => Guid.Empty;

    public int Priority => 80;

    public bool MatchesAdvertisement(BluetoothLEAdvertisementReceivedEventArgs advertisement) => false;

    public Task<IReadOnlyList<DeviceInfo>> DiscoverDirectlyAsync(CancellationToken cancellationToken)
    {
        var devices = new List<DeviceInfo>();

        for (uint slot = 0; slot < 4; slot++)
        {
            try
            {
                uint result = Win32Native.XInputGetBatteryInformation(slot, Win32Native.BatteryDevTypeGamepad, out var info);
                if (result == ErrorSuccess && IsWirelessBatteryType(info.BatteryType))
                {
                    ulong address = SyntheticNamespace | slot;
                    string name = $"Wireless Controller #{slot + 1}";
                    devices.Add(new DeviceInfo(address, name, ProviderId, DisplayName, DeviceCategory.Gamepad));
                    _logger.Info($"[XInput] Discovered '{name}' (type={info.BatteryType}, level={info.BatteryLevel}).");
                }
            }
            catch (Exception ex)
            {
                _logger.Warn($"[XInput] Discovery failed on slot {slot}: {ex.Message}");
                break;
            }
        }

        return Task.FromResult<IReadOnlyList<DeviceInfo>>(devices);
    }

    public Task<PollResult> ReadBatteryAsync(ulong deviceAddress, CancellationToken cancellationToken)
    {
        if ((deviceAddress & 0xFFFF_0000_0000_0000UL) != SyntheticNamespace)
            return Task.FromResult(PollResult.Failure(PollErrorKind.DeviceNotFound));

        uint slot = (uint)(deviceAddress & 0x03);
        try
        {
            uint result = Win32Native.XInputGetBatteryInformation(slot, Win32Native.BatteryDevTypeGamepad, out var info);
            if (result != ErrorSuccess || !IsWirelessBatteryType(info.BatteryType))
                return Task.FromResult(PollResult.Failure(PollErrorKind.DeviceNotFound));

            int percent = info.BatteryLevel switch
            {
                0 => 5,   // BATTERY_LEVEL_EMPTY
                1 => 33,  // BATTERY_LEVEL_LOW
                2 => 66,  // BATTERY_LEVEL_MEDIUM
                _ => 100  // BATTERY_LEVEL_FULL
            };

            _logger.Info($"[XInput] Slot {slot} battery: level={info.BatteryLevel} (~{percent}%)");
            return Task.FromResult(PollResult.Success(new BatteryReading(percent, false, DateTimeOffset.UtcNow, ProviderId)));
        }
        catch (Exception ex)
        {
            _logger.Error("[XInput] Error querying XInput battery.", ex);
            return Task.FromResult(PollResult.Failure(PollErrorKind.UnexpectedError, ex.GetType().Name));
        }
    }

    private static bool IsWirelessBatteryType(byte batteryType) =>
        batteryType is BatteryTypeAlkaline or BatteryTypeNimh;
}
