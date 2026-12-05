using HyperState.Core.Models;

namespace HyperState.Core.Settings;

/// <summary>
/// User-configurable persistent settings stored as JSON in %LOCALAPPDATA%\HyperState\settings.json.
/// </summary>
public sealed class AppSettings
{
    /// <summary>Bluetooth address of the currently monitored device, or null if none selected yet.</summary>
    public ulong? SelectedDeviceAddress { get; set; }

    /// <summary>Cached display name of the selected device.</summary>
    public string? SelectedDeviceName { get; set; }

    /// <summary>Provider identifier (e.g. "jieli-rcsp", "windows-bt-pnp", or "ble-battery").</summary>
    public string? SelectedProviderId { get; set; }

    /// <summary>Cached hardware category so the matching taskbar icon renders immediately on launch.</summary>
    public DeviceCategory SelectedDeviceCategory { get; set; } = DeviceCategory.Headphones;

    /// <summary>Explicit UI language code (ISO 639-1, e.g. "en", "uk", "de"). Defaults to "en".</summary>
    public string Language { get; set; } = "en";

    /// <summary>Whether diagnostic file logging is enabled (disabled by default to avoid disk writes).</summary>
    public bool DebugLoggingEnabled { get; set; }

    /// <summary>Polling interval in seconds (clamped between 15 and 600).</summary>
    public int PollIntervalSeconds { get; set; } = 60;
}
