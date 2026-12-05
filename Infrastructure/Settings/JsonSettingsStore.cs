using System;
using System.IO;
using System.Text.Json;
using HyperState.Core.Abstractions;
using HyperState.Core.Settings;
using HyperState.Infrastructure.Diagnostics;

namespace HyperState.Infrastructure.Settings;

/// <summary>
/// Persists <see cref="AppSettings"/> as indented JSON in %LOCALAPPDATA%\HyperState\settings.json.
/// </summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly AppLogger _logger;
    private readonly string _settingsPath;

    public JsonSettingsStore(AppLogger logger, string? settingsPath = null)
    {
        _logger = logger;
        _settingsPath = settingsPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HyperState",
            "settings.json");
    }

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_settingsPath))
                return new AppSettings();

            string json = File.ReadAllText(_settingsPath);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions) ?? new AppSettings();
            settings.PollIntervalSeconds = Math.Clamp(settings.PollIntervalSeconds, 15, 600);
            return settings;
        }
        catch (Exception ex)
        {
            _logger.Error($"Failed to load settings from {_settingsPath}; falling back to defaults.", ex);
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        try
        {
            string? directory = Path.GetDirectoryName(_settingsPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string tempPath = _settingsPath + ".tmp";
            string json = JsonSerializer.Serialize(settings, SerializerOptions);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _settingsPath, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger.Error($"Failed to save settings to {_settingsPath}.", ex);
        }
    }
}
