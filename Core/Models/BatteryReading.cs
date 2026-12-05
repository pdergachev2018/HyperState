using System;

namespace HyperState.Core.Models;

/// <summary>
/// Represents a single battery measurement read from a connected wireless device.
/// </summary>
public sealed record BatteryReading(
    int Percent,
    bool IsCharging,
    DateTimeOffset Timestamp,
    string ProviderId);
