using CommunityToolkit.Mvvm.ComponentModel;
using Keynova.Platform.Abstractions;

namespace Keynova.Presentation.ViewModels.Settings;

public enum SettingsSection
{
    General,
    Appearance,
    Shortcuts,
    Applications,
    Advanced,
    About,
}

public sealed record SettingsNavItem(SettingsSection Section, string Title, string IconKey);

/// <summary>A value with its user-facing label, for combo boxes.</summary>
public sealed record Choice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record FavoriteRow(string Id, string Title);

public sealed record CapabilityRow(string Name, string Status, string? Detail, bool IsAvailable);

public sealed record ShortcutDiagnosticRow(string Name, string Shortcut, string Status, bool IsRegistered);

/// <summary>A per-application shortcut with its launch options.</summary>
public sealed partial class ApplicationShortcutRow : ObservableObject
{
    public ApplicationShortcutRow(string applicationId, string name, ShortcutEditorViewModel editor)
    {
        ApplicationId = applicationId;
        Name = name;
        Editor = editor;
        Status = string.Empty;
    }

    public string ApplicationId { get; }

    public string Name { get; }

    public ShortcutEditorViewModel Editor { get; }

    /// <summary>False until a shortcut has been recorded for a newly added row.</summary>
    [ObservableProperty]
    public partial bool IsSaved { get; set; }

    [ObservableProperty]
    public partial bool Enabled { get; set; }

    [ObservableProperty]
    public partial bool ActivateExisting { get; set; }

    [ObservableProperty]
    public partial bool RunAsAdministrator { get; set; }

    [ObservableProperty]
    public partial string? Arguments { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial string Status { get; set; }

    [ObservableProperty]
    public partial bool IsRegistered { get; set; }

    public bool HasProblem => IsSaved && Enabled && !IsRegistered;
}

public sealed record ApplicationChoice(string Id, string Name)
{
    public override string ToString() => Name;
}

public static class CapabilityLabels
{
    public static string For(CapabilityStatus status) => status switch
    {
        CapabilityStatus.Available => "Available",
        CapabilityStatus.Limited => "Limited",
        CapabilityStatus.NotImplemented => "Not implemented yet",
        _ => "Unavailable",
    };
}
