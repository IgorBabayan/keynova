using Keynova.Platform.Abstractions;

namespace Keynova.Platform.Windows;

/// <summary>
/// Pages of the Windows Settings app, opened with their ms-settings: URIs. Windows 10 and 11 both accept these;
/// a page a build doesn't have opens the Settings home page instead of failing.
/// </summary>
public sealed class WindowsSystemSettings(IShellService shell) : UriSystemSettingsService(shell)
{
    private const string SystemSection = "Settings › System";
    private const string Devices = "Settings › Bluetooth & devices";
    private const string Network = "Settings › Network & internet";
    private const string Personalization = "Settings › Personalization";
    private const string Apps = "Settings › Apps";
    private const string Accounts = "Settings › Accounts";
    private const string Time = "Settings › Time & language";
    private const string Gaming = "Settings › Gaming";
    private const string Accessibility = "Settings › Accessibility";
    private const string Privacy = "Settings › Privacy & security";
    private const string Update = "Settings › Windows Update";

    private static readonly (string, string, string, string)[] Pages =
    [
        ("ms-settings:display", "Display", SystemSection, "screen monitor resolution brightness scale hdr"),
        ("ms-settings:nightlight", "Night Light", SystemSection, "blue light warm color"),
        ("ms-settings:sound", "Sound", SystemSection, "audio volume speakers microphone output input"),
        ("ms-settings:notifications", "Notifications", SystemSection, "alerts banners"),
        ("ms-settings:quiethours", "Focus", SystemSection, "do not disturb focus assist quiet hours"),
        ("ms-settings:powersleep", "Power & Sleep", SystemSection, "power battery sleep screen timeout energy"),
        ("ms-settings:batterysaver", "Battery Saver", SystemSection, "battery power energy"),
        ("ms-settings:storagesense", "Storage", SystemSection, "disk space storage sense cleanup drives"),
        ("ms-settings:multitasking", "Multitasking", SystemSection, "snap windows virtual desktops alt tab"),
        ("ms-settings:project", "Projecting to This PC", SystemSection, "miracast wireless display"),
        ("ms-settings:remotedesktop", "Remote Desktop", SystemSection, "rdp remote access"),
        ("ms-settings:clipboard", "Clipboard", SystemSection, "copy paste history sync"),
        ("ms-settings:troubleshoot", "Troubleshoot", SystemSection, "fix problems troubleshooters"),
        ("ms-settings:recovery", "Recovery", SystemSection, "reset this pc restore advanced startup"),
        ("ms-settings:about", "About", SystemSection, "system info device specifications pc name rename version"),

        ("ms-settings:bluetooth", "Bluetooth & Devices", Devices, "bluetooth pair devices headphones"),
        ("ms-settings:printers", "Printers & Scanners", Devices, "printer scanner print"),
        ("ms-settings:mousetouchpad", "Mouse", Devices, "mouse pointer cursor scroll buttons"),
        ("ms-settings:devices-touchpad", "Touchpad", Devices, "trackpad gestures tap"),
        ("ms-settings:typing", "Typing", Devices, "keyboard autocorrect spelling suggestions"),
        ("ms-settings:pen", "Pen & Windows Ink", Devices, "stylus ink"),
        ("ms-settings:autoplay", "AutoPlay", Devices, "removable drives media"),
        ("ms-settings:usb", "USB", Devices, "usb notifications"),
        ("ms-settings:camera", "Cameras", Devices, "webcam camera"),

        ("ms-settings:network-status", "Network & Internet", Network, "network internet connection status"),
        ("ms-settings:network-wifi", "Wi-Fi", Network, "wifi wireless wlan hotspot networks"),
        ("ms-settings:network-ethernet", "Ethernet", Network, "wired lan cable"),
        ("ms-settings:network-vpn", "VPN", Network, "vpn private network"),
        ("ms-settings:network-mobilehotspot", "Mobile Hotspot", Network, "hotspot tethering share connection"),
        ("ms-settings:network-airplanemode", "Airplane Mode", Network, "flight mode airplane wireless"),
        ("ms-settings:network-proxy", "Proxy", Network, "proxy server pac"),
        ("ms-settings:datausage", "Data Usage", Network, "data limit metered"),

        ("ms-settings:personalization-background", "Background", Personalization, "wallpaper desktop background picture"),
        ("ms-settings:colors", "Colors", Personalization, "dark mode light mode theme accent color"),
        ("ms-settings:themes", "Themes", Personalization, "theme cursor icons"),
        ("ms-settings:lockscreen", "Lock Screen", Personalization, "lock screen spotlight screen saver"),
        ("ms-settings:personalization-start", "Start", Personalization, "start menu"),
        ("ms-settings:taskbar", "Taskbar", Personalization, "taskbar tray system tray"),
        ("ms-settings:fonts", "Fonts", Personalization, "font typeface"),

        ("ms-settings:appsfeatures", "Installed Apps", Apps, "uninstall programs apps features remove"),
        ("ms-settings:defaultapps", "Default Apps", Apps, "default browser file associations open with"),
        ("ms-settings:optionalfeatures", "Optional Features", Apps, "features capabilities"),
        ("ms-settings:startupapps", "Startup Apps", Apps, "startup autostart login boot"),
        ("ms-settings:appsforwebsites", "Apps for Websites", Apps, "links websites"),
        ("ms-settings:videoplayback", "Video Playback", Apps, "video hdr playback"),
        ("ms-settings:maps", "Offline Maps", Apps, "maps"),

        ("ms-settings:yourinfo", "Your Info", Accounts, "account profile picture microsoft account"),
        ("ms-settings:emailandaccounts", "Email & Accounts", Accounts, "email accounts mail"),
        ("ms-settings:signinoptions", "Sign-in Options", Accounts, "password pin windows hello fingerprint face login"),
        ("ms-settings:workplace", "Access Work or School", Accounts, "work school organization"),
        ("ms-settings:otherusers", "Other Users", Accounts, "family users people add user"),
        ("ms-settings:backup", "Windows Backup", Accounts, "backup onedrive sync"),

        ("ms-settings:dateandtime", "Date & Time", Time, "date time clock time zone"),
        ("ms-settings:regionlanguage", "Language & Region", Time, "language region locale keyboard layout input"),
        ("ms-settings:speech", "Speech", Time, "voice speech recognition"),

        ("ms-settings:gaming-gamebar", "Game Bar", Gaming, "xbox game bar"),
        ("ms-settings:gaming-gamedvr", "Captures", Gaming, "screen recording capture clips"),
        ("ms-settings:gaming-gamemode", "Game Mode", Gaming, "performance games"),

        ("ms-settings:easeofaccess-display", "Text Size", Accessibility, "font size larger text"),
        ("ms-settings:easeofaccess-visualeffects", "Visual Effects", Accessibility, "animations transparency scrollbars"),
        ("ms-settings:easeofaccess-mousepointer", "Mouse Pointer & Touch", Accessibility, "cursor size color pointer"),
        ("ms-settings:easeofaccess-magnifier", "Magnifier", Accessibility, "zoom magnify"),
        ("ms-settings:easeofaccess-highcontrast", "Contrast Themes", Accessibility, "high contrast"),
        ("ms-settings:easeofaccess-narrator", "Narrator", Accessibility, "screen reader"),
        ("ms-settings:easeofaccess-closedcaptioning", "Captions", Accessibility, "subtitles closed captions"),
        ("ms-settings:easeofaccess-keyboard", "Keyboard Accessibility", Accessibility, "sticky keys filter keys on-screen keyboard"),

        ("ms-settings:windowsdefender", "Windows Security", Privacy, "antivirus defender firewall security"),
        ("ms-settings:privacy", "Privacy", Privacy, "permissions privacy"),
        ("ms-settings:privacy-location", "Location", Privacy, "location gps"),
        ("ms-settings:privacy-webcam", "Camera Permissions", Privacy, "camera webcam permissions"),
        ("ms-settings:privacy-microphone", "Microphone Permissions", Privacy, "microphone mic permissions"),
        ("ms-settings:findmydevice", "Find My Device", Privacy, "lost stolen locate"),
        ("ms-settings:developers", "For Developers", Privacy, "developer mode sudo terminal"),

        ("ms-settings:windowsupdate", "Windows Update", Update, "updates upgrade patches check for updates"),
        ("ms-settings:windowsupdate-history", "Update History", Update, "updates installed history"),
        ("ms-settings:windowsupdate-options", "Advanced Update Options", Update, "updates restart active hours delivery optimization"),
        ("ms-settings:windowsinsider", "Windows Insider Program", Update, "insider preview builds"),
    ];

    protected override string Scheme => "ms-settings";

    protected override IReadOnlyList<(string Uri, string Title, string Location, string Keywords)> Table => Pages;
}
