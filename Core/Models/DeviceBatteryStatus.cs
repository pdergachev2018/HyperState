using HyperState.Core.Models;

namespace HyperState.Core.Models;

/// <summary>
/// Pairs a pinned <see cref="DeviceInfo"/> with its latest <see cref="PollResult"/>.
/// </summary>
public sealed record DeviceBatteryStatus(
    DeviceInfo Device,
    PollResult Result);
