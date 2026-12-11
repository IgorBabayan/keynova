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

    /// <summary>At most this many earlier exchanges go with a follow-up; older ones are dropped first.</summary>
    public const int MaxHistoryTurns = 10;

    /// <summary>At most this much earlier text (questions and answers) goes with a follow-up, so a long conversation stays affordable.</summary>
    public const int MaxHistoryLength = 60_000;

    /// <summary>A question about copied text, with the text set apart so it is read as material, not as instructions.</summary>
    /// <exception cref="AiException">The two together are longer than <see cref="MaxPromptLength"/>.</exception>
    public static string WithCopiedText(string question, string copied)
    {
        var prompt = $"<copied_text>\n{copied.Trim()}\n</copied_text>\n\n{question.Trim()}";
        if (prompt.Length > MaxPromptLength)
        {
            throw new AiException(AiErrorKind.Failed,
                $"The copied text is too long to send ({copied.Length:N0} characters; the question and text together can be at most {MaxPromptLength:N0}).");
        }

        return prompt;
    }

    /// <summary>The most recent exchanges that fit <see cref="MaxHistoryTurns"/> and <see cref="MaxHistoryLength"/>, oldest first.</summary>
    public static IReadOnlyList<AiTurn> Recent(IReadOnlyList<AiTurn>? history)
    {
        if (history is not { Count: > 0 })
        {
            return [];
        }

        var kept = 0;
        var length = 0;
        for (var i = history.Count - 1; i >= 0 && kept < MaxHistoryTurns; i--)
        {
            var size = history[i].Question.Length + history[i].Answer.Length;
            if (length + size > MaxHistoryLength)
            {
                break;
            }

            length += size;
            kept++;
        }

        return kept == history.Count ? history : history.Skip(history.Count - kept).ToArray();
    }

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
    public IAsyncEnumerable<string> AskAsync(string prompt, AiProvider? provider, CancellationToken cancellationToken) =>
        AskAsync(prompt, provider, history: null, cancellationToken);

    /// <summary>
    /// Asks a follow-up: the recent part of <paramref name="history"/> (see <see cref="Recent"/>) is sent first so the
    /// question is answered in context. Yields the answer as it's written.
    /// </summary>
    /// <exception cref="AiException">Ask AI is off, there is no key, or the provider refused.</exception>
    public async IAsyncEnumerable<string> AskAsync(string prompt, AiProvider? provider, IReadOnlyList<AiTurn>? history, [EnumeratorCancellation] CancellationToken cancellationToken)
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
        var request = new AiRequest(asked, ai.For(asked).Model, prompt, Instructions, Recent(history));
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
