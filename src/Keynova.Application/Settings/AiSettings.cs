namespace Keynova.Application.Settings;

public enum AiProvider
{
    OpenAI,
    Anthropic,
}

/// <summary>Where Keynova gets the API key from. The key itself is never written to the settings file.</summary>
public enum ApiKeySource
{
    /// <summary>The operating system's credential store (Windows Credential Manager, Secret Service, Keychain).</summary>
    CredentialStore,

    /// <summary>An environment variable such as <c>OPENAI_API_KEY</c>.</summary>
    EnvironmentVariable,

    /// <summary>A program that prints the key, such as a password manager's command-line tool.</summary>
    Command,

    /// <summary>An entry in a KeePassXC database, read through KeePassXC's browser integration.</summary>
    KeePassXC,
}

/// <summary>Ask AI: off until turned on in Settings → Extensions. Keynova sends nothing anywhere unless it's on and asked.</summary>
public sealed record AiSettings
{
    public const string DefaultOpenAIModel = "gpt-6-luna";
    public const string DefaultAnthropicModel = "claude-haiku-5-5";
    public const int MaxModelLength = 100;
    public const int MaxCommandLength = 2000;

    public bool Enabled { get; set; }

    public AiProvider Provider { get; set; } = AiProvider.OpenAI;

    /// <summary>Offer "Ask AI" at the bottom of every search, like the web search.</summary>
    public bool OfferForSearches { get; set; } = true;

    public AiProviderSettings OpenAI { get; set; } = new() { Model = DefaultOpenAIModel, KeePassXCUrl = "https://api.openai.com" };

    public AiProviderSettings Anthropic { get; set; } = new() { Model = DefaultAnthropicModel, KeePassXCUrl = "https://api.anthropic.com" };

    /// <summary>Keynova's connection to KeePassXC, made once with "Connect to KeePassXC" and approved in KeePassXC.</summary>
    public KeePassXCAssociation? KeePassXC { get; set; }

    public AiProviderSettings For(AiProvider provider) => provider == AiProvider.Anthropic ? Anthropic : OpenAI;

    public AiSettings With(AiProvider provider, Func<AiProviderSettings, AiProviderSettings> change) =>
        provider == AiProvider.Anthropic ? this with { Anthropic = change(Anthropic) } : this with { OpenAI = change(OpenAI) };

    public static string DefaultModel(AiProvider provider) => provider == AiProvider.Anthropic ? DefaultAnthropicModel : DefaultOpenAIModel;

    public static string ProviderName(AiProvider provider) => provider == AiProvider.Anthropic ? "Anthropic" : "OpenAI";

    /// <summary>The variable read when the key comes from the environment.</summary>
    public static string EnvironmentVariable(AiProvider provider) => provider == AiProvider.Anthropic ? "ANTHROPIC_API_KEY" : "OPENAI_API_KEY";

    /// <summary>The name the key is saved under in the credential store.</summary>
    public static string CredentialName(AiProvider provider) => provider == AiProvider.Anthropic ? "Keynova/ai/anthropic" : "Keynova/ai/openai";

    public AiSettings Normalize() => this with
    {
        Provider = Enum.IsDefined(Provider) ? Provider : AiProvider.OpenAI,
        OpenAI = (OpenAI ?? new AiProviderSettings()).Normalize(AiProvider.OpenAI),
        Anthropic = (Anthropic ?? new AiProviderSettings()).Normalize(AiProvider.Anthropic),
        KeePassXC = KeePassXC is { } association && !string.IsNullOrWhiteSpace(association.Id) && !string.IsNullOrWhiteSpace(association.Key) ? association : null,
    };

    /// <summary>
    /// Settings that came from a file (import): a key command runs only after the user approves it on this computer, so
    /// an approval in the file is dropped unless it is for the command already approved here. The KeePassXC connection
    /// belongs to this computer's KeePassXC and is kept as it is.
    /// </summary>
    public AiSettings KeepApprovalsFrom(AiSettings current) => this with
    {
        OpenAI = OpenAI.KeepApprovalFrom(current.OpenAI),
        Anthropic = Anthropic.KeepApprovalFrom(current.Anthropic),
        KeePassXC = current.KeePassXC,
    };
}

public sealed record AiProviderSettings
{
    public string Model { get; set; } = string.Empty;

    public ApiKeySource KeySource { get; set; } = ApiKeySource.CredentialStore;

    /// <summary>The command line of <see cref="ApiKeySource.Command"/>, such as <c>pass-cli item view …</c>. Never run through a shell.</summary>
    public string? KeyCommand { get; set; }

    /// <summary>The command line the user approved on this computer; <see cref="KeyCommand"/> runs only while it equals this.</summary>
    public string? ApprovedKeyCommand { get; set; }

    /// <summary>The URL of the KeePassXC entry whose password is the key.</summary>
    public string? KeePassXCUrl { get; set; }

    public bool IsKeyCommandApproved => KeyCommand is { Length: > 0 } command && string.Equals(command, ApprovedKeyCommand, StringComparison.Ordinal);

    public AiProviderSettings Normalize(AiProvider provider)
    {
        var model = Model?.Trim() ?? string.Empty;
        var command = KeyCommand?.Trim();
        var url = KeePassXCUrl?.Trim();
        return this with
        {
            Model = model.Length is > 0 and <= AiSettings.MaxModelLength && !model.Any(char.IsWhiteSpace) ? model : AiSettings.DefaultModel(provider),
            KeySource = Enum.IsDefined(KeySource) ? KeySource : ApiKeySource.CredentialStore,
            KeyCommand = string.IsNullOrEmpty(command) || command.Length > AiSettings.MaxCommandLength ? null : command,
            ApprovedKeyCommand = string.IsNullOrWhiteSpace(ApprovedKeyCommand) ? null : ApprovedKeyCommand,
            KeePassXCUrl = string.IsNullOrEmpty(url) ? (provider == AiProvider.Anthropic ? "https://api.anthropic.com" : "https://api.openai.com") : url,
        };
    }

    public AiProviderSettings KeepApprovalFrom(AiProviderSettings current) => this with
    {
        ApprovedKeyCommand = KeyCommand is not null && string.Equals(KeyCommand, current.ApprovedKeyCommand, StringComparison.Ordinal) ? KeyCommand : null,
    };
}

/// <summary>What KeePassXC remembers Keynova by: the name the user gave the connection and Keynova's identity key.</summary>
public sealed record KeePassXCAssociation
{
    public string Id { get; set; } = string.Empty;

    /// <summary>Base64 public key that identifies Keynova to KeePassXC.</summary>
    public string Key { get; set; } = string.Empty;
}
