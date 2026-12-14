using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security;
using System.Security.Principal;
using Keynova.Platform.Abstractions;
using Keynova.Platform.Windows.Native;
using Microsoft.Extensions.Logging;

namespace Keynova.Platform.Windows;

/// <summary>What an internal <c>keynova --admin-shortcuts…</c> command line asks for.</summary>
internal enum AdminShortcutMode
{
    /// <summary>Run as the administrator helper.</summary>
    Helper,

    /// <summary>Register the sign-in task and start the helper (runs elevated).</summary>
    Install,

    /// <summary>Stop the helper and remove the sign-in task (runs elevated).</summary>
    Uninstall,
}

internal readonly record struct AdminShortcutCommand(AdminShortcutMode Mode, string? UserSid = null);

/// <summary>
/// Entry point for the internal command lines of the administrator helper. Handled before anything else
/// starts, so the helper never loads settings, logging or the UI.
/// </summary>
public static class AdminShortcutHost
{
    internal const string HelperOption = "--admin-shortcuts";
    internal const string SetupOption = "--admin-shortcuts-setup";

    /// <summary>Null for every command line that is not one of the helper's (they are not user options).</summary>
    internal static AdminShortcutCommand? Parse(IReadOnlyList<string> args)
    {
        if (args.Count == 1 && args[0] == HelperOption)
        {
            return new AdminShortcutCommand(AdminShortcutMode.Helper);
        }

        if (args.Count == 3 && args[0] == SetupOption && IsSid(args[2]))
        {
            return args[1] switch
            {
                "install" => new AdminShortcutCommand(AdminShortcutMode.Install, args[2]),
                "uninstall" => new AdminShortcutCommand(AdminShortcutMode.Uninstall, args[2]),
                _ => null,
            };
        }

        return null;
    }

    /// <summary>Runs the helper or its setup when <paramref name="args"/> asks for it.</summary>
    [SupportedOSPlatform("windows")]
    public static bool TryRun(IReadOnlyList<string> args, out int exitCode)
    {
        exitCode = 0;
        if (Parse(args) is not { } command)
        {
            return false;
        }

        var self = Environment.ProcessPath ?? "keynova.exe";
        exitCode = command.Mode switch
        {
            AdminShortcutMode.Helper => AdminShortcutHelper.Run(CurrentUserSid(), self),
            AdminShortcutMode.Install => AdminShortcutSetup.Install(command.UserSid!, HelperCommand(self, System.Reflection.Assembly.GetEntryAssembly()?.Location)),
            _ => AdminShortcutSetup.Uninstall(command.UserSid!),
        };
        return true;
    }

    /// <summary>The program and arguments that start Keynova itself with <paramref name="option"/>.</summary>
    internal static (string Program, string Arguments) SelfCommand(string processPath, string? entryAssemblyPath, string option)
    {
        var host = Keynova.Domain.Applications.PathNames.GetFileNameWithoutExtension(processPath);
        return host.Equals("dotnet", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(entryAssemblyPath)
            ? (processPath, $"\"{entryAssemblyPath}\" {option}")
            : (processPath, option);
    }

    internal static (string Program, string Arguments) HelperCommand(string processPath, string? entryAssemblyPath) =>
        SelfCommand(processPath, entryAssemblyPath, HelperOption);

    [SupportedOSPlatform("windows")]
    internal static string CurrentUserSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value ?? throw new InvalidOperationException("The current user has no security identifier.");
    }

    private static bool IsSid(string value) =>
        value.Length is > 4 and < 200 && value.StartsWith("S-1-", StringComparison.Ordinal) && value.AsSpan(4).IndexOfAnyExcept("0123456789-") < 0;
}

/// <summary>
/// The task that starts the helper with the user's administrator rights. Keynova runs it on demand, and Task
/// Scheduler starts it without a UAC prompt, so the prompt appears only when the setting is changed. It has no
/// sign-in trigger: a helper running without Keynova would only hold Keynova's files and block updates.
/// </summary>
internal static class AdminShortcutSetup
{
    /// <summary>One task per user, in a Keynova folder of Task Scheduler.</summary>
    public static string TaskName(string userSid) => $@"Keynova\Admin shortcuts {userSid}";

    public static string BuildTaskXml(string userSid, (string Program, string Arguments) helper)
    {
        var user = SecurityElement.Escape(userSid);
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>Lets Keynova's Win shortcuts work while an app running as administrator is in front. Started by Keynova.</Description>
                <SecurityDescriptor>{SecurityDescriptor(user)}</SecurityDescriptor>
              </RegistrationInfo>
              <Principals>
                <Principal id="Author">
                  <UserId>{user}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>false</StartWhenAvailable>
                <IdleSettings>
                  <StopOnIdleEnd>false</StopOnIdleEnd>
                  <RestartOnIdle>false</RestartOnIdle>
                </IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>4</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{SecurityElement.Escape(helper.Program)}</Command>
                  <Arguments>{SecurityElement.Escape(helper.Arguments)}</Arguments>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    /// <summary>Administrators and the system manage the task; the user may only read and run it (Keynova runs it without administrator rights).</summary>
    public static string SecurityDescriptor(string userSid) => $"D:(A;;FA;;;BA)(A;;FA;;;SY)(A;;GRGX;;;{userSid})";

    /// <summary>Starts the helper; Task Scheduler ignores this while it is already running.</summary>
    [SupportedOSPlatform("windows")]
    public static int Run(string userSid) => Schtasks("/Run", "/TN", TaskName(userSid));

    [SupportedOSPlatform("windows")]
    public static int Install(string userSid, (string Program, string Arguments) helper)
    {
        var file = Path.Combine(Path.GetTempPath(), $"keynova-admin-{Guid.NewGuid():N}.xml");
        try
        {
            // Task Scheduler expects UTF-16 with a byte order mark.
            File.WriteAllText(file, BuildTaskXml(userSid, helper), System.Text.Encoding.Unicode);
            var name = TaskName(userSid);
            Schtasks("/End", "/TN", name);
            var created = Schtasks("/Create", "/TN", name, "/XML", file, "/F");
            return created != 0 ? created : Schtasks("/Run", "/TN", name);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [SupportedOSPlatform("windows")]
    public static int Uninstall(string userSid)
    {
        var name = TaskName(userSid);
        if (Schtasks("/Query", "/TN", name) != 0)
        {
            return 0;
        }

        Schtasks("/End", "/TN", name);
        return Schtasks("/Delete", "/TN", name, "/F");
    }

    [SupportedOSPlatform("windows")]
    private static int Schtasks(params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("schtasks.exe did not start.");
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode;
    }
}

/// <summary>
/// Turns the administrator helper on or off by starting Keynova elevated for the setup, which shows the
/// UAC prompt once. Keynova itself keeps running without administrator rights, and so does everything
/// it starts.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsAdminShortcutService(ILogger<WindowsAdminShortcutService> logger, IGlobalHotkeyService? hotkeys = null) : IAdminShortcutService
{
    /// <summary>How long a started helper gets to connect before it is started once more.</summary>
    private static readonly TimeSpan ConnectWait = TimeSpan.FromSeconds(10);

    public bool IsSupported => true;

    public void StartHelper() => _ = Task.Run(StartHelperAsync);

    private async Task StartHelperAsync()
    {
        try
        {
            // Twice: a helper still waiting for the previous Keynova makes Task Scheduler ignore the first start,
            // and it may quit right after.
            for (var attempt = 0; attempt < 2 && !HelperConnected; attempt++)
            {
                var exitCode = AdminShortcutSetup.Run(AdminShortcutHost.CurrentUserSid());
                if (exitCode != 0)
                {
                    logger.LogWarning("The administrator helper did not start (schtasks exit code {Code}); turn the setting off and on again", exitCode);
                    return;
                }

                await Task.Delay(ConnectWait).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            logger.LogWarning(ex, "The administrator helper could not be started");
        }
    }

    private bool HelperConnected => hotkeys is WindowsGlobalHotkeyService { AdminHelperConnected: true };

    public Task<LaunchResult> SetEnabledAsync(bool enabled, CancellationToken cancellationToken) =>
        Task.Run(() => RunSetup(enabled), cancellationToken);

    private LaunchResult RunSetup(bool enabled)
    {
        var mode = enabled ? "install" : "uninstall";
        var (program, arguments) = AdminShortcutHost.SelfCommand(
            Environment.ProcessPath ?? "keynova.exe",
            System.Reflection.Assembly.GetEntryAssembly()?.Location,
            $"{AdminShortcutHost.SetupOption} {mode} {AdminShortcutHost.CurrentUserSid()}");
        try
        {
            using var process = Process.Start(new ProcessStartInfo(program, arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (process is null)
            {
                return LaunchResult.Failed("The administrator setup did not start.");
            }

            process.WaitForExit();
            if (process.ExitCode == 0)
            {
                return LaunchResult.Success;
            }

            logger.LogWarning("Administrator shortcut setup ({Mode}) failed with exit code {Code}", mode, process.ExitCode);
            return LaunchResult.Failed($"Task Scheduler could not {(enabled ? "register" : "remove")} the helper (error {process.ExitCode}).");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == NativeMethods.ERROR_CANCELLED)
        {
            return LaunchResult.Cancelled;
        }
        catch (Win32Exception ex)
        {
            logger.LogWarning(ex, "Administrator shortcut setup ({Mode}) could not start", mode);
            return LaunchResult.Failed($"The administrator setup could not start: {ex.Message}");
        }
    }
}
