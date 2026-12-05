using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HyperState.Core.Abstractions;
using HyperState.Core.Models;
using HyperState.Infrastructure.Diagnostics;
using HyperState.Native;
using Microsoft.Win32.SafeHandles;
using Windows.Devices.Bluetooth.Advertisement;

namespace HyperState.Infrastructure.Bluetooth.Providers;

/// <summary>
/// Universal USB 2.4 GHz battery provider for Logitech HID++ 2.0 wireless receivers and devices
/// (Nano, Unifying, Bolt, and Lightspeed dongles — Vendor ID 0x046D, Usage Page 0xFF00).
/// Uses native overlapped Win32 HID I/O with <c>CancelIoEx</c> for strict bounded timeouts.
/// </summary>
public sealed class LogitechHidppBatteryProvider : IBatteryProvider
{
    public const string ProviderId = "logitech-hidpp";

    private const ushort LogitechVendorId = 0x046D;
    private const ushort HidppUsagePage = 0xFF00;
    private const byte LongReportId = 0x11;
    private const int LongReportLength = 20;
    private const byte SoftwareId = 0x0A;
    private const int ErrorIoPending = 997;

    private const ushort FeatureDeviceNameType = 0x0005;
    private const ushort FeatureBatteryStatus  = 0x1000;
    private const ushort FeatureBatteryVoltage = 0x1001;
    private const ushort FeatureUnifiedBattery = 0x1004;

    // Synthetic ID namespace outside the 48-bit Bluetooth MAC range:
    // 0x0001_0000_0000_0000 | (productId << 8) | deviceIndex
    private const ulong SyntheticNamespace = 0x0001_0000_0000_0000UL;

    private readonly AppLogger _logger;

    private sealed record HidppEndpoint(string DevicePath, ushort ProductId, ushort InputLen, ushort OutputLen);

    public LogitechHidppBatteryProvider(AppLogger logger)
    {
        _logger = logger;
    }

    public string Id => ProviderId;

    public string DisplayName => "Logitech HID++";

    public Guid ServiceUuid => Guid.Empty;

    public int Priority => 85;

    public bool MatchesAdvertisement(BluetoothLEAdvertisementReceivedEventArgs advertisement) => false;

    public Task<IReadOnlyList<DeviceInfo>> DiscoverDirectlyAsync(CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<DeviceInfo>>(() => DiscoverSync(cancellationToken), cancellationToken);

    public Task<PollResult> ReadBatteryAsync(ulong deviceAddress, CancellationToken cancellationToken) =>
        Task.Run(() => ReadBatterySync(deviceAddress, cancellationToken), cancellationToken);

    private static ulong EncodeAddress(ushort productId, byte deviceIndex) =>
        SyntheticNamespace | ((ulong)productId << 8) | deviceIndex;

    private static bool TryDecodeAddress(ulong address, out ushort productId, out byte deviceIndex)
    {
        if ((address & 0xFFFF_0000_0000_0000UL) != SyntheticNamespace)
        {
            productId = 0;
            deviceIndex = 0;
            return false;
        }

        productId = (ushort)((address >> 8) & 0xFFFF);
        deviceIndex = (byte)(address & 0xFF);
        return true;
    }

    private List<DeviceInfo> DiscoverSync(CancellationToken cancellationToken)
    {
        var found = new List<DeviceInfo>();
        var seenAddresses = new HashSet<ulong>();

        foreach (var endpoint in EnumerateHidppEndpoints())
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                using var handle = OpenHidEndpoint(endpoint.DevicePath);
                if (handle is null || handle.IsInvalid)
                    continue;

                byte[] slots = { 1, 2, 3, 4, 5, 6, 0xFF };
                foreach (byte slot in slots)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    ulong addr = EncodeAddress(endpoint.ProductId, slot);
                    if (seenAddresses.Contains(addr))
                        continue;

                    if (!PingHidpp20(handle, endpoint, slot, cancellationToken))
                        continue;

                    byte? unifiedIdx = GetFeatureIndex(handle, endpoint, slot, FeatureUnifiedBattery, cancellationToken);
                    byte? statusIdx = unifiedIdx is null ? GetFeatureIndex(handle, endpoint, slot, FeatureBatteryStatus, cancellationToken) : null;
                    byte? voltageIdx = (unifiedIdx is null && statusIdx is null) ? GetFeatureIndex(handle, endpoint, slot, FeatureBatteryVoltage, cancellationToken) : null;

                    if (unifiedIdx is null && statusIdx is null && voltageIdx is null)
                        continue;

                    var (name, category) = ReadDeviceNameAndCategory(handle, endpoint, slot, cancellationToken);
                    seenAddresses.Add(addr);
                    found.Add(new DeviceInfo(addr, name, ProviderId, DisplayName, category));
                    _logger.Info($"[Logi-HID++] Discovered '{name}' (PID=0x{endpoint.ProductId:X4}, slot={slot}, category={category}).");
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.Warn($"[Logi-HID++] Endpoint probe failed (PID=0x{endpoint.ProductId:X4}): {ex.Message}");
            }
        }

        return found;
    }

    private PollResult ReadBatterySync(ulong deviceAddress, CancellationToken cancellationToken)
    {
        if (!TryDecodeAddress(deviceAddress, out ushort productId, out byte slot))
            return PollResult.Failure(PollErrorKind.DeviceNotFound);

        _logger.Info($"[Logi-HID++] Poll start (PID=0x{productId:X4}, slot={slot})");

        foreach (var endpoint in EnumerateHidppEndpoints())
        {
            if (endpoint.ProductId != productId)
                continue;

            try
            {
                using var handle = OpenHidEndpoint(endpoint.DevicePath);
                if (handle is null || handle.IsInvalid)
                    continue;

                if (!PingHidpp20(handle, endpoint, slot, cancellationToken))
                    continue;

                byte? unifiedIdx = GetFeatureIndex(handle, endpoint, slot, FeatureUnifiedBattery, cancellationToken);
                if (unifiedIdx is byte uIdx)
                {
                    var resp = SendRequest(handle, endpoint, slot, uIdx, 0x10, Array.Empty<byte>(), cancellationToken);
                    if (resp is not null)
                    {
                        int percent = Math.Clamp((int)resp[4], 0, 100);
                        bool charging = resp[6] is 1 or 2 or 4;
                        _logger.Info($"[Logi-HID++] UnifiedBattery: {percent}%, status={resp[6]}");
                        return PollResult.Success(new BatteryReading(percent, charging, DateTimeOffset.UtcNow, ProviderId));
                    }
                }

                byte? statusIdx = GetFeatureIndex(handle, endpoint, slot, FeatureBatteryStatus, cancellationToken);
                if (statusIdx is byte sIdx)
                {
                    var resp = SendRequest(handle, endpoint, slot, sIdx, 0x00, Array.Empty<byte>(), cancellationToken);
                    if (resp is not null)
                    {
                        int percent = Math.Clamp((int)resp[4], 0, 100);
                        bool charging = resp[6] is 1 or 2 or 4;
                        _logger.Info($"[Logi-HID++] BatteryStatus: {percent}%, status={resp[6]}");
                        return PollResult.Success(new BatteryReading(percent, charging, DateTimeOffset.UtcNow, ProviderId));
                    }
                }

                byte? voltageIdx = GetFeatureIndex(handle, endpoint, slot, FeatureBatteryVoltage, cancellationToken);
                if (voltageIdx is byte vIdx)
                {
                    var resp = SendRequest(handle, endpoint, slot, vIdx, 0x00, Array.Empty<byte>(), cancellationToken);
                    if (resp is not null)
                    {
                        int millivolts = (resp[4] << 8) | resp[5];
                        int percent = EstimatePercentFromMillivolts(millivolts);
                        bool charging = (resp[6] & 0x80) != 0;
                        _logger.Info($"[Logi-HID++] BatteryVoltage: {millivolts}mV (~{percent}%), flags=0x{resp[6]:X2}");
                        return PollResult.Success(new BatteryReading(percent, charging, DateTimeOffset.UtcNow, ProviderId));
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return PollResult.Failure(PollErrorKind.ReadTimeout, "Cancelled");
            }
            catch (Exception ex)
            {
                _logger.Warn($"[Logi-HID++] Read failed on PID=0x{productId:X4}: {ex.Message}");
            }
        }

        return PollResult.Failure(PollErrorKind.DeviceNotFound);
    }

    private static bool PingHidpp20(SafeFileHandle handle, HidppEndpoint endpoint, byte slot, CancellationToken ct)
    {
        var resp = SendRequest(handle, endpoint, slot, 0x00, 0x10, new byte[] { 0x00, 0x00, 0xAA }, ct, timeoutMs: 300);
        return resp is not null && resp[4] >= 2;
    }

    private static byte? GetFeatureIndex(SafeFileHandle handle, HidppEndpoint endpoint, byte slot, ushort featureId, CancellationToken ct)
    {
        byte[] payload = { (byte)(featureId >> 8), (byte)(featureId & 0xFF), 0x00 };
        var resp = SendRequest(handle, endpoint, slot, 0x00, 0x00, payload, ct);
        return resp is not null && resp[4] != 0 ? resp[4] : null;
    }

    private static (string Name, DeviceCategory Category) ReadDeviceNameAndCategory(
        SafeFileHandle handle,
        HidppEndpoint endpoint,
        byte slot,
        CancellationToken ct)
    {
        string name = $"Logitech Device #{slot}";
        DeviceCategory category = DeviceCategory.Mouse;

        byte? nameFeat = GetFeatureIndex(handle, endpoint, slot, FeatureDeviceNameType, ct);
        if (nameFeat is byte idx)
        {
            var countResp = SendRequest(handle, endpoint, slot, idx, 0x00, Array.Empty<byte>(), ct);
            if (countResp is not null && countResp[4] > 0)
            {
                int nameLen = Math.Min((int)countResp[4], 64);
                var sb = new StringBuilder(nameLen);
                int offset = 0;
                while (offset < nameLen)
                {
                    var chunk = SendRequest(handle, endpoint, slot, idx, 0x10, new byte[] { (byte)offset }, ct);
                    if (chunk is null) break;

                    int toCopy = Math.Min(nameLen - offset, chunk.Length - 4);
                    sb.Append(Encoding.UTF8.GetString(chunk, 4, toCopy));
                    offset += toCopy;
                }

                string parsed = sb.ToString().Trim('\0', ' ');
                if (!string.IsNullOrWhiteSpace(parsed))
                    name = parsed;
            }

            var typeResp = SendRequest(handle, endpoint, slot, idx, 0x20, Array.Empty<byte>(), ct);
            category = typeResp is not null
                ? typeResp[4] switch
                {
                    0 => DeviceCategory.Keyboard,
                    3 or 4 or 5 => DeviceCategory.Mouse,
                    6 => DeviceCategory.Gamepad,
                    8 => DeviceCategory.Headphones,
                    _ => DeviceCategoryDetector.FromName(name, DeviceCategory.Mouse)
                }
                : DeviceCategoryDetector.FromName(name, DeviceCategory.Mouse);
        }

        return (name, category);
    }

    private static byte[]? SendRequest(
        SafeFileHandle handle,
        HidppEndpoint endpoint,
        byte slot,
        byte featureIndex,
        byte functionNibble,
        byte[] parameters,
        CancellationToken ct,
        int timeoutMs = 300)
    {
        int outLen = Math.Max((int)endpoint.OutputLen, LongReportLength);
        byte[] request = new byte[outLen];
        request[0] = LongReportId;
        request[1] = slot;
        request[2] = featureIndex;
        request[3] = (byte)((functionNibble & 0xF0) | (SoftwareId & 0x0F));
        Array.Copy(parameters, 0, request, 4, Math.Min(parameters.Length, outLen - 4));

        if (!WriteOverlapped(handle, request, timeoutMs))
            return null;

        byte[] buffer = new byte[Math.Max((int)endpoint.InputLen, LongReportLength)];
        var sw = Stopwatch.StartNew();

        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            ct.ThrowIfCancellationRequested();
            int remaining = Math.Max(15, timeoutMs - (int)sw.ElapsedMilliseconds);
            int read = ReadOverlapped(handle, buffer, remaining);
            if (read < 7)
                return null;

            if (buffer[1] == slot && (buffer[2] == 0x8F || buffer[2] == 0xFF))
                return null;

            if (buffer[0] == LongReportId &&
                buffer[1] == slot &&
                buffer[2] == featureIndex &&
                (buffer[3] & 0xF0) == (functionNibble & 0xF0))
            {
                byte[] copy = new byte[read];
                Array.Copy(buffer, copy, read);
                return copy;
            }
        }

        return null;
    }

    private static bool WriteOverlapped(SafeFileHandle handle, byte[] data, int timeoutMs)
    {
        using var evt = new ManualResetEvent(false);
        var overlapped = new NativeOverlapped { EventHandle = evt.SafeWaitHandle.DangerousGetHandle() };

        if (Win32Native.WriteFile(handle, data, (uint)data.Length, out _, ref overlapped))
            return true;

        if (Marshal.GetLastWin32Error() != ErrorIoPending)
            return false;

        if (!evt.WaitOne(timeoutMs))
        {
            Win32Native.CancelIoEx(handle, IntPtr.Zero);
            evt.WaitOne(50);
            return false;
        }

        return Win32Native.GetOverlappedResult(handle, ref overlapped, out _, false);
    }

    private static int ReadOverlapped(SafeFileHandle handle, byte[] buffer, int timeoutMs)
    {
        using var evt = new ManualResetEvent(false);
        var overlapped = new NativeOverlapped { EventHandle = evt.SafeWaitHandle.DangerousGetHandle() };

        if (Win32Native.ReadFile(handle, buffer, (uint)buffer.Length, out uint bytesRead, ref overlapped))
            return (int)bytesRead;

        if (Marshal.GetLastWin32Error() != ErrorIoPending)
            return 0;

        if (!evt.WaitOne(timeoutMs))
        {
            Win32Native.CancelIoEx(handle, IntPtr.Zero);
            evt.WaitOne(50);
            return 0;
        }

        return Win32Native.GetOverlappedResult(handle, ref overlapped, out bytesRead, false)
            ? (int)bytesRead
            : 0;
    }

    private static int EstimatePercentFromMillivolts(int mv)
    {
        if (mv >= 3000)
            return Math.Clamp((int)Math.Round((mv - 3500) / 7.0), 0, 100);
        if (mv >= 900)
            return Math.Clamp((int)Math.Round((mv - 1050) / 4.5), 0, 100);
        return 0;
    }

    private static SafeFileHandle? OpenHidEndpoint(string path)
    {
        var handle = Win32Native.CreateFile(
            path,
            Win32Native.GenericRead | Win32Native.GenericWrite,
            Win32Native.FileShareRead | Win32Native.FileShareWrite,
            IntPtr.Zero,
            Win32Native.OpenExisting,
            Win32Native.FileFlagOverlapped,
            IntPtr.Zero);

        return handle.IsInvalid ? null : handle;
    }

    private static List<HidppEndpoint> EnumerateHidppEndpoints()
    {
        var endpoints = new List<HidppEndpoint>();
        Win32Native.HidD_GetHidGuid(out Guid hidGuid);

        IntPtr devInfo = Win32Native.SetupDiGetClassDevs(
            ref hidGuid,
            null,
            IntPtr.Zero,
            Win32Native.DigcfPresent | Win32Native.DigcfDeviceInterface);

        if (devInfo == IntPtr.Zero || devInfo == new IntPtr(-1))
            return endpoints;

        try
        {
            var ifaceData = new Win32Native.SpDeviceInterfaceData { CbSize = Marshal.SizeOf<Win32Native.SpDeviceInterfaceData>() };

            for (uint index = 0; Win32Native.SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref hidGuid, index, ref ifaceData); index++)
            {
                Win32Native.SetupDiGetDeviceInterfaceDetail(devInfo, ref ifaceData, IntPtr.Zero, 0, out int requiredSize, IntPtr.Zero);
                if (requiredSize <= 0)
                    continue;

                IntPtr detailBuffer = Marshal.AllocHGlobal(requiredSize);
                try
                {
                    Marshal.WriteInt32(detailBuffer, IntPtr.Size == 8 ? 8 : 6);
                    if (!Win32Native.SetupDiGetDeviceInterfaceDetail(devInfo, ref ifaceData, detailBuffer, requiredSize, out _, IntPtr.Zero))
                        continue;

                    string? devicePath = Marshal.PtrToStringUni(IntPtr.Add(detailBuffer, 4));
                    if (string.IsNullOrWhiteSpace(devicePath) || !devicePath.Contains("vid_046d", StringComparison.OrdinalIgnoreCase))
                        continue;

                    using var handle = OpenHidEndpoint(devicePath);
                    if (handle is null || handle.IsInvalid)
                        continue;

                    var attrs = new Win32Native.HiddAttributes { Size = Marshal.SizeOf<Win32Native.HiddAttributes>() };
                    if (!Win32Native.HidD_GetAttributes(handle, ref attrs) || attrs.VendorId != LogitechVendorId)
                        continue;

                    if (!Win32Native.HidD_GetPreparsedData(handle, out IntPtr preparsed))
                        continue;

                    try
                    {
                        if (Win32Native.HidP_GetCaps(preparsed, out var caps) >= 0 &&
                            caps.UsagePage == HidppUsagePage &&
                            caps.OutputReportByteLength >= LongReportLength &&
                            caps.InputReportByteLength >= LongReportLength)
                        {
                            endpoints.Add(new HidppEndpoint(devicePath, attrs.ProductId, caps.InputReportByteLength, caps.OutputReportByteLength));
                        }
                    }
                    finally
                    {
                        Win32Native.HidD_FreePreparsedData(preparsed);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuffer);
                }
            }
        }
        finally
        {
            Win32Native.SetupDiDestroyDeviceInfoList(devInfo);
        }

        return endpoints;
    }
}
