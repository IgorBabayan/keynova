using Keynova.Application.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using Keynova.Platform.Abstractions;

namespace Keynova.Presentation.ViewModels.Settings;

public enum SettingsSection
{
    General,
    Appearance,
    Shortcuts,
    Applications,
    Extensions,
    Advanced,
    About,
}

public sealed record SettingsNavItem(SettingsSection Section, string Title, string IconKey)
{
    /// <summary>What a screen reader reads for the item (automation uses the content's text).</summary>
    public override string ToString() => Title;
}

/// <summary>An option in a dropdown or segmented control: a label with an icon.</summary>
public interface IChoice
{
    string Label { get; }

    string IconKey { get; }
}

/// <summary>A value with its user-facing label and icon, for dropdowns and segmented controls.</summary>
public sealed record Choice<T>(T Value, string Label, string IconKey = "dot") : IChoice
{
    public override string ToString() => Label;
}

/// <summary>An accent colour swatch; <see cref="Brush"/> shows the shade for the current theme.</summary>
public sealed record AccentSwatch(AccentColor Value, string Name, Avalonia.Media.IBrush Brush, bool IsSystem)
{
    // Swatches are rebuilt when the theme changes; the same colour choice must still match the selection.
    public bool Equals(AccentSwatch? other) => other is not null && other.Value == Value;

    public override int GetHashCode() => Value.GetHashCode();

    public override string ToString() => Name;
}

public sealed record FavoriteRow(string Id, string Title);

public sealed record AliasRow(string ItemId, string Title, string Alias);

/// <summary>A built-in command or inline result provider that can be turned off.</summary>
public sealed partial class CommandRow(string id, string title, string iconKey, string? detail = null, bool isAvailable = true) : ObservableObject
{
    public string Id { get; } = id;

    public string Title { get; } = title;

    public string IconKey { get; } = iconKey;

    /// <summary>The command line for commands, a short description for inline providers, or why it is unavailable.</summary>
    public string CommandLine { get; } = detail ?? $"keynova --command {id}";

    public bool IsAvailable { get; } = isAvailable;

    [ObservableProperty]
    public partial bool Enabled { get; set; }
}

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

public sealed record ApplicationChoice(string Id, string Name) : IChoice
{
    public string Label => Name;

    public string IconKey => "app";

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
