using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Keynova.Application.Ai;
using Keynova.Application.Settings;
using Keynova.Platform.Abstractions;

namespace Keynova.Presentation.ViewModels.Settings;

/// <summary>
/// Settings → Extensions → Ask AI: the provider, the model, and where the key comes from. The key itself is only ever
/// handed to the store the user chose; this page never shows it back in full.
/// </summary>
public sealed partial class AiSettingsViewModel : ObservableObject, IDisposable
{
    /// <summary>Filled in by "Use Proton Pass": the vault, item and field are the user's to adjust.</summary>
    public const string ProtonPassTemplate = "pass-cli item view --vault-name \"Personal\" --item-title \"{0} API key\" --field \"password\"";

    private readonly ISettingsService _settings;
    private readonly ISecretStore _secrets;
    private readonly ApiKeyResolver _keys;
    private readonly IKeePassXCClient _keePass;
    private readonly Action<Action> _onUi;
    private bool _loading;

    /// <summary>What the text boxes were last filled from: they're refilled only when that changes, so typing survives other changes.</summary>
    private (AiProvider Provider, string Model, string? Command, string? Url)? _shown;

    public AiSettingsViewModel(ISettingsService settings, ISecretStore secrets, ApiKeyResolver keys, IKeePassXCClient keePass, Action<Action> onUi)
    {
        _settings = settings;
        _secrets = secrets;
        _keys = keys;
        _keePass = keePass;
        _onUi = onUi;
        NewKey = string.Empty;
        KeyCommand = string.Empty;
        KeePassXCUrl = string.Empty;
        Model = string.Empty;
        KeyStatus = string.Empty;
        KeySources =
        [
            new(ApiKeySource.CredentialStore, secrets.IsSupported ? "Credential store" : "Credential store (not available)", "lock"),
            new(ApiKeySource.EnvironmentVariable, "Environment variable", "sliders"),
            new(ApiKeySource.Command, "Run a command", "command"),
            new(ApiKeySource.KeePassXC, "KeePassXC", "shield"),
        ];
        Load();
        settings.Changed += OnSettingsChanged;
    }

    public void Dispose() => _settings.Changed -= OnSettingsChanged;

    private void OnSettingsChanged(object? sender, KeynovaSettings settings) => _onUi(Load);

    public IReadOnlyList<Choice<AiProvider>> Providers { get; } =
    [
        new(AiProvider.OpenAI, "OpenAI (ChatGPT)", "sparkle"),
        new(AiProvider.Anthropic, "Anthropic (Claude)", "sparkle"),
    ];

    public IReadOnlyList<Choice<ApiKeySource>> KeySources { get; }

    private AiSettings Current => _settings.Current.Ai;

    private AiProviderSettings Options => Current.For(Current.Provider);

    public bool Enabled
    {
        get => Current.Enabled;
        set => Save(ai => ai with { Enabled = value });
    }

    public bool OfferForSearches
    {
        get => Current.OfferForSearches;
        set => Save(ai => ai with { OfferForSearches = value });
    }

    public Choice<AiProvider> SelectedProvider
    {
        get => Providers.Single(p => p.Value == Current.Provider);
        set
        {
            if (value is not null && value.Value != Current.Provider)
            {
                Save(ai => ai with { Provider = value.Value });
                ClearStatus();
            }
        }
    }

    public Choice<ApiKeySource> SelectedKeySource
    {
        get => KeySources.Single(s => s.Value == Options.KeySource);
        set
        {
            if (value is not null && value.Value != Options.KeySource)
            {
                Save(ai => ai.With(ai.Provider, p => p with { KeySource = value.Value }));
                ClearStatus();
            }
        }
    }

    public string ProviderName => AiSettings.ProviderName(Current.Provider);

    public bool IsCredentialStore => Options.KeySource == ApiKeySource.CredentialStore;

    public bool IsEnvironmentVariable => Options.KeySource == ApiKeySource.EnvironmentVariable;

    public bool IsCommand => Options.KeySource == ApiKeySource.Command;

    public bool IsKeePassXC => Options.KeySource == ApiKeySource.KeePassXC;

    // ── Model ─────────────────────────────────────────────────────────────────

    [ObservableProperty]
    public partial string Model { get; set; }

    public string DefaultModel => AiSettings.DefaultModel(Current.Provider);

    [RelayCommand]
    private void SaveModel()
    {
        var model = Model.Trim();
        if (model.Length == 0 || model.Length > AiSettings.MaxModelLength || model.Any(char.IsWhiteSpace))
        {
            ShowStatus("Enter a model name without spaces, such as " + DefaultModel + ".", error: true);
            return;
        }

        Save(ai => ai.With(ai.Provider, p => p with { Model = model }));
        ShowStatus($"{ProviderName} answers with {model}.", error: false);
    }

    // ── Credential store ──────────────────────────────────────────────────────

    public string CredentialStoreName => _secrets.Name;

    public bool CredentialStoreSupported => _secrets.IsSupported;

    /// <summary>Typed into a masked box; cleared as soon as it's saved.</summary>
    [ObservableProperty]
    public partial string NewKey { get; set; }

    [RelayCommand]
    private async Task SaveKeyAsync()
    {
        var key = NewKey.Trim();
        if (key.Length == 0)
        {
            ShowStatus("Paste the API key first.", error: true);
            return;
        }

        var provider = Current.Provider;
        NewKey = string.Empty;
        await RunBusyAsync(async () =>
        {
            await Task.Run(() => _secrets.SetAsync(AiSettings.CredentialName(provider), key, CancellationToken.None));
            _keys.Forget(provider);
            return ($"The {AiSettings.ProviderName(provider)} key ({ApiKeyResolver.Mask(key)}) is saved in {_secrets.Name}.", false);
        });
    }

    [RelayCommand]
    private Task RemoveKeyAsync()
    {
        var provider = Current.Provider;
        return RunBusyAsync(async () =>
        {
            var removed = await Task.Run(() => _secrets.DeleteAsync(AiSettings.CredentialName(provider), CancellationToken.None));
            _keys.Forget(provider);
            return (removed ? $"The {AiSettings.ProviderName(provider)} key was removed from {_secrets.Name}." : "No key was saved.", false);
        });
    }

    // ── Environment variable ──────────────────────────────────────────────────

    public string EnvironmentVariableName => AiSettings.EnvironmentVariable(Current.Provider);

    // ── Command ───────────────────────────────────────────────────────────────

    [ObservableProperty]
    public partial string KeyCommand { get; set; }

    public bool IsCommandApproved => Options.IsKeyCommandApproved;

    public bool CommandNeedsApproval => Options.KeyCommand is not null && !Options.IsKeyCommandApproved;

    /// <summary>Saving the command from this page is the user's approval to run it; an imported one waits for this.</summary>
    [RelayCommand]
    private void SaveCommand()
    {
        var text = KeyCommand.Trim();
        if (text.Length == 0)
        {
            Save(ai => ai.With(ai.Provider, p => p with { KeyCommand = null, ApprovedKeyCommand = null }));
            ShowStatus("The key command was removed.", error: false);
            return;
        }

        if (text.Length > AiSettings.MaxCommandLength)
        {
            ShowStatus("The command is too long.", error: true);
            return;
        }

        if (CommandLine.Parse(text) is null)
        {
            ShowStatus("The command has a quote that isn't closed.", error: true);
            return;
        }

        Save(ai => ai.With(ai.Provider, p => p with { KeyCommand = text, ApprovedKeyCommand = text }));
        _keys.Forget(Current.Provider);
        ShowStatus("Saved. Keynova runs it, without a shell, the first time you ask; use Test to try it now.", error: false);
    }

    [RelayCommand]
    private void UseProtonPass() => KeyCommand = string.Format(System.Globalization.CultureInfo.InvariantCulture, ProtonPassTemplate, ProviderName);

    // ── KeePassXC ─────────────────────────────────────────────────────────────

    [ObservableProperty]
    public partial string KeePassXCUrl { get; set; }

    public bool IsKeePassXCConnected => Current.KeePassXC is not null;

    public string KeePassXCStatus => Current.KeePassXC is { } association
        ? $"Connected to KeePassXC as “{association.Id}”."
        : "Not connected. KeePassXC asks you to name the connection.";

    [RelayCommand]
    private void SaveKeePassXCUrl()
    {
        var url = KeePassXCUrl.Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) || parsed.Scheme is not ("https" or "http"))
        {
            ShowStatus("Enter the entry's URL, such as https://api.openai.com.", error: true);
            return;
        }

        Save(ai => ai.With(ai.Provider, p => p with { KeePassXCUrl = url }));
        _keys.Forget(Current.Provider);
        ShowStatus($"Keynova uses the password of the KeePassXC entry for {url}.", error: false);
    }

    [RelayCommand]
    private Task ConnectKeePassXCAsync() => RunBusyAsync(async () =>
    {
        var association = await _keePass.AssociateAsync(CancellationToken.None);
        await _settings.UpdateAsync(s => s with { Ai = s.Ai with { KeePassXC = association } });
        _keys.Forget(AiProvider.OpenAI);
        _keys.Forget(AiProvider.Anthropic);
        return ($"Connected to KeePassXC as “{association.Id}”.", false);
    });

    [RelayCommand]
    private void DisconnectKeePassXC()
    {
        Save(ai => ai with { KeePassXC = null });
        _keys.Forget(AiProvider.OpenAI);
        _keys.Forget(AiProvider.Anthropic);
        ShowStatus("Disconnected. You can also remove Keynova in KeePassXC → Settings → Browser Integration.", error: false);
    }

    // ── Test ──────────────────────────────────────────────────────────────────

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasKeyStatus))]
    public partial string KeyStatus { get; private set; }

    [ObservableProperty]
    public partial bool KeyStatusIsError { get; private set; }

    public bool HasKeyStatus => KeyStatus.Length > 0;

    /// <summary>Looks the key up the way a question would, and shows it masked. Nothing is sent to the provider.</summary>
    [RelayCommand]
    private Task TestKeyAsync()
    {
        var provider = Current.Provider;
        _keys.Forget(provider);
        return RunBusyAsync(async () =>
        {
            var key = await _keys.GetKeyAsync(provider, CancellationToken.None);
            return ($"Found the {AiSettings.ProviderName(provider)} key: {ApiKeyResolver.Mask(key)}.", false);
        });
    }

    private async Task RunBusyAsync(Func<Task<(string Message, bool Error)>> work)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        (string Message, bool Error) result;
        try
        {
            result = await work();
        }
        catch (Exception ex) when (ex is AiException or KeePassXCException or SecretStoreException)
        {
            result = (ex.Message, true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            result = ($"Something went wrong: {ex.Message}", true);
        }

        _onUi(() =>
        {
            IsBusy = false;
            ShowStatus(result.Message, result.Error);
        });
    }

    private void ShowStatus(string message, bool error)
    {
        KeyStatus = message;
        KeyStatusIsError = error;
    }

    private void ClearStatus() => ShowStatus(string.Empty, error: false);

    private void Save(Func<AiSettings, AiSettings> change)
    {
        if (_loading)
        {
            return;
        }

        _ = _settings.UpdateAsync(s => s with { Ai = change(s.Ai) });
    }

    /// <summary>Shows the settings as they are now (after a change here, an import or a reset).</summary>
    private void Load()
    {
        _loading = true;
        try
        {
            var options = Options;
            var stored = (Current.Provider, options.Model, options.KeyCommand, options.KeePassXCUrl);
            if (_shown != stored)
            {
                Model = options.Model;
                KeyCommand = options.KeyCommand ?? string.Empty;
                KeePassXCUrl = options.KeePassXCUrl ?? string.Empty;
                _shown = stored;
            }

            foreach (var name in (string[])
            [
                nameof(Enabled), nameof(OfferForSearches), nameof(SelectedProvider), nameof(SelectedKeySource), nameof(ProviderName),
                nameof(IsCredentialStore), nameof(IsEnvironmentVariable), nameof(IsCommand), nameof(IsKeePassXC), nameof(DefaultModel),
                nameof(EnvironmentVariableName), nameof(IsCommandApproved), nameof(CommandNeedsApproval), nameof(IsKeePassXCConnected), nameof(KeePassXCStatus),
            ])
            {
                OnPropertyChanged(name);
            }
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>Used where KeePassXC isn't wired up (tests, design-time).</summary>
    internal sealed class UnavailableKeePassXC : IKeePassXCClient
    {
        public Task<KeePassXCAssociation> AssociateAsync(CancellationToken cancellationToken) =>
            Task.FromException<KeePassXCAssociation>(new KeePassXCException("KeePassXC isn't available."));

        public Task<string?> GetPasswordAsync(string url, KeePassXCAssociation association, CancellationToken cancellationToken) =>
            Task.FromException<string?>(new KeePassXCException("KeePassXC isn't available."));
    }
}
