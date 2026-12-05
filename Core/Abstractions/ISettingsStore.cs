using HyperState.Core.Settings;

namespace HyperState.Core.Abstractions;

/// <summary>
/// Loads and persists application user settings.
/// </summary>
public interface ISettingsStore
{
    AppSettings Load();
    void Save(AppSettings settings);
}
