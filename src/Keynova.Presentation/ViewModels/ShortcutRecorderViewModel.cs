using CommunityToolkit.Mvvm.ComponentModel;
using Keynova.Application.Applications;
using Keynova.Application.Catalog;
using Keynova.Application.Settings;
using Keynova.Domain.Applications;
using Keynova.Domain.Input;

namespace Keynova.Presentation.ViewModels;

/// <summary>
/// Records a global shortcut for an application. While it is open, Keynova's own global shortcuts are
/// suspended (see <see cref="Started"/>/<see cref="Ended"/>) so that pressing an existing combination is
/// recorded and reported as a conflict instead of triggering it.
/// </summary>
public sealed partial class ShortcutRecorderViewModel : ObservableObject
{
    private readonly ISettingsService _settings;
    private readonly ApplicationShortcutManager _manager;
    private readonly ApplicationCatalog _catalog;
    private AppEntry? _app;
    private ApplicationShortcut? _previous;
    private Shortcut? _candidate;

    public ShortcutRecorderViewModel(ISettingsService settings, ApplicationShortcutManager manager, ApplicationCatalog catalog)
    {
        _settings = settings;
        _manager = manager;
        _catalog = catalog;
        Title = string.Empty;
        Keys = [];
        Message = string.Empty;
    }

    public const string Hint = "Press a key combination with Ctrl, Alt, Shift or Win.";

    /// <summary>Recording began: global shortcuts should be suspended.</summary>
    public event EventHandler? Started;

    /// <summary>Recording finished or was cancelled: global shortcuts should be restored.</summary>
    public event EventHandler? Ended;

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    public partial string Title { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasKeys))]
    public partial IReadOnlyList<string> Keys { get; private set; }

    [ObservableProperty]
    public partial string Message { get; private set; }

    [ObservableProperty]
    public partial NoticeKind MessageKind { get; private set; }

    [ObservableProperty]
    public partial bool CanSave { get; private set; }

    public bool HasKeys => Keys.Count > 0;

    public Shortcut? Candidate => _candidate;

    public AppEntry? Application => _app;

    public void Begin(AppEntry app)
    {
        _app = app;
        _previous = _settings.Current.Shortcuts.Applications.FirstOrDefault(a => a.ApplicationId == app.Id);
        Title = $"Global shortcut for {app.DisplayName}";
        _candidate = null;
        if (_previous is not null && Shortcut.TryParse(_previous.Shortcut, out var existing))
        {
            Record(existing.Modifiers, existing.Key);
            Message = "Press a new combination, or Enter to keep this one.";
            MessageKind = NoticeKind.None;
        }
        else
        {
            Clear();
        }

        if (!IsOpen)
        {
            IsOpen = true;
            Started?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Shows held modifiers live until a full combination is pressed.</summary>
    public void ShowModifiers(ShortcutModifiers modifiers)
    {
        if (_candidate is not null && CanSave)
        {
            return;
        }

        Keys = modifiers == ShortcutModifiers.None ? [] : ModifierParts(modifiers);
    }

    public void Record(ShortcutModifiers modifiers, string key)
    {
        if (_app is null)
        {
            return;
        }

        var shortcut = new Shortcut(modifiers, key);
        _candidate = shortcut;
        Keys = Caps(shortcut.ToDisplayParts(Shortcut.CurrentPlatform));
        if (!shortcut.IsValidGlobalShortcut)
        {
            Fail("Add Ctrl, Alt or Win so the shortcut doesn't interfere with typing.");
            return;
        }

        var conflict = ApplicationShortcutManager.FindConflict(_settings.Current, shortcut, _app.Id, id => _catalog.FindApplication(id)?.DisplayName);
        if (conflict is not null)
        {
            Fail($"Already used by {conflict}.");
            return;
        }

        Message = "Press Enter to save.";
        MessageKind = NoticeKind.None;
        CanSave = true;
    }

    public void Clear()
    {
        _candidate = null;
        Keys = [];
        Message = Hint;
        MessageKind = NoticeKind.None;
        CanSave = false;
    }

    /// <summary>
    /// Saves the shortcut and reports the operating system's answer. If the OS refuses the combination
    /// (another application owns it), the previous configuration is restored.
    /// </summary>
    /// <returns>A message for the launcher, and whether it is an error.</returns>
    public async Task<(string Message, bool IsError)?> SaveAsync()
    {
        if (!CanSave || _candidate is not { } shortcut || _app is not { } app)
        {
            return null;
        }

        var previous = _previous;
        Close();

        var entry = (previous ?? new ApplicationShortcut { ApplicationId = app.Id }) with { Shortcut = shortcut.ToString(), Enabled = true };
        await _settings.UpdateAsync(s => s with { Shortcuts = s.Shortcuts with { Applications = Replace(s.Shortcuts.Applications, app.Id, entry) } });

        var label = shortcut.ToDisplayString(Shortcut.CurrentPlatform);
        var status = _manager.StatusFor(app.Id);
        if (status is { IsRegistered: true })
        {
            return ($"{label} now opens {app.DisplayName}.", false);
        }

        await _settings.UpdateAsync(s => s with { Shortcuts = s.Shortcuts with { Applications = Replace(s.Shortcuts.Applications, app.Id, previous) } });
        return (status?.Error ?? $"{label} could not be registered.", true);
    }

    public void Cancel()
    {
        if (IsOpen)
        {
            Close();
        }
    }

    private static IReadOnlyList<ApplicationShortcut> Replace(IReadOnlyList<ApplicationShortcut> entries, string applicationId, ApplicationShortcut? replacement)
    {
        var list = entries.Where(e => e.ApplicationId != applicationId).ToList();
        if (replacement is not null)
        {
            list.Add(replacement);
        }

        return list;
    }

    private static IReadOnlyList<string> ModifierParts(ShortcutModifiers modifiers)
    {
        // Render modifiers with a placeholder key, then drop the placeholder.
        var parts = new Shortcut(modifiers, "A").ToDisplayParts(Shortcut.CurrentPlatform);
        return parts.Take(parts.Count - 1).ToArray();
    }

    private static IReadOnlyList<string> Caps(IReadOnlyList<string> parts) => KeyCaps.From(parts);

    private void Fail(string message)
    {
        Message = message;
        MessageKind = NoticeKind.Error;
        CanSave = false;
    }

    private void Close()
    {
        IsOpen = false;
        _app = null;
        _previous = null;
        Ended?.Invoke(this, EventArgs.Empty);
    }
}
