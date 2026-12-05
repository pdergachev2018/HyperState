using System;
using System.IO;
using HyperState.Core.Abstractions;
using HyperState.Infrastructure.Diagnostics;
using Microsoft.Win32;

namespace HyperState.Infrastructure.System;

/// <summary>
/// Manages per-user Windows autostart via HKCU\Software\Microsoft\Windows\CurrentVersion\Run.
/// </summary>
public sealed class RegistryStartupManager : IStartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "HyperState";

    private readonly AppLogger _logger;

    public RegistryStartupManager(AppLogger logger)
    {
        _logger = logger;
    }

    public bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(ValueName) is string value && !string.IsNullOrWhiteSpace(value);
        }
        catch (Exception ex)
        {
            _logger.Error("Failed to query Windows startup registry entry.", ex);
            return false;
        }
    }

    public void SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);

            if (key is null)
                return;

            if (enabled)
            {
                string executablePath = ResolveExecutablePath();
                key.SetValue(ValueName, $"\"{executablePath}\"", RegistryValueKind.String);
                _logger.Info($"Enabled Windows startup: {executablePath}");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                _logger.Info("Disabled Windows startup.");
            }
        }
        catch (Exception ex)
        {
            _logger.Error($"Failed to set Windows startup to {enabled}.", ex);
        }
    }

    private static string ResolveExecutablePath()
    {
        string? processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
        {
            // Avoid registering dotnet.exe when toggled during `dotnet run` development sessions.
            string fileName = Path.GetFileNameWithoutExtension(processPath);
            if (!fileName.Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            {
                return processPath;
            }
        }

        string appHostCandidate = Path.Combine(AppContext.BaseDirectory, "HyperState.exe");
        return File.Exists(appHostCandidate) ? appHostCandidate : (processPath ?? appHostCandidate);
    }
}
