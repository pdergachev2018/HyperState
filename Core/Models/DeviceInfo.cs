using System;

namespace HyperState.Core.Models;

/// <summary>
/// Describes a discovered or configured wireless device supported by an <see cref="Abstractions.IBatteryProvider"/>.
/// </summary>
public sealed record DeviceInfo(
    ulong BluetoothAddress,
    string Name,
    string ProviderId,
    string ProviderDisplayName,
    DeviceCategory Category = DeviceCategory.Unknown)
{
    /// <summary>
    /// Formats the 48-bit Bluetooth address as standard colon-separated hexadecimal (e.g. AA:BB:CC:DD:EE:FF).
    /// </summary>
    public string FormattedAddress => FormatAddress(BluetoothAddress);

    public static string FormatAddress(ulong address)
    {
        Span<byte> bytes = stackalloc byte[6];
        for (int i = 0; i < 6; i++)
        {
            bytes[5 - i] = (byte)((address >> (i * 8)) & 0xFF);
        }

        return $"{bytes[0]:X2}:{bytes[1]:X2}:{bytes[2]:X2}:{bytes[3]:X2}:{bytes[4]:X2}:{bytes[5]:X2}";
    }
}
