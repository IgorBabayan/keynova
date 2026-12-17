namespace Keynova.Platform.Linux;

/// <summary>
/// Settings found on the panels of the desktop's settings app, named as the app shows them (in English: the
/// panels' own names and keywords come translated from their .desktop files, these don't). A setting is only
/// offered when its panel was found, and opens that panel: the apps have no address for one setting.
/// Kept apart from <see cref="LinuxSystemSettings"/> so the tables are built on the scanning thread, on first use.
/// </summary>
internal static class LinuxPanelSettings
{
    /// <summary>One setting: (name that tells it apart on its panel, title, space-separated keywords).</summary>
    internal readonly record struct Row(string Name, string Title, string Keywords);

    /// <summary>GNOME Settings and Budgie Control Center, by the panel in gnome-PANEL-panel.desktop.</summary>
    internal static readonly Dictionary<string, Row[]> Gnome = new(StringComparer.Ordinal)
    {
        ["background"] =
        [
            new("style", "Dark Style", "dark light mode theme appearance"),
            new("accent", "Accent Color", "highlight"),
        ],
        ["display"] =
        [
            new("resolution", "Resolution", "screen 1080p 1440p 4k"),
            new("refresh-rate", "Refresh Rate", "hz hertz 60 120 144 variable"),
            new("scale", "Scale", "dpi zoom fractional hidpi"),
            new("orientation", "Orientation", "rotate landscape portrait"),
            new("night-light", "Night Light", "blue warm color temperature"),
            new("primary", "Primary Display", "main monitor"),
            new("mode", "Join Displays", "mirror extend multiple monitors"),
        ],
        ["keyboard"] =
        [
            new("input-sources", "Input Sources", "layout language switch"),
            new("alternate", "Alternate Characters Key", "altgr level3"),
            new("compose", "Compose Key", "accents special characters"),
            new("shortcuts", "View and Customize Shortcuts", "hotkeys keybindings keyboard shortcut"),
            new("screenshot-ui", "Take a screenshot interactively", "print prtsc prtscn printscreen screen capture snip"),
            new("screenshot", "Take a screenshot", "print prtsc printscreen screen capture"),
            new("screenshot-window", "Take a screenshot of a window", "print prtsc printscreen capture"),
            new("screencast", "Record a screencast interactively", "screen recording video print"),
        ],
        ["mouse"] =
        [
            new("primary", "Primary Button", "left right handed swap"),
            new("speed", "Pointer Speed", "mouse cursor sensitivity"),
            new("acceleration", "Mouse Acceleration", "pointer precision"),
            new("direction", "Scroll Direction", "natural traditional reverse"),
            new("tap", "Tap to Click", "touchpad trackpad"),
            new("typing", "Disable Touchpad While Typing", "trackpad palm"),
            new("method", "Scroll Method", "two finger edge touchpad"),
        ],
        ["multitasking"] =
        [
            new("hot-corner", "Hot Corner", "activities overview"),
            new("edges", "Active Screen Edges", "tile snap drag windows"),
            new("workspaces", "Dynamic Workspaces", "fixed number virtual desktops"),
            new("displays", "Workspaces on all displays", "monitors primary"),
            new("switching", "App Switching", "alt tab current workspace"),
        ],
        ["network"] =
        [
            new("vpn", "VPN", "private network wireguard openvpn"),
            new("proxy", "Proxy", "network proxy pac"),
        ],
        ["wifi"] =
        [
            new("airplane", "Airplane Mode", "flight wireless off"),
            new("hotspot", "Turn On Wi-Fi Hotspot", "tethering share connection"),
            new("saved", "Saved Networks", "known forget password"),
        ],
        ["notifications"] =
        [
            new("dnd", "Do Not Disturb", "silence mute alerts banners"),
            new("lock", "Lock Screen Notifications", "alerts"),
        ],
        ["power"] =
        [
            new("mode", "Power Mode", "performance balanced saver profile"),
            new("blank", "Screen Blank", "turn off display idle timeout"),
            new("suspend", "Automatic Suspend", "sleep idle"),
            new("button", "Power Button Behavior", "shut down suspend"),
            new("percentage", "Show Battery Percentage", "top bar"),
            new("dim", "Dim Screen", "brightness idle"),
            new("brightness", "Automatic Screen Brightness", "ambient light sensor"),
        ],
        ["privacy"] =
        [
            new("lock", "Automatic Screen Lock", "password idle"),
            new("lock-delay", "Automatic Screen Lock Delay", "password after blank"),
            new("location", "Location Services", "gps"),
            new("history", "File History", "recent files"),
            new("trash", "Automatically Delete Trash Content", "empty bin"),
            new("temporary", "Automatically Delete Temporary Files", "cleanup"),
            new("thunderbolt", "Thunderbolt", "usb4 devices authorize"),
            new("reporting", "Automatic Problem Reporting", "crash diagnostics"),
        ],
        ["lock"] =
        [
            new("lock", "Automatic Screen Lock", "password idle"),
            new("lock-delay", "Automatic Screen Lock Delay", "password after blank"),
            new("suspend", "Lock Screen on Suspend", "sleep password"),
        ],
        ["usage"] =
        [
            new("history", "File History", "recent files"),
            new("trash", "Automatically Delete Trash Content", "empty bin"),
            new("temporary", "Automatically Delete Temporary Files", "cleanup"),
        ],
        ["location"] = [new("location", "Location Services", "gps")],
        ["diagnostics"] = [new("reporting", "Automatic Problem Reporting", "crash")],
        ["search"] =
        [
            new("apps", "App Search", "overview results providers"),
            new("locations", "Search Locations", "folders files indexing"),
        ],
        ["sharing"] =
        [
            new("files", "File Sharing", "webdav public folder"),
            new("media", "Media Sharing", "dlna music photos videos"),
            new("remote-desktop", "Remote Desktop", "rdp vnc screen sharing"),
            new("remote-login", "Remote Login", "ssh secure shell"),
        ],
        ["system"] =
        [
            new("region", "Region & Language", "locale formats"),
            new("datetime", "Date & Time", "clock time zone"),
            new("auto-time", "Automatic Date & Time", "clock sync ntp"),
            new("auto-zone", "Automatic Time Zone", "timezone"),
            new("format", "Time Format", "24-hour am pm clock"),
            new("users", "Users", "accounts add user password"),
            new("auto-login", "Automatic Login", "autologin password"),
            new("remote-desktop", "Remote Desktop", "rdp screen sharing"),
            new("ssh", "Secure Shell", "ssh remote login"),
            new("about", "About", "system details version hardware"),
            new("device-name", "Device Name", "hostname rename computer"),
        ],
        ["datetime"] =
        [
            new("auto-time", "Automatic Date & Time", "clock sync ntp"),
            new("auto-zone", "Automatic Time Zone", "timezone"),
            new("format", "Time Format", "24-hour am pm clock"),
        ],
        ["region"] =
        [
            new("language", "Language", "locale display"),
            new("formats", "Formats", "dates numbers currency units"),
        ],
        ["users"] =
        [
            new("auto-login", "Automatic Login", "autologin password"),
            new("fingerprint", "Fingerprint Login", "biometric"),
        ],
        ["user-accounts"] =
        [
            new("auto-login", "Automatic Login", "autologin password"),
            new("fingerprint", "Fingerprint Login", "biometric"),
        ],
        ["info-overview"] = [new("device-name", "Device Name", "hostname rename computer")],
        ["about"] = [new("device-name", "Device Name", "hostname rename computer")],
        ["sound"] =
        [
            new("output", "Output Device", "speakers headphones"),
            new("input", "Input Device", "microphone mic"),
            new("levels", "Volume Levels", "per app mixer"),
            new("alert", "Alert Sound", "bell system sounds"),
        ],
        ["universal-access"] =
        [
            new("contrast", "High Contrast", "seeing"),
            new("animation", "Reduce Animation", "motion effects"),
            new("large-text", "Large Text", "font size bigger"),
            new("cursor", "Cursor Size", "pointer bigger"),
            new("reader", "Screen Reader", "orca speech"),
            new("zoom", "Zoom", "magnifier magnify"),
            new("visual-alerts", "Visual Alerts", "flash bell"),
            new("screen-keyboard", "Screen Keyboard", "on-screen osk virtual"),
            new("repeat", "Repeat Keys", "key repeat delay speed"),
            new("blink", "Cursor Blinking", "text caret"),
            new("sticky", "Sticky Keys", "modifier shift"),
            new("slow", "Slow Keys", "delay"),
            new("bounce", "Bounce Keys", "duplicate"),
            new("mouse-keys", "Mouse Keys", "numeric keypad numpad pointer"),
            new("locate", "Locate Pointer", "find cursor ctrl"),
            new("double-click", "Double-Click Delay", "mouse speed"),
            new("overamplification", "Overamplification", "volume louder 100"),
        ],
        ["wellbeing"] =
        [
            new("screen-time", "Screen Time", "usage"),
            new("limit", "Screen Time Limit", "daily"),
            new("eyesight", "Eyesight Reminders", "break 20"),
            new("movement", "Movement Reminders", "break stand"),
        ],
        ["applications"] =
        [
            new("default", "Default Apps", "browser mail open with"),
            new("removable", "Removable Media", "autorun usb"),
        ],
    };

    /// <summary>KDE System Settings, by the module in kcm_MODULE.desktop.</summary>
    internal static readonly Dictionary<string, Row[]> Kde = new(StringComparer.Ordinal)
    {
        ["keys"] =
        [
            new("spectacle", "Launch Spectacle", "print prtsc prtscn printscreen screenshot screen capture"),
            new("spectacle-region", "Capture Rectangular Region", "print prtsc screenshot spectacle snip"),
            new("spectacle-desktop", "Capture Entire Desktop", "print prtsc screenshot spectacle"),
            new("spectacle-window", "Capture Active Window", "print prtsc screenshot spectacle"),
            new("custom", "Add New Shortcut", "custom command application hotkey keybinding"),
        ],
        ["kscreen"] =
        [
            new("resolution", "Resolution", "screen 1080p 1440p 4k"),
            new("refresh-rate", "Refresh rate", "hz hertz 60 120 144"),
            new("scale", "Scale", "dpi zoom fractional hidpi"),
            new("orientation", "Orientation", "rotate landscape portrait"),
            new("primary", "Primary", "main monitor"),
            new("adaptive-sync", "Adaptive sync", "vrr freesync g-sync variable refresh"),
            new("hdr", "Enable HDR", "high dynamic range"),
            new("overscan", "Overscan", "tv borders"),
            new("rgb", "RGB range", "full limited"),
            new("profile", "Color profile", "icc calibration"),
        ],
        ["mouse"] =
        [
            new("speed", "Pointer speed", "cursor sensitivity"),
            new("acceleration", "Enable pointer acceleration", "precision flat profile"),
            new("left-handed", "Left-handed mode", "swap buttons"),
            new("direction", "Invert scroll direction", "natural reverse wheel"),
            new("middle", "Press left and right buttons for middle click", "emulate"),
        ],
        ["touchpad"] =
        [
            new("tap", "Tap-to-click", "trackpad"),
            new("typing", "Disable while typing", "trackpad palm"),
            new("direction", "Invert scroll direction (Natural scrolling)", "trackpad reverse"),
            new("drag", "Tap-and-drag", "trackpad lock"),
            new("right-click", "Right-click", "two fingers corner trackpad"),
        ],
        ["keyboard"] =
        [
            new("layouts", "Layouts", "language switch input"),
            new("model", "Keyboard model", "hardware"),
            new("numlock", "NumLock on startup", "num lock"),
            new("repeat", "Key Repeat", "delay rate hold"),
            new("bindings", "Key Bindings", "caps lock compose xkb options swap"),
        ],
        ["workspace"] =
        [
            new("animation", "Animation speed", "instant slow effects"),
            new("click", "Clicking files or folders", "single double click open select"),
            new("paste", "Middle-click paste", "selection clipboard"),
            new("touch", "Touch Mode", "tablet"),
            new("double-click", "Double-click interval", "mouse speed"),
        ],
        ["kwinoptions"] =
        [
            new("focus", "Window activation policy", "focus follows mouse click"),
            new("titlebar", "Titlebar Actions", "double-click maximize wheel"),
            new("placement", "Window placement", "centered under mouse"),
        ],
        ["kwin_virtualdesktops"] =
        [
            new("wrap", "Navigation wraps around", "virtual desktops switch"),
            new("animation", "Show animation when switching", "virtual desktops slide"),
        ],
        ["kwinscreenedges"] =
        [
            new("maximize", "Maximize: Windows dragged to top edge", "snap"),
            new("tile", "Tile: Windows dragged to left or right edge", "snap quarter half"),
            new("corners", "Screen corners and edges actions", "hot corner overview"),
        ],
        ["kwin_effects"] =
        [
            new("wobbly", "Wobbly Windows", "desktop effects"),
            new("lamp", "Magic Lamp", "minimize animation effects"),
            new("blur", "Blur", "transparency effects"),
            new("overview", "Overview", "effects windows desktops"),
        ],
        ["kwindecoration"] =
        [
            new("buttons", "Titlebar Buttons", "close minimize maximize order"),
            new("border", "Window border size", "frame"),
        ],
        ["screenlocker"] =
        [
            new("auto", "Lock screen automatically", "idle minutes password"),
            new("wake", "Lock after waking from sleep", "suspend password"),
            new("delay", "Delay before password required", "grace"),
        ],
        ["powerdevilprofilesconfig"] =
        [
            new("lid", "When laptop lid closed", "sleep suspend"),
            new("button", "When power button pressed", "shut down sleep"),
            new("inactive", "When inactive", "sleep suspend idle"),
            new("dim", "Dim automatically", "brightness idle"),
            new("screen-off", "Turn off screen", "display idle timeout"),
            new("profile", "Switch to power profile", "performance balanced saver"),
        ],
        ["pulseaudio"] =
        [
            new("output", "Output Devices", "speakers headphones playback"),
            new("input", "Input Devices", "microphone mic recording"),
            new("maximum", "Raise maximum volume", "louder 150 overamplify"),
        ],
        ["notifications"] =
        [
            new("dnd", "Do Not Disturb mode", "silence mute"),
            new("position", "Popup position", "location corner"),
            new("apps", "Application-specific settings", "per app alerts"),
        ],
        ["colors"] = [new("accent", "Accent color", "highlight wallpaper")],
        ["cursortheme"] = [new("size", "Cursor size", "pointer bigger")],
        ["fonts"] =
        [
            new("dpi", "Force font DPI", "scaling size"),
            new("antialiasing", "Anti-Aliasing", "smooth"),
            new("subpixel", "Sub-pixel rendering", "rgb cleartype"),
            new("hinting", "Hinting", "sharp"),
        ],
        ["clock"] =
        [
            new("auto", "Set date and time automatically", "ntp sync clock"),
            new("zone", "Time Zone", "timezone utc"),
        ],
        ["regionandlang"] =
        [
            new("language", "Language", "locale display"),
            new("measurements", "Measurements", "metric imperial units"),
            new("currency", "Currency", "money format"),
        ],
        ["users"] = [new("fingerprint", "Configure Fingerprint Authentication", "biometric login")],
        ["sddm"] = [new("auto-login", "Automatically log in", "autologin password session")],
        ["smserver"] =
        [
            new("confirm", "Ask for confirmation on shutdown or logout", "logout screen"),
            new("restore", "On login, launch apps that were open", "restore session startup"),
        ],
        ["baloofile"] = [new("indexing", "File indexing", "baloo search content")],
        ["recentFiles"] = [new("history", "Remember opened documents", "recent files history")],
        ["componentchooser"] =
        [
            new("browser", "Web browser", "default"),
            new("files", "File manager", "default"),
            new("mail", "Email client", "default"),
            new("terminal", "Terminal emulator", "default konsole"),
        ],
        ["access"] =
        [
            new("reader", "Screen Reader", "orca speech"),
            new("sticky", "Sticky keys", "modifier shift"),
            new("slow", "Slow keys", "delay"),
            new("bounce", "Bounce keys", "duplicate"),
            new("mouse", "Mouse Navigation", "numeric keypad numpad pointer keys"),
            new("bell", "Visual bell", "flash screen alert"),
            new("shake", "Shake Cursor", "locate pointer find"),
            new("colorblind", "Color Blindness Correction", "deuteranopia protanopia tritanopia filter"),
        ],
    };
}
