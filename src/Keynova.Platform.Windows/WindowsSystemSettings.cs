using Keynova.Platform.Abstractions;

namespace Keynova.Platform.Windows;

/// <summary>
/// Pages of the Windows Settings app, opened with their ms-settings: URIs, and the settings found on them
/// (named as Windows 11 shows them), each of which opens its page. Windows 10 and 11 both accept these URIs;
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

    /// <summary>
    /// Settings on those pages: "page#name". Windows has no address for one setting, so the page opens.
    /// The title carries the words people type; keywords only add what the title doesn't say.
    /// </summary>
    private static readonly (string, string, string, string)[] Settings =
    [
        ("ms-settings:display#scale", "Scale", SystemSection + " › Display", "dpi zoom size text apps"),
        ("ms-settings:display#resolution", "Display resolution", SystemSection + " › Display", "screen 1080p 1440p 4k"),
        ("ms-settings:display#orientation", "Display orientation", SystemSection + " › Display", "rotate landscape portrait"),
        ("ms-settings:display#brightness", "Brightness", SystemSection + " › Display", "dim screen"),
        ("ms-settings:display#multiple", "Multiple displays", SystemSection + " › Display", "duplicate extend second monitor detect"),
        ("ms-settings:display#hdr", "Use HDR", SystemSection + " › Display", "high dynamic range"),
        ("ms-settings:display-advanced#refresh-rate", "Choose a refresh rate", SystemSection + " › Display › Advanced display", "hz hertz 60 120 144 dynamic"),
        ("ms-settings:display-advancedgraphics#gpu", "Graphics", SystemSection + " › Display", "gpu preference variable refresh rate auto hdr"),

        ("ms-settings:sound#output", "Choose where to play sound", SystemSection + " › Sound", "output speakers headphones device"),
        ("ms-settings:sound#input", "Choose a device for speaking or recording", SystemSection + " › Sound", "input microphone mic"),
        ("ms-settings:sound#mono", "Mono audio", SystemSection + " › Sound", "stereo channels"),
        ("ms-settings:apps-volume#mixer", "Volume mixer", SystemSection + " › Sound", "per app volume"),

        ("ms-settings:notifications#dnd", "Do not disturb", SystemSection + " › Notifications", "dnd silence mute alerts"),
        ("ms-settings:notifications#dnd-auto", "Turn on do not disturb automatically", SystemSection + " › Notifications", "dnd schedule game fullscreen"),
        ("ms-settings:notifications#lock", "Show notifications on the lock screen", SystemSection + " › Notifications", "alerts"),
        ("ms-settings:notifications#sounds", "Allow notifications to play sounds", SystemSection + " › Notifications", "mute alerts"),

        ("ms-settings:powersleep#timeouts", "Screen, sleep, & hibernate timeouts", SystemSection + " › Power & battery", "turn off display after idle"),
        ("ms-settings:powersleep#mode", "Power mode", SystemSection + " › Power & battery", "performance efficiency balanced plan"),
        ("ms-settings:powersleep#lid", "Lid & power button controls", SystemSection + " › Power & battery", "close laptop shut down"),
        ("ms-settings:batterysaver#energy", "Energy saver", SystemSection + " › Power & battery", "battery low percent"),

        ("ms-settings:storagesense#sense", "Storage Sense", SystemSection + " › Storage", "free up space automatically delete"),
        ("ms-settings:storagesense#cleanup", "Cleanup recommendations", SystemSection + " › Storage", "temporary files large unused"),
        ("ms-settings:disksandvolumes#disks", "Disks & volumes", SystemSection + " › Storage", "partition format drive letter"),

        ("ms-settings:multitasking#snap", "Snap windows", SystemSection + " › Multitasking", "layouts tile arrange"),
        ("ms-settings:multitasking#alt-tab", "Show tabs from apps when snapping or pressing Alt+Tab", SystemSection + " › Multitasking", "edge browser"),
        ("ms-settings:multitasking#shake", "Title bar window shake", SystemSection + " › Multitasking", "aero minimize"),
        ("ms-settings:multitasking#desktops", "Desktops", SystemSection + " › Multitasking", "virtual desktops task view"),

        ("ms-settings:clipboard#history", "Clipboard history", SystemSection + " › Clipboard", "win+v paste"),
        ("ms-settings:clipboard#sync", "Clipboard history across your devices", SystemSection + " › Clipboard", "sync share"),
        ("ms-settings:clipboard#clear", "Clear clipboard data", SystemSection + " › Clipboard", "erase delete"),

        ("ms-settings:crossdevice#nearby", "Nearby sharing", SystemSection, "share files bluetooth wifi airdrop"),
        ("ms-settings:activation#key", "Activation", SystemSection, "product key license"),
        ("ms-settings:about#rename", "Rename this PC", SystemSection + " › About", "computer name hostname"),
        ("ms-settings:about#specs", "Device specifications", SystemSection + " › About", "processor ram memory cpu"),
        ("ms-settings:recovery#reset", "Reset this PC", SystemSection + " › Recovery", "reinstall windows factory"),
        ("ms-settings:recovery#advanced-startup", "Advanced startup", SystemSection + " › Recovery", "boot uefi bios safe mode restart"),

        ("ms-settings:developers#mode", "Developer Mode", SystemSection + " › For developers", "sideload"),
        ("ms-settings:developers#end-task", "End Task", SystemSection + " › For developers", "taskbar kill right-click"),
        ("ms-settings:developers#sudo", "Enable sudo", SystemSection + " › For developers", "elevate administrator"),
        ("ms-settings:developers#extensions", "Show file extensions", SystemSection + " › For developers › File Explorer", "explorer"),
        ("ms-settings:developers#hidden", "Show hidden and system files", SystemSection + " › For developers › File Explorer", "explorer"),
        ("ms-settings:developers#full-path", "Show full path in title bar", SystemSection + " › For developers › File Explorer", "explorer"),

        ("ms-settings:printers#default", "Let Windows manage my default printer", Devices + " › Printers & scanners", "print"),
        ("ms-settings:mousetouchpad#button", "Primary mouse button", Devices + " › Mouse", "left right handed swap"),
        ("ms-settings:mousetouchpad#speed", "Mouse pointer speed", Devices + " › Mouse", "cursor sensitivity"),
        ("ms-settings:mousetouchpad#precision", "Enhance pointer precision", Devices + " › Mouse", "acceleration"),
        ("ms-settings:mousetouchpad#wheel", "Roll the mouse wheel to scroll", Devices + " › Mouse", "lines page"),
        ("ms-settings:mousetouchpad#inactive", "Scroll inactive windows when hovering over them", Devices + " › Mouse", "wheel"),
        ("ms-settings:mousetouchpad#direction", "Scrolling direction", Devices + " › Mouse", "natural reverse wheel"),
        ("ms-settings:devices-touchpad#toggle", "Leave touchpad on when a mouse is connected", Devices + " › Touchpad", "disable trackpad"),
        ("ms-settings:devices-touchpad#taps", "Tap with a single finger to single-click", Devices + " › Touchpad", "trackpad taps"),
        ("ms-settings:devices-touchpad#scroll", "Drag two fingers to scroll", Devices + " › Touchpad", "trackpad direction natural"),
        ("ms-settings:devices-touchpad#gestures", "Three-finger gestures", Devices + " › Touchpad", "trackpad swipe four-finger"),
        ("ms-settings:autoplay#toggle", "Use AutoPlay for all media and devices", Devices + " › AutoPlay", "usb"),

        ("ms-settings:network-wifi#random", "Random hardware addresses", Network + " › Wi-Fi", "mac address privacy"),
        ("ms-settings:network-wifisettings#known", "Manage known networks", Network + " › Wi-Fi", "forget saved wifi password"),
        ("ms-settings:network-advancedsettings#advanced", "Advanced network settings", Network, "adapters dns ip sharing"),
        ("ms-settings:network-advancedsettings#reset", "Network reset", Network + " › Advanced network settings", "reinstall adapters"),
        ("ms-settings:network-proxy#manual", "Use a proxy server", Network + " › Proxy", "manual setup address port"),
        ("ms-settings:network-proxy#auto", "Automatically detect settings", Network + " › Proxy", "wpad script"),

        ("ms-settings:personalization-background#picture", "Personalize your background", Personalization + " › Background", "wallpaper slideshow solid spotlight"),
        ("ms-settings:personalization-background#fit", "Choose a fit for your desktop image", Personalization + " › Background", "wallpaper fill stretch tile center span"),
        ("ms-settings:colors#mode", "Choose your mode", Personalization + " › Colors", "dark light theme"),
        ("ms-settings:colors#transparency", "Transparency effects", Personalization + " › Colors", "acrylic mica translucent"),
        ("ms-settings:colors#accent", "Accent color", Personalization + " › Colors", "highlight"),
        ("ms-settings:colors#accent-taskbar", "Show accent color on Start and taskbar", Personalization + " › Colors", string.Empty),
        ("ms-settings:colors#accent-titlebars", "Show accent color on title bars and window borders", Personalization + " › Colors", string.Empty),
        ("ms-settings:themes#icons", "Desktop icon settings", Personalization + " › Themes", "recycle bin this pc"),
        ("ms-settings:themes#cursor", "Mouse cursor", Personalization + " › Themes", "pointer scheme"),
        ("ms-settings:lockscreen#picture", "Personalize your lock screen", Personalization + " › Lock screen", "spotlight slideshow"),
        ("ms-settings:lockscreen#status", "Lock screen status", Personalization + " › Lock screen", "weather calendar widgets"),
        ("ms-settings:lockscreen#signin", "Show the lock screen background picture on the sign-in screen", Personalization + " › Lock screen", "login"),
        ("ms-settings:lockscreen#saver", "Screen saver", Personalization + " › Lock screen", "screensaver"),
        ("ms-settings:personalization-textinput#keyboard", "Touch keyboard", Personalization + " › Text input", "on-screen theme size"),
        ("ms-settings:personalization-start#layout", "Start layout", Personalization + " › Start", "more pins recommendations"),
        ("ms-settings:personalization-start#recent", "Show recently added apps", Personalization + " › Start", "start menu"),
        ("ms-settings:personalization-start#most-used", "Show most used apps", Personalization + " › Start", "start menu"),
        ("ms-settings:taskbar#alignment", "Taskbar alignment", Personalization + " › Taskbar", "left center start button"),
        ("ms-settings:taskbar#hide", "Automatically hide the taskbar", Personalization + " › Taskbar", "autohide"),
        ("ms-settings:taskbar#task-view", "Task view", Personalization + " › Taskbar", "button taskbar"),
        ("ms-settings:taskbar#widgets", "Widgets", Personalization + " › Taskbar", "weather news button taskbar"),
        ("ms-settings:taskbar#tray", "Other system tray icons", Personalization + " › Taskbar", "hidden icon menu notification area"),
        ("ms-settings:taskbar#badges", "Show badges on taskbar apps", Personalization + " › Taskbar", "unread"),
        ("ms-settings:taskbar#combine", "Combine taskbar buttons and hide labels", Personalization + " › Taskbar", "ungroup never"),
        ("ms-settings:taskbar#seconds", "Show seconds in system tray clock", Personalization + " › Taskbar", "time"),
        ("ms-settings:taskbar#all-displays", "Show my taskbar on all displays", Personalization + " › Taskbar", "monitors"),
        ("ms-settings:taskbar#corner", "Select the far corner of the taskbar to show the desktop", Personalization + " › Taskbar", "peek"),

        ("ms-settings:defaultapps#type", "Set a default for a file type or link type", Apps + " › Default apps", "extension protocol association"),
        ("ms-settings:appsfeatures#aliases", "App execution aliases", Apps + " › Advanced app settings", "command line"),
        ("ms-settings:appsfeatures#source", "Choose where to get apps", Apps + " › Advanced app settings", "store anywhere install"),

        ("ms-settings:signinoptions#face", "Facial recognition (Windows Hello)", Accounts + " › Sign-in options", "camera"),
        ("ms-settings:signinoptions#fingerprint", "Fingerprint recognition (Windows Hello)", Accounts + " › Sign-in options", "biometric"),
        ("ms-settings:signinoptions#pin", "PIN (Windows Hello)", Accounts + " › Sign-in options", "change remove"),
        ("ms-settings:signinoptions#key", "Security key", Accounts + " › Sign-in options", "fido yubikey usb"),
        ("ms-settings:signinoptions#dynamic-lock", "Dynamic lock", Accounts + " › Sign-in options", "phone away automatically"),
        ("ms-settings:signinoptions#require", "If you've been away, when should Windows require you to sign in again?", Accounts + " › Sign-in options", "wake sleep password"),
        ("ms-settings:signinoptions#restart-apps", "Automatically save my restartable apps and restart them when I sign back in", Accounts + " › Sign-in options", "reopen"),
        ("ms-settings:savedpasskeys#passkeys", "Passkeys", Accounts, "saved webauthn"),

        ("ms-settings:dateandtime#auto", "Set time automatically", Time + " › Date & time", "clock sync"),
        ("ms-settings:dateandtime#zone", "Time zone", Time + " › Date & time", "utc timezone"),
        ("ms-settings:dateandtime#zone-auto", "Set time zone automatically", Time + " › Date & time", "timezone"),
        ("ms-settings:dateandtime#dst", "Adjust for daylight saving time automatically", Time + " › Date & time", "summer"),
        ("ms-settings:dateandtime#sync", "Sync now", Time + " › Date & time", "time server ntp clock"),
        ("ms-settings:dateandtime#tray", "Show time and date in the System tray", Time + " › Date & time", "clock taskbar"),
        ("ms-settings:regionlanguage#display", "Windows display language", Time + " › Language & region", "ui"),
        ("ms-settings:regionlanguage#preferred", "Preferred languages", Time + " › Language & region", "add language pack keyboard"),
        ("ms-settings:regionlanguage#country", "Country or region", Time + " › Language & region", "location"),
        ("ms-settings:regionlanguage#format", "Regional format", Time + " › Language & region", "date number currency first day week"),
        ("ms-settings:typing#autocorrect", "Autocorrect misspelled words", Time + " › Typing", "spelling"),
        ("ms-settings:typing#highlight", "Highlight misspelled words", Time + " › Typing", "spelling spellcheck"),
        ("ms-settings:typing#suggestions", "Show text suggestions when typing on the physical keyboard", Time + " › Typing", "predictions autocomplete"),
        ("ms-settings:typing#multilingual", "Multilingual text suggestions", Time + " › Typing", "languages"),
        ("ms-settings:typing#advanced", "Advanced keyboard settings", Time + " › Typing", "input method language bar hot keys switch layout"),

        ("ms-settings:gaming-gamebar#controller", "Allow your controller to open Game Bar", Gaming + " › Game Bar", "xbox button"),
        ("ms-settings:gaming-gamedvr#record", "Record what happened", Gaming + " › Captures", "background recording clip"),
        ("ms-settings:gaming-gamedvr#location", "Captures location", Gaming + " › Captures", "folder screenshots videos"),

        ("ms-settings:easeofaccess-visualeffects#scrollbars", "Always show scrollbars", Accessibility + " › Visual effects", string.Empty),
        ("ms-settings:easeofaccess-visualeffects#animation", "Animation effects", Accessibility + " › Visual effects", "motion reduce"),
        ("ms-settings:easeofaccess-visualeffects#dismiss", "Dismiss notifications after this amount of time", Accessibility + " › Visual effects", "duration"),
        ("ms-settings:easeofaccess-cursor#indicator", "Text cursor indicator", Accessibility + " › Text cursor", "caret color"),
        ("ms-settings:easeofaccess-cursor#thickness", "Text cursor thickness", Accessibility + " › Text cursor", "caret width"),
        ("ms-settings:easeofaccess-colorfilter#filters", "Color filters", Accessibility, "grayscale inverted color blind deuteranopia"),
        ("ms-settings:easeofaccess-audio#flash", "Flash my screen during audio notifications", Accessibility + " › Audio", "visual alerts"),
        ("ms-settings:easeofaccess-speechrecognition#voice-access", "Voice access", Accessibility + " › Speech", "control speech dictation"),
        ("ms-settings:easeofaccess-speechrecognition#voice-typing", "Voice typing", Accessibility + " › Speech", "dictation win+h"),
        ("ms-settings:easeofaccess-mouse#keys", "Mouse keys", Accessibility + " › Mouse", "numeric keypad numpad pointer"),
        ("ms-settings:easeofaccess-keyboard#print-screen", "Use the Print screen key to open screen capture", Accessibility + " › Keyboard", "prtsc prtscn printscreen snipping screenshot snip"),
        ("ms-settings:easeofaccess-keyboard#sticky", "Sticky keys", Accessibility + " › Keyboard", "shift modifier"),
        ("ms-settings:easeofaccess-keyboard#filter", "Filter keys", Accessibility + " › Keyboard", "repeat bounce slow"),
        ("ms-settings:easeofaccess-keyboard#toggle", "Toggle keys", Accessibility + " › Keyboard", "caps num scroll lock sound"),
        ("ms-settings:easeofaccess-keyboard#on-screen", "On-screen keyboard", Accessibility + " › Keyboard", "osk virtual"),
        ("ms-settings:easeofaccess-keyboard#underline", "Underline access keys", Accessibility + " › Keyboard", "shortcuts alt"),

        ("ms-settings:privacy-general#ads", "Let apps show me personalized ads by using my advertising ID", Privacy + " › General", "tracking"),
        ("ms-settings:privacy-feedback#diagnostic", "Send optional diagnostic data", Privacy + " › Diagnostics & feedback", "telemetry"),
        ("ms-settings:privacy-activityhistory#history", "Activity history", Privacy, "timeline clear"),
        ("ms-settings:search-permissions#safesearch", "SafeSearch", Privacy + " › Search permissions", "web results filter"),
        ("ms-settings:search-permissions#history", "Search history on this device", Privacy + " › Search permissions", "clear"),
        ("ms-settings:cortana-windowssearch#files", "Find my files", Privacy + " › Searching Windows", "indexing classic enhanced indexer"),
        ("ms-settings:cortana-windowssearch#exclude", "Exclude folders from enhanced search", Privacy + " › Searching Windows", "indexing"),
        ("ms-settings:deviceencryption#encryption", "Device encryption", Privacy, "bitlocker encrypt drive"),

        ("ms-settings:windowsupdate#latest", "Get the latest updates as soon as they're available", Update, "preview"),
        ("ms-settings:windowsupdate#pause", "Pause updates", Update, "delay postpone weeks"),
        ("ms-settings:windowsupdate-optionalupdates#optional", "Optional updates", Update + " › Advanced options", "drivers"),
        ("ms-settings:windowsupdate-options#other-products", "Receive updates for other Microsoft products", Update + " › Advanced options", "office"),
        ("ms-settings:windowsupdate-options#metered", "Download updates over metered connections", Update + " › Advanced options", "data"),
        ("ms-settings:windowsupdate-options#restart", "Notify me when a restart is required to finish updating", Update + " › Advanced options", "reboot"),
        ("ms-settings:windowsupdate-activehours#hours", "Active hours", Update + " › Advanced options", "restart schedule"),
        ("ms-settings:delivery-optimization#p2p", "Delivery Optimization", Update + " › Advanced options", "downloads from other pcs bandwidth"),
        ("ms-settings:windowsupdate-history#uninstall", "Uninstall updates", Update + " › Update history", "remove rollback kb"),
    ];

    private static readonly (string, string, string, string)[] All = [.. Pages, .. Settings];

    protected override string Scheme => "ms-settings";

    protected override IReadOnlyList<(string Uri, string Title, string Location, string Keywords)> Table => All;
}
