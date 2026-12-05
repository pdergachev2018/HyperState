using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using HyperState.Core.Models;

namespace HyperState.Core.Abstractions;

/// <summary>
/// Discovers nearby or paired wireless devices compatible with registered <see cref="IBatteryProvider"/>s.
/// </summary>
public interface IDeviceDiscoveryService
{
    Task<IReadOnlyList<DeviceInfo>> DiscoverAsync(TimeSpan scanDuration, CancellationToken cancellationToken);
}
