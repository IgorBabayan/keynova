using System.Runtime.Versioning;
using Keynova.Platform.Abstractions;
using Keynova.Platform.Linux.Icons;
using Keynova.Platform.Linux.X11;
using Microsoft.Extensions.DependencyInjection;

namespace Keynova.Platform.Linux;

/// <summary>What Keynova can do in this Linux session, shown in Settings → Advanced.</summary>
public sealed class LinuxCapabilityService(LinuxSession? session = null, ISystemPowerService? power = null, LinuxAlertSoundService? sound = null) : IPlatformCapabilityService
{
    private readonly LinuxSession _session = session ?? LinuxSession.Current;

    public string PlatformName => _session.IsWayland ? "Linux (Wayland)" : _session.IsX11 ? "Linux (X11)" : "Linux";

    public IReadOnlyList<PlatformCapability> GetCapabilities()
    {
        var x11 = _session.IsX11;
        var x11Only = _session.IsWayland ? "Wayland doesn't allow this for apps; it works in an X11 session." : "Needs an X11 session.";
        return
        [
            new(CapabilityIds.ApplicationDiscovery, "Application discovery", CapabilityStatus.Available, ".desktop files, including Flatpak and Snap"),
            new(CapabilityIds.ApplicationIcons, "Application icons", CapabilityStatus.Available, "Icon theme (PNG and SVG)"),
            new(CapabilityIds.Elevation, "Run as administrator", CapabilityStatus.Unavailable, "Graphical apps can't run as root safely; use pkexec or sudo in a terminal."),
            new(CapabilityIds.GlobalHotkeys, "Global shortcuts", x11 ? CapabilityStatus.Available : CapabilityStatus.Unavailable,
                x11 ? "XGrabKey" : "Bind a shortcut to \"keynova --toggle\" in your desktop's keyboard settings."),
            new(CapabilityIds.CursorMonitor, "Open on the cursor's monitor", x11 ? CapabilityStatus.Available : CapabilityStatus.Unavailable, x11 ? null : x11Only),
            new(CapabilityIds.WindowActivation, "Activate running applications", x11 ? CapabilityStatus.Limited : CapabilityStatus.Unavailable,
                x11 ? "Matches windows by program; Flatpak and Snap apps open a new window" : x11Only),
            new(CapabilityIds.WindowSwitcher, "Switch between open windows", x11 ? CapabilityStatus.Available : CapabilityStatus.Unavailable,
                x11 ? "_NET_CLIENT_LIST; needs an EWMH window manager" : x11Only),
            new(CapabilityIds.AutoStart, "Launch at login", CapabilityStatus.Available, "~/.config/autostart"),
            new(CapabilityIds.Tray, "Tray icon", CapabilityStatus.Limited, "StatusNotifier; GNOME needs the AppIndicator extension"),
            new(CapabilityIds.OpenFiles, "Open files, folders and links", CapabilityStatus.Available, "xdg-open"),
            new(CapabilityIds.Power, "Lock, sleep, restart and shut down",
                power?.IsSupported(PowerAction.ShutDown) == true ? CapabilityStatus.Available : CapabilityStatus.Unavailable, "systemd-logind and polkit"),
            new(CapabilityIds.Processes, "Quit and force quit apps", CapabilityStatus.Available, "SIGTERM to quit, SIGKILL to force quit; your own processes only"),
            new(CapabilityIds.ClipboardHistory, "Clipboard history", x11 ? CapabilityStatus.Available : CapabilityStatus.Unavailable,
                x11 ? "XFixes; skips content password managers mark as secret" : x11Only),
            new(CapabilityIds.Paste, "Paste into the previous app", x11 ? CapabilityStatus.Available : CapabilityStatus.Unavailable, x11 ? "XTest" : x11Only),
            sound?.Command is { } play
                ? new(CapabilityIds.AlertSound, "Sound for timers and reminders", CapabilityStatus.Available,
                    Path.GetFileName(play.Program) == "canberra-gtk-play" ? "Your sound theme, through libcanberra" : $"The freedesktop sound theme, through {Path.GetFileName(play.Program)}")
                : new(CapabilityIds.AlertSound, "Sound for timers and reminders", CapabilityStatus.Unavailable,
                    "Needs libcanberra (canberra-gtk-play), or the freedesktop sound theme with PipeWire or PulseAudio"),
        ];
    }
}

public static class ServiceCollectionExtensions
{
    [SupportedOSPlatform("linux")]
    public static IServiceCollection AddKeynovaLinuxPlatform(this IServiceCollection services)
    {
        services.AddSingleton(LinuxSession.Current);
        services.AddSingleton<IProcessRunner, ProcessRunner>();
        services.AddSingleton<IApplicationDiscoveryService>(sp => new LinuxApplicationDiscoveryService(
            sp.GetService<Microsoft.Extensions.Logging.ILogger<LinuxApplicationDiscoveryService>>(), session: sp.GetRequiredService<LinuxSession>()));
        services.AddSingleton<IShellService, ShellService>();
        services.AddSingleton<IApplicationLauncher>(sp => new LinuxApplicationLauncher(
            sp.GetRequiredService<IProcessRunner>(), sp.GetRequiredService<IShellService>(), sp.GetService<Microsoft.Extensions.Logging.ILogger<LinuxApplicationLauncher>>()));
        services.AddSingleton<IApplicationIconProvider>(sp => new LinuxIconProvider(
            sp.GetRequiredService<IProcessRunner>(), sp.GetService<Microsoft.Extensions.Logging.ILogger<LinuxIconProvider>>()));
        services.AddSingleton<X11UserTime>();
        services.AddSingleton<IGlobalHotkeyService>(sp => new X11HotkeyService(
            sp.GetService<Microsoft.Extensions.Logging.ILogger<X11HotkeyService>>(), sp.GetRequiredService<LinuxSession>(), userTime: sp.GetRequiredService<X11UserTime>()));
        services.AddSingleton<IWindowPlacementService>(sp => new X11WindowPlacementService(sp.GetRequiredService<LinuxSession>()));
        services.AddSingleton<IWindowActivationService>(sp => new X11WindowActivationService(sp.GetRequiredService<LinuxSession>(), sp.GetRequiredService<X11UserTime>()));
        services.AddSingleton<IWindowSwitcherService>(sp => new X11WindowSwitcherService(sp.GetRequiredService<LinuxSession>()));
        services.AddSingleton<IProcessService, LinuxProcessService>();
        services.AddSingleton<IAutoStartService>(_ => new LinuxAutoStartService(
            LinuxAutoStartService.BuildCommand(Environment.ProcessPath ?? "keynova", System.Reflection.Assembly.GetEntryAssembly()?.Location)));
        services.AddSingleton<IApplicationMenuService>(_ => new LinuxApplicationMenuService(
            LinuxAutoStartService.BuildProgram(Environment.ProcessPath ?? "keynova", System.Reflection.Assembly.GetEntryAssembly()?.Location)));
        services.AddSingleton<ISystemPowerService>(sp => new LinuxPowerService(
            sp.GetRequiredService<IProcessRunner>(), logger: sp.GetService<Microsoft.Extensions.Logging.ILogger<LinuxPowerService>>()));
        services.AddSingleton<IClipboardMonitor>(sp => new X11ClipboardMonitor(
            sp.GetService<Microsoft.Extensions.Logging.ILogger<X11ClipboardMonitor>>(), sp.GetRequiredService<LinuxSession>()));
        services.AddSingleton<IPasteService>(sp => new X11PasteService(sp.GetRequiredService<LinuxSession>()));
        services.AddSingleton(sp => new LinuxAlertSoundService(
            sp.GetRequiredService<IProcessRunner>(), logger: sp.GetService<Microsoft.Extensions.Logging.ILogger<LinuxAlertSoundService>>()));
        services.AddSingleton<IAlertSoundService>(sp => sp.GetRequiredService<LinuxAlertSoundService>());
        services.AddSingleton<ISecretStore, LinuxSecretStore>();
        services.AddSingleton<ISystemPreferences>(sp => new LinuxSystemPreferences(sp.GetRequiredService<IProcessRunner>()));
        services.AddSingleton<ISystemInfoService, SystemInfoService>();
        services.AddSingleton<ISystemSettingsService>(sp => new LinuxSystemSettings(
            sp.GetRequiredService<IProcessRunner>(), sp.GetRequiredService<LinuxSession>(), logger: sp.GetService<Microsoft.Extensions.Logging.ILogger<LinuxSystemSettings>>()));
        services.AddSingleton<IPlatformCapabilityService>(sp => new LinuxCapabilityService(
            sp.GetRequiredService<LinuxSession>(), sp.GetRequiredService<ISystemPowerService>(), sp.GetRequiredService<LinuxAlertSoundService>()));
        return services;
    }
}
