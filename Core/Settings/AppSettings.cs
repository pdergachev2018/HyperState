using System.Collections.Generic;
using HyperState.Core.Models;

namespace HyperState.Core.Settings;

/// <summary>
/// Persisted entry for a device pinned to the Windows taskbar widget.
/// </summary>
public sealed class PinnedDeviceSetting
{
    public ulong BluetoothAddress { get; set; }
    public string Name { get; set; } = string.Empty;
    public string ProviderId { get; set; } = string.Empty;
    public DeviceCategory Category { get; set; } = DeviceCategory.Unknown;
}

/// <summary>
/// User-configurable persistent settings stored as JSON in %LOCALAPPDATA%\HyperState\settings.json.
/// </summary>
public sealed class AppSettings
{
    /// <summary>Devices currently pinned to the taskbar (up to 4).</summary>
    public List<PinnedDeviceSetting> PinnedDevices { get; set; } = new();

    /// <summary>Legacy v1.0 single-device address (migrated automatically into <see cref="PinnedDevices"/>).</summary>
    public ulong? SelectedDeviceAddress { get; set; }

    /// <summary>Legacy v1.0 single-device name.</summary>
    public string? SelectedDeviceName { get; set; }

    /// <summary>Legacy v1.0 single-device provider ID.</summary>
    public string? SelectedProviderId { get; set; }

    /// <summary>Legacy v1.0 single-device category.</summary>
    public DeviceCategory SelectedDeviceCategory { get; set; } = DeviceCategory.Headphones;

    /// <summary>Explicit UI language code (ISO 639-1, e.g. "en", "uk", "de"). Defaults to "en".</summary>
    public string Language { get; set; } = "en";

    /// <summary>Whether Windows notifications fire when a device drops to &lt;= 15%.</summary>
    public bool LowBatteryNotificationsEnabled { get; set; } = true;

    /// <summary>Whether diagnostic file logging is enabled (disabled by default to avoid disk writes).</summary>
    public bool DebugLoggingEnabled { get; set; }

    /// <summary>Polling interval in seconds (clamped between 15 and 600).</summary>
    public int PollIntervalSeconds { get; set; } = 60;
}
