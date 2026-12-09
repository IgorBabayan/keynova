using System.Runtime.Versioning;
using Keynova.Platform.Abstractions;
using Microsoft.Win32;

namespace Keynova.Platform.Windows;

/// <summary>Per-user startup entries (HKCU Run key and Task Manager's enable/disable flag).</summary>
public interface IStartupRegistry
{
    string? GetCommand(string name);

    void SetCommand(string name, string command);

    void DeleteCommand(string name);

    /// <summary>Task Manager's StartupApproved value; an odd first byte means "disabled".</summary>
    byte[]? GetApproval(string name);

    void SetApproval(string name, byte[] value);
}

/// <summary>
/// Launch at login through the per-user Run key: no administrator rights, one entry that is overwritten
/// rather than duplicated, and the Task Manager "Disabled" state is respected and reported.
/// </summary>
public sealed class WindowsAutoStartService(IStartupRegistry registry, string command) : IAutoStartService
{
    public const string EntryName = "Keynova";

    private static readonly byte[] EnabledApproval = [0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

    public bool IsSupported => true;

    public string Command => command;

    /// <summary>Command line for the current executable; starts hidden so login stays unobtrusive.</summary>
    public static string BuildCommand(string processPath, string? entryAssemblyPath)
    {
        var host = Keynova.Domain.Applications.PathNames.GetFileNameWithoutExtension(processPath);
        return host.Equals("dotnet", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(entryAssemblyPath)
            ? $"\"{processPath}\" \"{entryAssemblyPath}\" --hide"
            : $"\"{processPath}\" --hide";
    }

    public bool IsEnabled()
    {
        var registered = registry.GetCommand(EntryName);
        if (registered is null || !string.Equals(registered.Trim(), command, StringComparison.OrdinalIgnoreCase))
        {
            // Missing, or left over from a copy of Keynova at another location.
            return false;
        }

        return registry.GetApproval(EntryName) is not { Length: > 0 } approval || (approval[0] & 1) == 0;
    }

    public void SetEnabled(bool enabled)
    {
        if (!enabled)
        {
            registry.DeleteCommand(EntryName);
            return;
        }

        registry.SetCommand(EntryName, command);
        if (registry.GetApproval(EntryName) is { Length: > 0 } approval && (approval[0] & 1) == 1)
        {
            // The user disabled it in Task Manager earlier; turning it on here re-enables it.
            registry.SetApproval(EntryName, EnabledApproval);
        }
    }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsStartupRegistry : IStartupRegistry
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    public string? GetCommand(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(name) as string;
    }

    public void SetCommand(string name, string command)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        key.SetValue(name, command, RegistryValueKind.String);
    }

    public void DeleteCommand(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }

    public byte[]? GetApproval(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(ApprovedKey);
        return key?.GetValue(name) as byte[];
    }

    public void SetApproval(string name, byte[] value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(ApprovedKey, writable: true);
        key.SetValue(name, value, RegistryValueKind.Binary);
    }
}
