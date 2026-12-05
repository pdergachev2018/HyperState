namespace HyperState.Core.Abstractions;

/// <summary>
/// Manages launching the application automatically when Windows starts.
/// </summary>
public interface IStartupManager
{
    bool IsEnabled();
    void SetEnabled(bool enabled);
}
