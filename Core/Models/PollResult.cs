namespace HyperState.Core.Models;

/// <summary>
/// Classifies the outcome of a device battery poll.
/// </summary>
public enum PollErrorKind
{
    None,
    NoDeviceSelected,
    DeviceNotFound,
    GattError,
    AuthTimeout,
    ReadTimeout,
    UnexpectedError
}

/// <summary>
/// Result of attempting to poll battery state from a device.
/// </summary>
public sealed record PollResult(
    BatteryReading? Reading,
    PollErrorKind ErrorKind = PollErrorKind.None,
    string? ErrorDetail = null)
{
    public bool IsSuccess => Reading is not null && ErrorKind == PollErrorKind.None;

    public static PollResult Success(BatteryReading reading) => new(reading);

    public static PollResult Failure(PollErrorKind kind, string? detail = null) => new(null, kind, detail);
}
