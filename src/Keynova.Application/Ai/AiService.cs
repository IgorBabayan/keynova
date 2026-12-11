using System.Runtime.CompilerServices;
using Keynova.Application.Settings;

namespace Keynova.Application.Ai;

/// <summary>Asks the provider chosen in Settings, with the key from where the user keeps it.</summary>
public sealed class AiService(ISettingsService settings, ApiKeyResolver keys, IAiClient client)
{
    public const string Instructions =
        "You answer questions typed into Keynova, a desktop launcher. Be brief and direct; prefer plain text and use " +
        "Markdown only for code. Answer in the language of the question.";

    /// <summary>The longest question sent; longer text is refused rather than cut.</summary>
    public const int MaxPromptLength = 20_000;

    public bool IsEnabled => settings.Current.Ai.Enabled;

    public AiProvider Provider => settings.Current.Ai.Provider;

    public string Model => settings.Current.Ai.For(Provider).Model;

    /// <summary>The model <paramref name="provider"/> is asked with.</summary>
    public string ModelOf(AiProvider provider) => settings.Current.Ai.For(provider).Model;

    /// <summary>Asks the provider chosen in Settings; yields the answer as it's written.</summary>
    /// <exception cref="AiException">Ask AI is off, there is no key, or the provider refused.</exception>
    public IAsyncEnumerable<string> AskAsync(string prompt, CancellationToken cancellationToken) =>
        AskAsync(prompt, provider: null, cancellationToken);

    /// <summary>Asks <paramref name="provider"/> (the one chosen in Settings when null) with its model; yields the answer as it's written.</summary>
    /// <exception cref="AiException">Ask AI is off, there is no key, or the provider refused.</exception>
    public async IAsyncEnumerable<string> AskAsync(string prompt, AiProvider? provider, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var ai = settings.Current.Ai;
        if (!ai.Enabled)
        {
            throw new AiException(AiErrorKind.Failed, $"Ask AI is off. Turn it on in {ApiKeyResolver.SettingsPlace}.");
        }

        prompt = prompt.Trim();
        if (prompt.Length == 0)
        {
            throw new AiException(AiErrorKind.Failed, "Type a question first.");
        }

        if (prompt.Length > MaxPromptLength)
        {
            throw new AiException(AiErrorKind.Failed, $"The question is too long (at most {MaxPromptLength:N0} characters).");
        }

        var asked = provider ?? ai.Provider;
        var key = await keys.GetKeyAsync(asked, cancellationToken).ConfigureAwait(false);
        var request = new AiRequest(asked, ai.For(asked).Model, prompt, Instructions);
        await using var answer = client.StreamAsync(request, key, cancellationToken).GetAsyncEnumerator(cancellationToken);
        while (true)
        {
            bool more;
            try
            {
                more = await answer.MoveNextAsync().ConfigureAwait(false);
            }
            catch (AiException ex) when (ex.Kind == AiErrorKind.Unauthorized)
            {
                // A command or KeePassXC may give a new key next time.
                keys.Forget(asked);
                throw;
            }

            if (!more)
            {
                yield break;
            }

            yield return answer.Current;
        }
    }
}
