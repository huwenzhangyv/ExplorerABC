using Microsoft.Win32;

namespace ExplorerABC;

/// <summary>
/// Storage behind the autostart switch. The app uses <see cref="RegistryAutoStartStore"/>; tests
/// inject an in-memory store so they do not touch the real HKCU Run key.
/// </summary>
public interface IAutoStartStore
{
    string? Read(string keyPath, string valueName);
    void Write(string keyPath, string valueName, string value);
    void Delete(string keyPath, string valueName);
}

/// <summary>Per-user Run key under HKCU. No administrator rights needed; uninstall cleans it up.</summary>
public sealed class RegistryAutoStartStore : IAutoStartStore
{
    public string? Read(string keyPath, string valueName)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(keyPath, writable: false);
        return key?.GetValue(valueName) as string;
    }

    public void Write(string keyPath, string valueName, string value)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(keyPath, writable: true)
            ?? throw new InvalidOperationException("cannot open the current-user Run registry key");
        key.SetValue(valueName, value, RegistryValueKind.String);
    }

    public void Delete(string keyPath, string valueName)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(keyPath, writable: true);
        key?.DeleteValue(valueName, throwOnMissingValue: false);
    }
}

/// <summary>
/// Per-user "start with Windows" switch stored in HKCU\Software\Microsoft\Windows\CurrentVersion\Run.
/// The tray menu toggles it; install/uninstall scripts use the same value name.
/// </summary>
public sealed class AutoStartService
{
    public const string ValueName = "ExplorerABC";
    public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private readonly string _runKeyPath;
    private readonly string _command;
    private readonly IAutoStartStore _store;

    /// <param name="runKeyPath">Registry key under HKCU; defaults to the standard Run key.</param>
    /// <param name="command">Command line stored in the Run value; defaults to this executable, quoted.</param>
    /// <param name="store">Registry access; tests pass an in-memory store.</param>
    public AutoStartService(string? runKeyPath = null, string? command = null, IAutoStartStore? store = null)
    {
        _runKeyPath = string.IsNullOrWhiteSpace(runKeyPath) ? RunKeyPath : runKeyPath;
        _command = string.IsNullOrWhiteSpace(command) ? BuildCommand() : command;
        _store = store ?? new RegistryAutoStartStore();
    }

    public string Command => _command;

    public string KeyPath => _runKeyPath;

    /// <summary>Quotes one executable path for a Run value.</summary>
    public static string Quote(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
            throw new ArgumentException("executable path is empty", nameof(executablePath));
        return "\"" + executablePath.Trim().Trim('"') + "\"";
    }

    /// <summary>
    /// Builds the command stored in the Run value. In a normal install that is just the apphost exe.
    /// When the app is started as `dotnet ExplorerABC.dll` (development), prefer the sibling apphost
    /// if it exists, otherwise fall back to `"dotnet" "ExplorerABC.dll"`.
    /// </summary>
    public static string BuildCommand()
    {
        string? exe = Environment.ProcessPath;

        if (!string.IsNullOrEmpty(exe) &&
            Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            // Development launch: `dotnet ExplorerABC.dll`. The apphost sits next to the dll in
            // the build output; prefer it so autostart does not depend on the dotnet command.
            string baseDir = AppContext.BaseDirectory;
            string apphost = Path.Combine(baseDir, "ExplorerABC.exe");
            if (File.Exists(apphost))
                return Quote(apphost);
            return Quote(exe) + " " + Quote(Path.Combine(baseDir, "ExplorerABC.dll"));
        }

        if (string.IsNullOrWhiteSpace(exe))
            throw new InvalidOperationException("cannot determine the executable path for autostart");
        return Quote(exe);
    }

    /// <summary>True when our Run value exists and is non-empty. Storage errors count as "off".</summary>
    public bool IsEnabled()
    {
        try
        {
            return !string.IsNullOrWhiteSpace(_store.Read(_runKeyPath, ValueName));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Writes or removes our Run value; returns the resulting state. Other Run values are untouched.</summary>
    public bool SetEnabled(bool enabled)
    {
        if (enabled)
            _store.Write(_runKeyPath, ValueName, _command);
        else
            _store.Delete(_runKeyPath, ValueName);
        return IsEnabled();
    }

    public bool Toggle() => SetEnabled(!IsEnabled());
}
