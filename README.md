# HyperState

**HyperState** is a lightweight, native-looking Windows 11 taskbar battery monitor for wireless headsets, keyboards, mice, gamepads, and Bluetooth peripherals.

Built with **.NET 8** and native Windows APIs (WinRT Bluetooth LE/Classic, Windows PnP, USB HID++ 2.0, XInput, and Win32 layered taskbar embedding), HyperState embeds cleanly into `Shell_TrayWnd` using Microsoft's **Segoe Fluent Icons** and **Segoe UI Variable Text** — matching Windows 11's native laptop battery indicator without taking up a duplicate tray icon slot or disappearing behind the Start menu.

<img width="328" height="47" alt="image" src="https://github.com/user-attachments/assets/8bc7c80c-d3cb-4202-bcb4-02dd4fec744c" />


---

## Features

- **Native Windows 11 Taskbar Widget & Menu:** Uses `Segoe Fluent Icons` + `Segoe UI Variable Text` rendered with per-pixel alpha (`UpdateLayeredWindow`) directly inside `Shell_TrayWnd`, plus a Dark/Light themed context menu — automatically adapting to Windows themes, DPI scaling, Start menu, Search, Quick Settings, sleep/resume, and fullscreen apps.
- **Multi-Device Taskbar View:** Pin up to **4 wireless devices** side-by-side (e.g., headset + mouse + keyboard + gamepad), each with its own automatic native Fluent icon (`Headphones`, `Keyboard`, `Mouse`, `Gamepad`, `Speaker`, `Pen`, `Bluetooth`).
- **Color-Coded Charge, Charging Bolt & Low-Battery Alerts:**
  - White/Dark digits at `>= 50%`
  - **Yellow** digits at `< 50%`
  - **Red** digits at `< 25%`
  - Green charging bolt (`⚡`) beside the device icon while plugged in and connected
  - Native Windows **low-battery notification (`<= 15%`)** so your headset doesn't die mid-game when the taskbar is hidden (toggleable in Settings)
- **Universal Pluggable Architecture (`IBatteryProvider`):**
  - **JieLi RCSP BLE (`0xAE00` / `0x05D6`)** — tested on **HATOR Hypergang 3 Wireless** (works even while audio runs over the 2.4 GHz USB dongle, since BLE remains active and unbonded; detects charging via the `0xC2` status packet).
  - **Windows Bluetooth Classic & PnP (`DEVPKEY_Bluetooth_Battery`)** — supports paired Bluetooth headsets (HFP), keyboards, mice, gamepads, and speakers that report battery to Windows.
  - **Standard BLE Battery Service (`0x180F` / `0x2A19` / `0x2A1A`)** — vendor-agnostic support for standard Bluetooth Low Energy peripherals.
  - **Logitech HID++ 2.0 (`VID 0x046D`)** — direct USB 2.4 GHz support for Logitech Nano, Unifying, Bolt, and Lightspeed mice and keyboards (`0x1004` Unified Battery, `0x1000` Battery Status, `0x1001` Battery Voltage).
  - **XInput Wireless (`xinput1_4.dll`)** — supports wireless Xbox/XInput controllers exposing Alkaline/NiMH battery telemetry.
- **Live Device Picker Window:** Non-closing **Devices** dialog with live multi-protocol scanning and one-click device switching (automatically filters out Phone Link smartphones and unreadable GATT endpoints).
- **Multi-Language UI (12 Languages):** English, Українська, Deutsch, Français, Español, Italiano, Polski, Português, Nederlands, Čeština, Türkçe, 日本語 — backed by standard `.NET` `.resx` satellite assemblies with live switching.
- **Zero-Bloat Background Utility:** Single-instance `Mutex`, optional **Run at Windows startup** (`HKCU\...\Run`), and **opt-in debug logging** (disabled by default — zero disk writes during normal operation).

---

## Compatibility Notes

| Connection / Protocol | Supported | Notes |
| --- | :---: | --- |
| **HATOR Hypergang 3 Wireless** (2.4 GHz dongle + BLE) | Yes | Confirmed 1% precision + live charging bolt |
| **JieLi RCSP BLE headsets** (`0xAE00`, stock RCSP auth) | Yes | Many Zhuhai Jieli AC69xx/AC70xx/JL70xx wireless headsets |
| **Paired Bluetooth Classic / HFP devices** | Yes | Headphones, earbuds, speakers, keyboards, mice, controllers reporting `DEVPKEY_Bluetooth_Battery` |
| **Standard BLE Battery Service (`0x180F`)** | Yes | Any BLE peripheral with readable `0x2A19` characteristic |
| **Logitech 2.4 GHz HID++ 2.0** (Unifying / Bolt / Lightspeed / Nano) | Yes | Devices with HID++ battery features (`0x1004` / `0x1000` / `0x1001`); entry-level mice without a battery sensor (e.g. M171) do not report battery |
| **Wireless XInput / Xbox Controllers** | Yes | Controllers reporting Alkaline/NiMH battery via XInput; 3rd-party dongles emulating a wired Xbox 360 controller do not expose battery |
| **3.5 mm AUX / Optical dock headphones** (e.g. Sennheiser RS 175-U) | No | Analog / one-way audio has no digital data channel to Windows |

---

## Requirements

- **Windows 10 (19041+)** or **Windows 11 (x64)** *(designed for Windows 11 taskbar)*
- **[.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0)** *(not needed if published with `-SelfContained`)*

---

## Building from Source

```powershell
# Build Release
dotnet build HyperState.csproj -c Release

# Run locally
dotnet run --project HyperState.csproj
```

### Packaging Portable `.zip` & Windows Installer

Install [Inno Setup 6](https://jrsoftware.org/isinfo.php) (optional, for generating `Setup.exe`):

```powershell
winget install JRSoftware.InnoSetup
```

Run the release script:

```powershell
# Framework-dependent (small ~2 MB build; requires .NET 8 Desktop Runtime)
powershell -ExecutionPolicy Bypass -File .\scripts\build-release.ps1 -Version 1.1.0

# Self-contained (bundles .NET 8 runtime)
powershell -ExecutionPolicy Bypass -File .\scripts\build-release.ps1 -Version 1.1.0 -SelfContained
```

Output artifacts in `.\dist\`:
- `HyperState-v1.1.0-win-x64-portable.zip`
- `HyperState-v1.1.0-Setup.exe` *(multi-language wizard with destination folder picker, app language selection, and optional Windows startup)*

Pushing a version tag (e.g. `git tag v1.1.0 && git push origin v1.1.0`) also triggers [`.github/workflows/release.yml`](.github/workflows/release.yml) to build and publish both artifacts automatically to GitHub Releases.

---

## Project Structure

```text
HyperState/
├── Assets/                     # Multi-resolution application icon
├── Core/
│   ├── Abstractions/           # IBatteryProvider, IDeviceDiscoveryService, ISettingsStore, IStartupManager
│   ├── Models/                 # BatteryReading, DeviceCategory, DeviceInfo, PollResult
│   └── Settings/               # AppSettings (persisted in %LOCALAPPDATA%\HyperState\settings.json)
├── Infrastructure/
│   ├── Bluetooth/              # Discovery, CategoryDetector, BatteryMonitorService, Providers/
│   ├── Diagnostics/            # Rotating opt-in AppLogger
│   ├── Settings/               # Atomic JsonSettingsStore
│   └── System/                 # RegistryStartupManager (HKCU\...\Run)
├── Localization/               # LocalizationManager (12 explicit languages)
├── Native/                     # Centralized Win32 / HID / XInput / DWM P/Invoke declarations
├── Resources/                  # Standard .NET .resx localization files
├── UI/                         # TaskbarBatteryWidget, HyperStateAppContext, DevicesForm, AboutForm
├── installer/                  # Inno Setup 6 multi-language installer script (HyperState.iss)
└── scripts/                    # Release build & packaging script (build-release.ps1)
```

---

## Adding a New Device Provider

HyperState is designed so new wireless protocols can be added without touching UI code:

1. Implement `IBatteryProvider` in `Infrastructure/Bluetooth/Providers/`.
2. Return `ServiceUuid = Guid.Empty` and implement `DiscoverDirectlyAsync` for USB HID / OS API providers, or provide a BLE `ServiceUuid` + `MatchesAdvertisement` for GATT providers.
3. Register your provider in `Program.cs`.

---

## License

This project is licensed under the [MIT License](LICENSE).

## Author

**Pavlo Dergachov** — [@pdergachev2018](https://github.com/pdergachev2018)
