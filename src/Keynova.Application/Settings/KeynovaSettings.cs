namespace Keynova.Application.Settings;

public enum ThemeMode
{
    System,
    Dark,
    Light,

    /// <summary>Solid colours, strong borders and a thick selection outline (also used when the system asks for it).</summary>
    HighContrast,
}

/// <summary>What "Open Application" does when the application is already running.</summary>
public enum ActivationMode
{
    /// <summary>Bring the running window to the front; start the app only when it is not running.</summary>
    ActivateExisting,
    /// <summary>Always start a new instance.</summary>
    LaunchNew,
}

public enum LauncherPosition
{
    TopCenter,
    ScreenCenter,
}

/// <summary>Which monitor the launcher opens on.</summary>
public enum LauncherMonitor
{
    /// <summary>The monitor with the mouse cursor.</summary>
    Cursor,

    /// <summary>The monitor of the window that was in front.</summary>
    ActiveWindow,

    Primary,
}

public enum AccentColor
{
    Indigo,
    Blue,
    Teal,
    Green,
    Amber,
    Orange,
    Pink,
    Purple,

    /// <summary>The operating system's accent colour.</summary>
    System,
}

/// <summary>Scales text and icons in the launcher.</summary>
public enum InterfaceSize
{
    Small,
    Default,
    Large,
    Larger,
}

public enum ResultDensity
{
    Comfortable,
    Compact,
}

public enum LoggingLevel
{
    /// <summary>Warnings and errors only.</summary>
    Warnings,

    /// <summary>Also what Keynova does (startup, indexing, settings).</summary>
    Normal,

    /// <summary>Everything, for troubleshooting.</summary>
    Detailed,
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

    /// <summary>Identifiers of commands the user turned off; they are hidden from search and the command line.</summary>
    public IReadOnlyList<string> DisabledCommands { get; set; } = [];

    /// <summary>Extra directories scanned for applications in addition to the platform defaults.</summary>
    public IReadOnlyList<string> AdditionalApplicationDirectories { get; set; } = [];

    public WebSearchSettings WebSearch { get; set; } = new();

    public IReadOnlyList<QuickLink> QuickLinks { get; set; } = [];

    /// <summary>"!g:text" style shortcuts; a settings file without them gets <see cref="Settings.SearchShortcuts.Defaults"/>.</summary>
    public IReadOnlyList<SearchShortcut> SearchShortcuts { get; set; } = Settings.SearchShortcuts.Defaults;

    /// <summary>Saved text pasted from the launcher.</summary>
    public IReadOnlyList<Snippet> Snippets { get; set; } = [];

    public FileSearchSettings FileSearch { get; set; } = new();

    public ClipboardHistorySettings ClipboardHistory { get; set; } = new();

    public DiagnosticsSettings Diagnostics { get; set; } = new();

    public UpdateSettings Updates { get; set; } = new();

    public ExtensionSettings Extensions { get; set; } = new();

    public AiSettings Ai { get; set; } = new();

    /// <summary>Clamps out-of-range values and fills missing sections, e.g. after hand-editing.</summary>
    public KeynovaSettings Normalize() => this with
    {
        WebSearch = (WebSearch ?? new WebSearchSettings()).Normalize(),
        QuickLinks = NormalizeQuickLinks(QuickLinks),
        SearchShortcuts = Settings.SearchShortcuts.Normalize(SearchShortcuts),
        Snippets = Settings.Snippets.Normalize(Snippets),
        FileSearch = (FileSearch ?? new FileSearchSettings()).Normalize(),
        ClipboardHistory = (ClipboardHistory ?? new ClipboardHistorySettings()).Normalize(),
        Diagnostics = (Diagnostics ?? new DiagnosticsSettings()).Normalize(),
        Updates = Updates ?? new UpdateSettings(),
        Extensions = (Extensions ?? new ExtensionSettings()).Normalize(),
        Ai = (Ai ?? new AiSettings()).Normalize(),
        SchemaVersion = CurrentSchemaVersion,
        General = General ?? new GeneralSettings(),
        Appearance = (Appearance ?? new AppearanceSettings()).Normalize(),
        Shortcuts = (Shortcuts ?? new ShortcutSettings()).Normalize(),
        Favorites = (Favorites ?? []).Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.Ordinal).ToArray(),
        AdditionalApplicationDirectories = (AdditionalApplicationDirectories ?? []).Where(d => !string.IsNullOrWhiteSpace(d)).ToArray(),
        DisabledCommands = (DisabledCommands ?? []).Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.Ordinal).ToArray(),
    };

    private static QuickLink[] NormalizeQuickLinks(IReadOnlyList<QuickLink>? links)
    {
        var keywords = new HashSet<string>(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<QuickLink>();
        foreach (var link in links ?? [])
        {
            if (link is null || string.IsNullOrWhiteSpace(link.Name) || LinkTemplates.Validate(link.Url) is not null)
            {
                continue;
            }

            var keyword = QuickLink.NormalizeKeyword(link.Keyword);
            var id = string.IsNullOrWhiteSpace(link.Id) || !ids.Add(link.Id) ? Guid.NewGuid().ToString("n") : link.Id;
            ids.Add(id);
            result.Add(link with
            {
                Id = id,
                Name = link.Name.Trim(),
                Url = link.Url.Trim(),
                Keyword = keyword is not null && keywords.Add(keyword) ? keyword : null,
            });
        }

        return result.ToArray();
    }
}

public sealed record GeneralSettings
{
    public bool StartHidden { get; set; }

    /// <summary>Tray icon (Windows, Linux StatusNotifier) or menu bar item (macOS).</summary>
    public bool ShowTrayIcon { get; set; } = true;

    public bool HideOnFocusLoss { get; set; } = true;

    public bool HideAfterExecute { get; set; } = true;

    public bool ClearSearchOnOpen { get; set; } = true;

    public ActivationMode ActivationMode { get; set; } = ActivationMode.ActivateExisting;

    /// <summary>Remember what is opened (locally) to rank frequent and recent items higher.</summary>
    public bool TrackUsage { get; set; } = true;

    /// <summary>
    /// Windows: the administrator helper is installed, so Win shortcuts also work while an app running as
    /// administrator is in front.
    /// </summary>
    public bool AdminShortcuts { get; set; }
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

    public LauncherMonitor Monitor { get; set; } = LauncherMonitor.Cursor;

    public AccentColor Accent { get; set; } = AccentColor.Indigo;

    public InterfaceSize Size { get; set; } = InterfaceSize.Default;

    public ResultDensity Density { get; set; } = ResultDensity.Comfortable;

    /// <summary>Turn animations off while the system asks for reduced motion.</summary>
    public bool FollowSystemMotion { get; set; } = true;

    public bool ShowInTaskbar { get; set; }

    /// <summary>Colour scheme for the dark theme: an extension theme's identifier, or null for Keynova's own.</summary>
    public string? DarkScheme { get; set; }

    /// <summary>Colour scheme for the light theme: an extension theme's identifier, or null for Keynova's own.</summary>
    public string? LightScheme { get; set; }

    /// <summary>The scale <see cref="Size"/> stands for.</summary>
    public double Scale => Size switch
    {
        InterfaceSize.Small => 0.9,
        InterfaceSize.Large => 1.1,
        InterfaceSize.Larger => 1.25,
        _ => 1.0,
    };

    public AppearanceSettings Normalize() => this with
    {
        Theme = Enum.IsDefined(Theme) ? Theme : ThemeMode.System,
        Position = Enum.IsDefined(Position) ? Position : LauncherPosition.TopCenter,
        Monitor = Enum.IsDefined(Monitor) ? Monitor : LauncherMonitor.Cursor,
        Accent = Enum.IsDefined(Accent) ? Accent : AccentColor.Indigo,
        Size = Enum.IsDefined(Size) ? Size : InterfaceSize.Default,
        Density = Enum.IsDefined(Density) ? Density : ResultDensity.Comfortable,
        WindowWidth = Clamp(WindowWidth, MinWidth, MaxWidth, 760),
        MaxWindowHeight = Clamp(MaxWindowHeight, MinHeight, MaxHeight, 520),
        VerticalOffset = Clamp(VerticalOffset, 0, 0.6, 0.18),
        Opacity = Clamp(Opacity, 0.6, 1.0, 1.0),
        DarkScheme = string.IsNullOrWhiteSpace(DarkScheme) ? null : DarkScheme.Trim(),
        LightScheme = string.IsNullOrWhiteSpace(LightScheme) ? null : LightScheme.Trim(),
    };

    private static double Clamp(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}

public sealed record ShortcutSettings
{
    /// <summary>Win+Space on Windows, Super+Space on Linux, Command+Space on macOS.</summary>
    public const string DefaultLauncherShortcut = "Meta+Space";

    /// <summary>Opens and hides the launcher. Meta is Win on Windows, Super on Linux and Command on macOS.</summary>
    public string LauncherShortcut { get; set; } = DefaultLauncherShortcut;

    public bool LauncherShortcutEnabled { get; set; } = true;

    /// <summary>Global shortcuts that open applications without showing the launcher.</summary>
    public IReadOnlyList<ApplicationShortcut> Applications { get; set; } = [];

    /// <summary>Drops incomplete entries and keeps one shortcut per application (the last one wins).</summary>
    public ShortcutSettings Normalize() => this with
    {
        Applications = (Applications ?? [])
            .Where(a => a is not null && !string.IsNullOrWhiteSpace(a.ApplicationId) && !string.IsNullOrWhiteSpace(a.Shortcut))
            .GroupBy(a => a.ApplicationId, StringComparer.Ordinal)
            .Select(g => g.Last())
            .ToArray(),
    };
}

/// <summary>A global shortcut bound to one application.</summary>
public sealed record ApplicationShortcut
{
    /// <summary><c>AppEntry.Id</c> of the application, as shown by "Copy Application ID".</summary>
    public string ApplicationId { get; set; } = string.Empty;

    /// <summary>Canonical shortcut text such as <c>Ctrl+Alt+R</c>.</summary>
    public string Shortcut { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    /// <summary>Bring an existing window to the front instead of starting another instance.</summary>
    public bool ActivateExisting { get; set; } = true;

    /// <summary>Passed to the executable, separately from its path. Forces a new instance.</summary>
    public string? Arguments { get; set; }

    /// <summary>Start through the elevation prompt (UAC on Windows). Forces a new instance.</summary>
    public bool RunAsAdministrator { get; set; }
}

public sealed record DiagnosticsSettings
{
    public LoggingLevel LogLevel { get; set; } = LoggingLevel.Normal;

    public DiagnosticsSettings Normalize() => Enum.IsDefined(LogLevel) ? this : this with { LogLevel = LoggingLevel.Normal };
}

public sealed record UpdateSettings
{
    /// <summary>Off by default: Keynova makes no network requests unless asked to.</summary>
    public bool CheckAutomatically { get; set; }
}

/// <summary>Installed extensions: which are turned off, and what the user approved for those that run code.</summary>
public sealed record ExtensionSettings
{
    /// <summary>Extension identifiers turned off in Settings → Extensions.</summary>
    public IReadOnlyList<string> Disabled { get; set; } = [];

    /// <summary>
    /// Extension identifier → the approval fingerprint (version and permissions) the user allowed. A code extension
    /// runs only while its manifest still matches, so an update that asks for more must be approved again.
    /// </summary>
    public IReadOnlyDictionary<string, string> Approvals { get; set; } = new Dictionary<string, string>();

    public ExtensionSettings Normalize() => this with
    {
        Disabled = (Disabled ?? []).Where(d => !string.IsNullOrWhiteSpace(d)).Distinct(StringComparer.Ordinal).ToArray(),
        Approvals = (Approvals ?? new Dictionary<string, string>())
            .Where(p => !string.IsNullOrWhiteSpace(p.Key) && !string.IsNullOrEmpty(p.Value))
            .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal),
    };
}

/// <summary>
/// A colour scheme from an extension: token name (WindowBackground, PrimaryText, Accent…) to colour. Tokens it leaves
/// out keep Keynova's own value for the scheme's base theme.
/// </summary>
public sealed record ColorScheme(string Id, string Name, bool IsDark, IReadOnlyDictionary<string, uint> Colors, string ExtensionName);

/// <summary>Colour schemes contributed by enabled extensions.</summary>
public interface IColorSchemeProvider
{
    event EventHandler? Changed;

    IReadOnlyList<ColorScheme> Schemes { get; }
}
