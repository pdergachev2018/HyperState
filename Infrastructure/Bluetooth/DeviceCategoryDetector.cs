using System;
using System.Collections.Generic;
using HyperState.Core.Models;
using Windows.Devices.Bluetooth;

namespace HyperState.Infrastructure.Bluetooth;

/// <summary>
/// Resolves a wireless device's <see cref="DeviceCategory"/> from BLE GAP Appearance,
/// Bluetooth Classic Class of Device, Windows PnP AEP categories, and name heuristics.
/// </summary>
internal static class DeviceCategoryDetector
{
    public static DeviceCategory FromBleAppearance(ushort appearance)
    {
        // Standard Bluetooth SIG Assigned Numbers (GAP Appearance)
        return appearance switch
        {
            0x03C1 => DeviceCategory.Keyboard, // Keyboard
            0x03C2 => DeviceCategory.Mouse,    // Mouse
            0x03C3 or 0x03C4 => DeviceCategory.Gamepad, // Joystick / Gamepad
            0x03C5 or 0x03C6 => DeviceCategory.Pen,     // Digitizer Tablet / Pen
            >= 0x0840 and <= 0x0847 => DeviceCategory.Headphones, // Audio Sink / Earbuds / Headset / Headphones
            0x0848 or 0x0849 => DeviceCategory.Speaker, // Speaker / Soundbar
            _ => DeviceCategory.Unknown
        };
    }

    public static DeviceCategory FromBluetoothClassOfDevice(BluetoothClassOfDevice? classOfDevice)
    {
        if (classOfDevice is null)
            return DeviceCategory.Unknown;

        if (classOfDevice.MajorClass == BluetoothMajorClass.AudioVideo)
        {
            return classOfDevice.MinorClass switch
            {
                BluetoothMinorClass.AudioVideoLoudspeaker
                    or BluetoothMinorClass.AudioVideoPortableAudio
                    or BluetoothMinorClass.AudioVideoHifiAudioDevice => DeviceCategory.Speaker,
                _ => DeviceCategory.Headphones
            };
        }

        if (classOfDevice.MajorClass == BluetoothMajorClass.Peripheral)
        {
            // Bluetooth CoD Peripheral minor bits: bit 6 = keyboard (0x10 in 6-bit minor), bit 7 = pointing/mouse (0x20).
            uint rawMinor = (classOfDevice.RawValue >> 2) & 0x3F;
            bool isKeyboard = (rawMinor & 0x10) != 0;
            bool isMouse = (rawMinor & 0x20) != 0;
            uint subType = rawMinor & 0x0F;

            if (isKeyboard && !isMouse) return DeviceCategory.Keyboard;
            if (isMouse && !isKeyboard) return DeviceCategory.Mouse;
            if (subType is 0x01 or 0x02) return DeviceCategory.Gamepad; // Joystick / Gamepad
            if (subType is 0x05) return DeviceCategory.Pen;              // Digitizer tablet
            if (isKeyboard) return DeviceCategory.Keyboard;
        }

        return DeviceCategory.Unknown;
    }

    public static DeviceCategory FromWindowsAepCategories(IEnumerable<string>? categories)
    {
        if (categories is null)
            return DeviceCategory.Unknown;

        foreach (string raw in categories)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            string cat = raw.ToLowerInvariant();
            if (cat.Contains("keyboard")) return DeviceCategory.Keyboard;
            if (cat.Contains("mouse") || cat.Contains("pointing")) return DeviceCategory.Mouse;
            if (cat.Contains("gaming") || cat.Contains("controller") || cat.Contains("gamepad")) return DeviceCategory.Gamepad;
            if (cat.Contains("pen") || cat.Contains("stylus")) return DeviceCategory.Pen;
            if (cat.Contains("headphone") || cat.Contains("headset") || cat.Contains("earbud")) return DeviceCategory.Headphones;
            if (cat.Contains("speaker")) return DeviceCategory.Speaker;
        }

        return DeviceCategory.Unknown;
    }

    public static DeviceCategory FromName(string? deviceName, DeviceCategory fallback = DeviceCategory.Unknown)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
            return fallback;

        string name = deviceName.ToLowerInvariant();

        if (ContainsAny(name, "keyboard", "keychron", "mx keys", "k380", "k780", "nuphy", "anne pro", "magic keyboard", "kb ", "keypad"))
            return DeviceCategory.Keyboard;

        if (ContainsAny(name, "mouse", "mx master", "mx anywhere", "mx vertical", "superlight", "deathadder", "viper", "basilisk", "aerox", "magic mouse", "trackball", "trackpad"))
            return DeviceCategory.Mouse;

        if (ContainsAny(name, "xbox", "dualsense", "dualshock", "controller", "gamepad", "8bitdo", "joy-con", "wireless controller"))
            return DeviceCategory.Gamepad;

        if (ContainsAny(name, "pen", "stylus", "pencil"))
            return DeviceCategory.Pen;

        if (ContainsAny(name, "speaker", "soundbar", "soundlink", "jbl flip", "jbl charge", "jbl go", "boombox", "emberton", "kilburn", "stanmore"))
            return DeviceCategory.Speaker;

        if (ContainsAny(name, "headphone", "headset", "hypergang", "hator", "airpods", "earbud", "buds", "wh-1000", "wf-1000", "arctis", "kraken", "barracuda", "cloud", "quietcomfort", "qc35", "qc45", "momentum", "jabra", "soundcore", "audio"))
            return DeviceCategory.Headphones;

        return fallback;
    }

    public static DeviceCategory Resolve(
        string? name,
        ushort? bleAppearance = null,
        BluetoothClassOfDevice? classOfDevice = null,
        IEnumerable<string>? aepCategories = null,
        DeviceCategory fallback = DeviceCategory.Unknown)
    {
        if (bleAppearance.HasValue)
        {
            var fromAppearance = FromBleAppearance(bleAppearance.Value);
            if (fromAppearance != DeviceCategory.Unknown)
                return fromAppearance;
        }

        var fromCoD = FromBluetoothClassOfDevice(classOfDevice);
        if (fromCoD != DeviceCategory.Unknown)
            return fromCoD;

        var fromAep = FromWindowsAepCategories(aepCategories);
        if (fromAep != DeviceCategory.Unknown)
            return fromAep;

        return FromName(name, fallback);
    }

    private static bool ContainsAny(string text, params string[] keywords)
    {
        foreach (string keyword in keywords)
        {
            if (text.Contains(keyword, StringComparison.Ordinal))
                return true;
        }

        return false;
    }
}
