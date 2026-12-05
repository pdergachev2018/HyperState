using System;
using System.Diagnostics;
using System.IO;

namespace HyperState.Infrastructure.Diagnostics;

/// <summary>
/// Lightweight, thread-safe file logger with automatic size rotation stored in %LOCALAPPDATA%\HyperState.
/// Disabled by default until enabled by the user in Settings.
/// </summary>
public sealed class AppLogger
{
    private const long MaxLogBytes = 1024 * 1024; // 1 MB
    private readonly object _sync = new();

    public string LogFilePath { get; }

    /// <summary>Controls whether log entries are written to disk.</summary>
    public bool IsEnabled { get; set; }

    public AppLogger(string? logFilePath = null, bool isEnabled = false)
    {
        LogFilePath = logFilePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HyperState",
            "hyperstate.log");
        IsEnabled = isEnabled;
    }

    public void Info(string message) => Write("INFO", message);

    public void Warn(string message) => Write("WARN", message);

    public void Error(string message, Exception? exception = null)
    {
        string full = exception is null ? message : $"{message}{Environment.NewLine}{exception}";
        Write("ERROR", full);
    }

    public void OpenLogFile()
    {
        try
        {
            string? directory = Path.GetDirectoryName(LogFilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            if (!File.Exists(LogFilePath))
            {
                File.WriteAllText(
                    LogFilePath,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [INFO] Debug log file created (logging enabled={IsEnabled}).{Environment.NewLine}");
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = LogFilePath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to open log file: {ex}");
        }
    }

    private void Write(string level, string message)
    {
        string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {message}";
        Debug.WriteLine(line);

        if (!IsEnabled)
            return;

        try
        {
            lock (_sync)
            {
                string? directory = Path.GetDirectoryName(LogFilePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                RotateIfOversized();
                File.AppendAllText(LogFilePath, line + Environment.NewLine);
            }
        }
        catch
        {
            // Never allow logging I/O failures to disrupt the taskbar utility.
        }
    }

    private void RotateIfOversized()
    {
        if (!File.Exists(LogFilePath))
            return;

        var info = new FileInfo(LogFilePath);
        if (info.Length < MaxLogBytes)
            return;

        string backupPath = LogFilePath + ".old";
        File.Move(LogFilePath, backupPath, overwrite: true);
    }
}
