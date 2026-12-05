using System;
using System.Threading;
using System.Windows.Forms;
using HyperState.Core.Abstractions;
using HyperState.Infrastructure.Bluetooth;
using HyperState.Infrastructure.Bluetooth.Providers;
using HyperState.Infrastructure.Diagnostics;
using HyperState.Infrastructure.Settings;
using HyperState.Infrastructure.System;
using HyperState.Localization;
using HyperState.UI;

namespace HyperState;

internal static class Program
{
    private const string SingleInstanceMutexName = @"Local\HyperState_SingleInstance";

    [STAThread]
    private static void Main(string[] args)
    {
        var logger = new AppLogger();
        var settingsStore = new JsonSettingsStore(logger);

        if (ApplyCliOptions(args, settingsStore, logger))
            return;

        using var singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
            return;

        ApplicationConfiguration.Initialize();

        var startupManager = new RegistryStartupManager(logger);
        var localization = new LocalizationManager();

        IBatteryProvider[] providers =
        {
            new JieLiRcspBatteryProvider(logger),
            new LogitechHidppBatteryProvider(logger),
            new XInputGamepadBatteryProvider(logger),
            new WindowsBluetoothPnPBatteryProvider(logger),
            new BleStandardBatteryProvider(logger)
        };

        var discoveryService = new BleDeviceDiscoveryService(providers, logger);
        var monitorService = new BatteryMonitorService(providers, discoveryService, settingsStore, logger);
        logger.IsEnabled = monitorService.Settings.DebugLoggingEnabled;

        using var appContext = new HyperStateAppContext(monitorService, startupManager, localization, logger);
        Application.Run(appContext);
    }

    /// <summary>
    /// Applies installer/CLI options such as <c>--set-language=en|uk|de|...</c>.
    /// Returns <see langword="true"/> when <c>--apply-settings-only</c> is specified and the process should exit immediately.
    /// </summary>
    private static bool ApplyCliOptions(string[] args, ISettingsStore settingsStore, AppLogger logger)
    {
        string? languageArg = null;
        bool applyOnly = false;

        foreach (string arg in args)
        {
            if (arg.StartsWith("--set-language=", StringComparison.OrdinalIgnoreCase))
            {
                languageArg = arg["--set-language=".Length..].Trim();
            }
            else if (arg.Equals("--apply-settings-only", StringComparison.OrdinalIgnoreCase))
            {
                applyOnly = true;
            }
        }

        if (!string.IsNullOrWhiteSpace(languageArg))
        {
            var settings = settingsStore.Load();
            settings.Language = LocalizationManager.NormalizeLanguageCode(languageArg);
            settingsStore.Save(settings);
            logger.Info($"Applied language setting via CLI: {settings.Language}");
        }

        return applyOnly;
    }
}
