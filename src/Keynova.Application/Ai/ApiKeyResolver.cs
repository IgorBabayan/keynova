using Keynova.Application.Settings;
using Keynova.Platform.Abstractions;

namespace Keynova.Application.Ai;

/// <summary>
/// Finds the API key where the user keeps it. Nothing is read at startup or while typing: the first question reads the
/// key, which is then kept in memory only (never written anywhere) until the key source changes, the provider rejects
/// it, or Keynova exits.
/// </summary>
public sealed class ApiKeyResolver
{
    private readonly ISettingsService _settings;
    private readonly ISecretStore _secrets;
    private readonly IKeyCommandRunner _runner;
    private readonly IKeePassXCClient _keePass;
    private readonly Func<string, string?> _environment;
    private readonly Lock _gate = new();
    private readonly Dictionary<AiProvider, (string Source, string Key)> _cache = [];

    public ApiKeyResolver(
        ISettingsService settings,
        ISecretStore secrets,
        IKeyCommandRunner runner,
        IKeePassXCClient keePass,
        Func<string, string?>? environment = null)
    {
        _settings = settings;
        _secrets = secrets;
        _runner = runner;
        _keePass = keePass;
        _environment = environment ?? Environment.GetEnvironmentVariable;
    }

    /// <summary>How long the key command may run; password manager CLIs may sync first.</summary>
    public static TimeSpan CommandTimeout { get; set; } = TimeSpan.FromSeconds(20);

    public const string SettingsPlace = "Settings → Extensions → Ask AI";

    /// <exception cref="AiException">There is no key, or it couldn't be read; the message says what to do.</exception>
    public async Task<string> GetKeyAsync(AiProvider provider, CancellationToken cancellationToken)
    {
        var settings = _settings.Current.Ai;
        var options = settings.For(provider);
        var source = Describe(options, settings.KeePassXC);
        if (options.KeySource == ApiKeySource.EnvironmentVariable)
        {
            // Cheap and always current: never cached.
            return Clean(_environment(AiSettings.EnvironmentVariable(provider)))
                ?? throw Failed($"{AiSettings.EnvironmentVariable(provider)} isn't set. Set it before Keynova starts, or choose another key source in {SettingsPlace}.");
        }

        lock (_gate)
        {
            if (_cache.TryGetValue(provider, out var cached) && cached.Source == source)
            {
                return cached.Key;
            }
        }

        var key = options.KeySource switch
        {
            ApiKeySource.Command => await FromCommandAsync(options, cancellationToken).ConfigureAwait(false),
            ApiKeySource.KeePassXC => await FromKeePassAsync(provider, options, settings.KeePassXC, cancellationToken).ConfigureAwait(false),
            _ => await FromCredentialStoreAsync(provider, cancellationToken).ConfigureAwait(false),
        };
        lock (_gate)
        {
            _cache[provider] = (source, key);
        }

        return key;
    }

    /// <summary>Drops the remembered key, e.g. after the provider rejected it or a new one was saved.</summary>
    public void Forget(AiProvider provider)
    {
        lock (_gate)
        {
            _cache.Remove(provider);
        }
    }

    /// <summary>"sk-…a1b2": enough to recognise a key without showing it.</summary>
    public static string Mask(string key)
    {
        key = key.Trim();
        return key.Length < 12 ? new string('•', Math.Min(key.Length, 8)) : string.Concat(key.AsSpan(0, 3), "…", key.AsSpan(key.Length - 4));
    }

    private static string Describe(AiProviderSettings options, KeePassXCAssociation? association) => options.KeySource switch
    {
        ApiKeySource.Command => "command\n" + options.KeyCommand + "\n" + options.ApprovedKeyCommand,
        ApiKeySource.KeePassXC => "keepassxc\n" + options.KeePassXCUrl + "\n" + association?.Id,
        _ => options.KeySource.ToString(),
    };

    private async Task<string> FromCredentialStoreAsync(AiProvider provider, CancellationToken cancellationToken)
    {
        if (!_secrets.IsSupported)
        {
            throw Failed($"{_secrets.Name} isn't available here. Choose another key source in {SettingsPlace}.");
        }

        string? secret;
        try
        {
            secret = await Task.Run(() => _secrets.GetAsync(AiSettings.CredentialName(provider), cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch (SecretStoreException ex)
        {
            throw Failed($"The key couldn't be read from {_secrets.Name}: {ex.Message}", ex);
        }

        return Clean(secret) ?? throw Failed($"No {AiSettings.ProviderName(provider)} key is saved yet. Add it in {SettingsPlace}.");
    }

    private async Task<string> FromCommandAsync(AiProviderSettings options, CancellationToken cancellationToken)
    {
        if (options.KeyCommand is null)
        {
            throw Failed($"Enter the command that prints your key in {SettingsPlace}.");
        }

        if (!options.IsKeyCommandApproved)
        {
            throw Failed($"Keynova runs the key command only after you approve it. Save it in {SettingsPlace}.");
        }

        if (CommandLine.Parse(options.KeyCommand) is not { } command)
        {
            throw Failed("The key command has a quote that isn't closed.");
        }

        CommandOutput output;
        try
        {
            output = await _runner.RunAsync(command, CommandTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            throw Failed($"The key command was stopped: {ex.Message}", ex);
        }
        catch (InvalidOperationException ex)
        {
            throw Failed(ex.Message, ex);
        }

        if (output.ExitCode != 0)
        {
            var reason = FirstLine(output.Error);
            throw Failed(reason is null
                ? $"The key command failed (exit code {output.ExitCode})."
                : $"The key command failed (exit code {output.ExitCode}): {Shorten(reason)}");
        }

        return FirstLine(output.Output) ?? throw Failed("The key command printed nothing.");
    }

    private async Task<string> FromKeePassAsync(AiProvider provider, AiProviderSettings options, KeePassXCAssociation? association, CancellationToken cancellationToken)
    {
        if (association is null)
        {
            throw Failed($"Connect Keynova to KeePassXC in {SettingsPlace}.");
        }

        var url = options.KeePassXCUrl ?? string.Empty;
        string? password;
        try
        {
            password = await _keePass.GetPasswordAsync(url, association, cancellationToken).ConfigureAwait(false);
        }
        catch (KeePassXCException ex)
        {
            throw Failed(ex.Message, ex);
        }

        return Clean(password)
            ?? throw Failed($"KeePassXC has no entry for {url}. Save your {AiSettings.ProviderName(provider)} key as the password of an entry with that URL.");
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? FirstLine(string text)
    {
        foreach (var line in text.Split('\n'))
        {
            if (line.Trim() is { Length: > 0 } trimmed)
            {
                return trimmed;
            }
        }

        return null;
    }

    private static string Shorten(string text) => text.Length <= 200 ? text : string.Concat(text.AsSpan(0, 199), "…");

    private static AiException Failed(string message, Exception? inner = null) => new(AiErrorKind.Failed, message, inner);
}
