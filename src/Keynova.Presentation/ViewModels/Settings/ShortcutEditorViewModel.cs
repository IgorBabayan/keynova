using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Keynova.Domain.Input;

namespace Keynova.Presentation.ViewModels.Settings;

/// <summary>
/// One recordable shortcut field. Recording suspends Keynova's global shortcuts (via <see cref="Started"/>
/// and <see cref="Ended"/>) so existing combinations reach the window and can be reported as conflicts.
/// </summary>
public sealed partial class ShortcutEditorViewModel : ObservableObject
{
    private readonly Func<Shortcut, string?> _findConflict;
    private readonly Func<Shortcut, Task<string?>> _save;
    private string? _current;

    /// <param name="current">Canonical text of the saved shortcut, if any.</param>
    /// <param name="findConflict">Describes what already uses a combination, or null when it is free.</param>
    /// <param name="save">Persists a combination; returns an error message, or null on success.</param>
    public ShortcutEditorViewModel(string? current, Func<Shortcut, string?> findConflict, Func<Shortcut, Task<string?>> save)
    {
        _findConflict = findConflict;
        _save = save;
        Keys = [];
        Reset(current);
    }

    public event EventHandler? Started;

    public event EventHandler? Ended;

    [ObservableProperty]
    public partial bool IsRecording { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasKeys))]
    public partial IReadOnlyList<string> Keys { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    public bool HasKeys => Keys.Count > 0;

    public bool HasError => !string.IsNullOrEmpty(Error);

    public string? Current => _current;

    /// <summary>Shows the saved shortcut again, e.g. after the settings changed elsewhere.</summary>
    public void Reset(string? current)
    {
        _current = current;
        if (!IsRecording)
        {
            Keys = Display(current);
        }
    }

    [RelayCommand]
    public void Begin()
    {
        if (IsRecording)
        {
            return;
        }

        Error = null;
        Keys = [];
        IsRecording = true;
        Started?.Invoke(this, EventArgs.Empty);
    }

    public void Cancel()
    {
        if (!IsRecording)
        {
            return;
        }

        Stop();
        Keys = Display(_current);
    }

    public void ShowModifiers(ShortcutModifiers modifiers)
    {
        if (!IsRecording)
        {
            return;
        }

        var parts = new Shortcut(modifiers == ShortcutModifiers.None ? ShortcutModifiers.None : modifiers, "A").ToDisplayParts(Shortcut.CurrentPlatform);
        Keys = modifiers == ShortcutModifiers.None ? [] : parts.Take(parts.Count - 1).ToArray();
    }

    /// <summary>Validates and saves a pressed combination. Invalid or taken combinations keep recording.</summary>
    public async Task RecordAsync(ShortcutModifiers modifiers, string key)
    {
        if (!IsRecording)
        {
            return;
        }

        var shortcut = new Shortcut(modifiers, key);
        Keys = KeyCaps.From(shortcut.ToDisplayParts(Shortcut.CurrentPlatform));
        if (!shortcut.IsValidGlobalShortcut)
        {
            Error = "Add Ctrl, Alt or Win so the shortcut doesn't interfere with typing.";
            return;
        }

        if (_findConflict(shortcut) is { } owner)
        {
            Error = $"Already used by {owner}.";
            return;
        }

        // Global shortcuts must be active again before the new one is registered.
        Stop();
        var error = await _save(shortcut);
        if (error is null)
        {
            _current = shortcut.ToString();
            Error = null;
        }
        else
        {
            Error = error;
            Keys = Display(_current);
        }
    }

    private void Stop()
    {
        IsRecording = false;
        Ended?.Invoke(this, EventArgs.Empty);
    }

    private static IReadOnlyList<string> Display(string? text) =>
        Shortcut.TryParse(text, out var shortcut) ? KeyCaps.From(shortcut.ToDisplayParts(Shortcut.CurrentPlatform)) : [];
}
