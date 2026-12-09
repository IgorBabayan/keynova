namespace Keynova.Application.Settings;

public enum ThemeMode
{
    System,
    Dark,
    Light,
}

public enum LauncherPosition
{
    TopCenter,
    ScreenCenter,
}

/// <summary>
/// Versioned user settings, persisted as JSON. Treat instances as immutable and change them with <c>with</c>
/// expressions; setters exist only so missing JSON values keep their defaults during deserialization.
/// </summary>
public sealed record KeynovaSettings
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public GeneralSettings General { get; set; } = new();

    public AppearanceSettings Appearance { get; set; } = new();

    public ShortcutSettings Shortcuts { get; set; } = new();

    /// <summary>Search item identifiers in the user's order.</summary>
    public IReadOnlyList<string> Favorites { get; set; } = [];

    /// <summary>Extra directories scanned for applications in addition to the platform defaults.</summary>
    public IReadOnlyList<string> AdditionalApplicationDirectories { get; set; } = [];

    /// <summary>Clamps out-of-range values and fills missing sections, e.g. after hand-editing.</summary>
    public KeynovaSettings Normalize() => this with
    {
        SchemaVersion = CurrentSchemaVersion,
        General = General ?? new GeneralSettings(),
        Appearance = (Appearance ?? new AppearanceSettings()).Normalize(),
        Shortcuts = Shortcuts ?? new ShortcutSettings(),
        Favorites = (Favorites ?? []).Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.Ordinal).ToArray(),
        AdditionalApplicationDirectories = (AdditionalApplicationDirectories ?? []).Where(d => !string.IsNullOrWhiteSpace(d)).ToArray(),
    };
}

public sealed record GeneralSettings
{
    public bool StartHidden { get; set; }

    /// <summary>Tray icon (Windows, Linux StatusNotifier) or menu bar item (macOS).</summary>
    public bool ShowTrayIcon { get; set; } = true;

    public bool HideOnFocusLoss { get; set; } = true;

    public bool HideAfterExecute { get; set; } = true;

    public bool ClearSearchOnOpen { get; set; } = true;
}

public sealed record AppearanceSettings
{
    public const double MinWidth = 560;
    public const double MaxWidth = 1400;
    public const double MinHeight = 320;
    public const double MaxHeight = 1000;

    public ThemeMode Theme { get; set; } = ThemeMode.System;

    public double WindowWidth { get; set; } = 760;

    public double MaxWindowHeight { get; set; } = 520;

    public LauncherPosition Position { get; set; } = LauncherPosition.TopCenter;

    /// <summary>Distance from the top of the work area for <see cref="LauncherPosition.TopCenter"/>, as a fraction of its height.</summary>
    public double VerticalOffset { get; set; } = 0.18;

    public bool AlwaysOnTop { get; set; } = true;

    public bool EnableAnimations { get; set; } = true;

    /// <summary>Native backdrop blur where the platform supports it; an opaque background is used otherwise.</summary>
    public bool EnableBlur { get; set; }

    public double Opacity { get; set; } = 1.0;

    public AppearanceSettings Normalize() => this with
    {
        WindowWidth = Clamp(WindowWidth, MinWidth, MaxWidth, 760),
        MaxWindowHeight = Clamp(MaxWindowHeight, MinHeight, MaxHeight, 520),
        VerticalOffset = Clamp(VerticalOffset, 0, 0.6, 0.18),
        Opacity = Clamp(Opacity, 0.6, 1.0, 1.0),
    };

    private static double Clamp(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}

public sealed record ShortcutSettings
{
    public const string DefaultLauncherShortcut = "Alt+Space";

    /// <summary>Opens and hides the launcher. Alt is Option on macOS.</summary>
    public string LauncherShortcut { get; set; } = DefaultLauncherShortcut;

    public bool LauncherShortcutEnabled { get; set; } = true;
}
