using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Keynova.Application.Extensions;
using Keynova.Application.Launcher;
using Keynova.Presentation.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.Presentation.ViewModels.Settings;

/// <summary>
/// Settings → Extensions → Installed: turn extensions on and off, approve those that run code, install from a
/// folder and remove. An extension that runs code is never turned on without the user reading what it may do.
/// </summary>
public sealed partial class ExtensionsSettingsViewModel : ObservableObject, IDisposable
{
    private readonly IExtensionManager? _manager;
    private readonly IUiDispatcher _ui;
    private readonly Func<ISettingsShell?> _shell;
    private readonly ILogger _logger;

    public ExtensionsSettingsViewModel(IExtensionManager? manager, IUiDispatcher ui, Func<ISettingsShell?> shell, ILogger? logger = null)
    {
        _manager = manager;
        _ui = ui;
        _shell = shell;
        _logger = logger ?? NullLogger.Instance;
        Reload();
        if (manager is not null)
        {
            manager.Changed += OnChanged;
        }
    }

    public ObservableCollection<ExtensionRow> Extensions { get; } = [];

    public bool IsAvailable => _manager is not null;

    public bool HasExtensions => Extensions.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    public partial string? Status { get; private set; }

    [ObservableProperty]
    public partial bool StatusIsError { get; private set; }

    public bool HasStatus => !string.IsNullOrEmpty(Status);

    [RelayCommand]
    private async Task InstallAsync()
    {
        if (_manager is null || _shell() is not { } shell || await shell.PickFolderAsync("Choose the extension's folder (with extension.json)") is not { } folder)
        {
            return;
        }

        try
        {
            var problem = await _manager.InstallAsync(folder);
            SetStatus(problem ?? "Installed. Turn it on below.", problem is not null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Installing an extension failed");
            SetStatus(ex.Message, error: true);
        }
    }

    public void Dispose()
    {
        if (_manager is not null)
        {
            _manager.Changed -= OnChanged;
        }
    }

    internal async Task SetEnabledAsync(ExtensionRow row, bool enabled)
    {
        if (_manager is null)
        {
            return;
        }

        try
        {
            await _manager.SetEnabledAsync(row.Id, enabled);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Turning {Extension} on or off failed", row.Id);
            SetStatus(ex.Message, error: true);
        }
    }

    internal async Task RemoveAsync(ExtensionRow row)
    {
        if (_manager is null)
        {
            return;
        }

        try
        {
            await _manager.UninstallAsync(row.Id);
            SetStatus($"Removed {row.Name}.", error: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Removing {Extension} failed", row.Id);
            SetStatus($"Couldn't remove {row.Name}: {ex.Message}", error: true);
        }
    }

    private void SetStatus(string message, bool error) => _ui.Post(() =>
    {
        Status = message;
        StatusIsError = error;
    });

    private void OnChanged(object? sender, EventArgs e) => _ui.Post(Reload);

    private void Reload()
    {
        Extensions.Clear();
        foreach (var info in _manager?.Extensions ?? [])
        {
            Extensions.Add(new ExtensionRow(info, this));
        }

        OnPropertyChanged(nameof(HasExtensions));
    }
}

/// <summary>One installed extension in Settings.</summary>
public sealed partial class ExtensionRow(ExtensionInfo info, ExtensionsSettingsViewModel owner) : ObservableObject
{
    public ExtensionInfo Info { get; } = info;

    public string Id => Info.Id;

    public string Name => Info.Name;

    public string Subtitle => string.Join(" · ", new[]
    {
        Info.Version,
        Info.Author is { } author ? "by " + author : null,
        Info.IsBundled ? "Comes with Keynova" : null,
    }.Where(p => p is not null));

    public string? Description => Info.Description;

    public bool HasDescription => !string.IsNullOrEmpty(Info.Description);

    public string Contributions => string.Join(" · ", Info.Contributions);

    public bool IsBroken => Info.State == ExtensionState.Broken;

    public string? Error => Info.Error;

    public bool CanToggle => !IsBroken;

    public bool CanRemove => !Info.IsBundled;

    public bool RunsCode => Info.RunsCode;

    /// <summary>What the user is agreeing to, in plain words.</summary>
    public string Access => !Info.RunsCode
        ? "Adds colour schemes only; nothing runs."
        : Info.Permissions.Count == 0
            ? "Runs its own program. It can't ask Keynova to do anything on its behalf."
            : "Runs its own program. It can ask Keynova to: " + string.Join(", ", Info.Permissions.Select(p => p.ToLowerInvariant())) + ".";

    public string StateText => Info.State switch
    {
        ExtensionState.NeedsApproval => "Off until you allow it",
        ExtensionState.Disabled => "Off",
        ExtensionState.Broken => "Can't be used",
        _ => "On",
    };

    public string ApprovalMessage =>
        $"Allow {Name} to run on this computer? It runs as a separate program with your account's access to your files and the network, "
        + "and Keynova can't limit what that program does on its own. Only allow extensions you trust. "
        + (Info.Permissions.Count > 0 ? "It may also ask Keynova to: " + string.Join(", ", Info.Permissions.Select(p => p.ToLowerInvariant())) + "." : string.Empty);

    [ObservableProperty]
    public partial bool IsAskingApproval { get; private set; }

    /// <summary>On or off. Turning on one that runs code first asks for approval and stays off until given.</summary>
    public bool Enabled
    {
        get => Info.State == ExtensionState.Enabled;
        set
        {
            if (value == Enabled)
            {
                return;
            }

            if (value && Info.RunsCode)
            {
                IsAskingApproval = true;

                // The switch stays off until "Allow" is pressed.
                OnPropertyChanged();
                return;
            }

            _ = owner.SetEnabledAsync(this, value);
        }
    }

    [RelayCommand]
    private Task AllowAsync()
    {
        IsAskingApproval = false;
        return owner.SetEnabledAsync(this, true);
    }

    [RelayCommand]
    private void CancelApproval()
    {
        IsAskingApproval = false;
        OnPropertyChanged(nameof(Enabled));
    }

    [RelayCommand]
    private Task RemoveAsync() => owner.RemoveAsync(this);
}
