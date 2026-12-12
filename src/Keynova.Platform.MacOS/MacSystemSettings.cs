using Keynova.Platform.Abstractions;

namespace Keynova.Platform.MacOS;

/// <summary>
/// Panes of System Settings (macOS 13 and later), opened with x-apple.systempreferences: URLs through Launch Services.
/// An ID a release doesn't know opens System Settings on its last pane instead of failing.
/// </summary>
public sealed class MacSystemSettings(IShellService shell) : UriSystemSettingsService(shell)
{
    private const string Location = "System Settings";
    private const string Prefix = "x-apple.systempreferences:";

    private static readonly (string, string, string, string)[] Pages =
    [
        (Prefix + "com.apple.wifi-settings-extension", "Wi-Fi", Location, "wifi wireless network"),
        (Prefix + "com.apple.BluetoothSettings", "Bluetooth", Location, "bluetooth pair devices headphones"),
        (Prefix + "com.apple.Network-Settings.extension", "Network", Location, "network ethernet firewall internet"),
        (Prefix + "com.apple.NetworkExtensionSettingsUI.NESettingsUIExtension", "VPN", Location, "vpn private network"),
        (Prefix + "com.apple.Notifications-Settings.extension", "Notifications", Location, "alerts banners"),
        (Prefix + "com.apple.Sound-Settings.extension", "Sound", Location, "audio volume speakers microphone output input alert"),
        (Prefix + "com.apple.Focus-Settings.extension", "Focus", Location, "do not disturb"),
        (Prefix + "com.apple.Screen-Time-Settings.extension", "Screen Time", Location, "limits parental controls"),
        (Prefix + "com.apple.systempreferences.GeneralSettings", "General", Location, "general"),
        (Prefix + "com.apple.SystemProfiler.AboutExtension", "About", Location, "about this mac serial version model"),
        (Prefix + "com.apple.Software-Update-Settings.extension", "Software Update", Location, "updates upgrade macos"),
        (Prefix + "com.apple.settings.Storage", "Storage", Location, "disk space storage"),
        (Prefix + "com.apple.LoginItems-Settings.extension", "Login Items", Location, "startup autostart login background"),
        (Prefix + "com.apple.Date-Time-Settings.extension", "Date & Time", Location, "date time clock time zone"),
        (Prefix + "com.apple.Localization-Settings.extension", "Language & Region", Location, "language region locale"),
        (Prefix + "com.apple.Sharing-Settings.extension", "Sharing", Location, "file sharing screen sharing airdrop remote login computer name"),
        (Prefix + "com.apple.Time-Machine-Settings.extension", "Time Machine", Location, "backup"),
        (Prefix + "com.apple.Startup-Disk-Settings.extension", "Startup Disk", Location, "boot disk"),
        (Prefix + "com.apple.Appearance-Settings.extension", "Appearance", Location, "dark mode light mode accent color"),
        (Prefix + "com.apple.Accessibility-Settings.extension", "Accessibility", Location, "voiceover zoom contrast reduce motion"),
        (Prefix + "com.apple.ControlCenter-Settings.extension", "Control Center", Location, "menu bar"),
        (Prefix + "com.apple.Siri-Settings.extension", "Siri & Spotlight", Location, "siri spotlight apple intelligence"),
        (Prefix + "com.apple.settings.PrivacySecurity.extension", "Privacy & Security", Location, "privacy permissions security filevault gatekeeper accessibility"),
        (Prefix + "com.apple.Desktop-Settings.extension", "Desktop & Dock", Location, "dock mission control stage manager hot corners windows"),
        (Prefix + "com.apple.Displays-Settings.extension", "Displays", Location, "screen monitor resolution brightness night shift"),
        (Prefix + "com.apple.Wallpaper-Settings.extension", "Wallpaper", Location, "background desktop picture"),
        (Prefix + "com.apple.ScreenSaver-Settings.extension", "Screen Saver", Location, "screensaver"),
        (Prefix + "com.apple.Battery-Settings.extension", "Battery", Location, "battery power energy low power mode"),
        (Prefix + "com.apple.Lock-Screen-Settings.extension", "Lock Screen", Location, "lock screen sleep display off password"),
        (Prefix + "com.apple.Touch-ID-Settings.extension", "Touch ID & Password", Location, "fingerprint password login"),
        (Prefix + "com.apple.Users-Groups-Settings.extension", "Users & Groups", Location, "users accounts guest"),
        (Prefix + "com.apple.Passwords-Settings.extension", "Passwords", Location, "passwords keychain"),
        (Prefix + "com.apple.Internet-Accounts-Settings.extension", "Internet Accounts", Location, "email accounts mail google"),
        (Prefix + "com.apple.Keyboard-Settings.extension", "Keyboard", Location, "keyboard shortcuts input sources dictation"),
        (Prefix + "com.apple.Trackpad-Settings.extension", "Trackpad", Location, "gestures tap to click scroll"),
        (Prefix + "com.apple.Mouse-Settings.extension", "Mouse", Location, "mouse pointer scroll"),
        (Prefix + "com.apple.Print-Scan-Settings.extension", "Printers & Scanners", Location, "printer scanner print"),
    ];

    protected override string Scheme => "x-apple.systempreferences";

    protected override IReadOnlyList<(string Uri, string Title, string Location, string Keywords)> Table => Pages;
}
