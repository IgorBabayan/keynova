using Keynova.Application.Settings;

namespace Keynova.Application.Ai;

public enum AiErrorKind
{
    /// <summary>The provider rejected the key.</summary>
    Unauthorized,

    /// <summary>Too many requests, or the account is out of credit.</summary>
    RateLimited,

    /// <summary>No key could be found, or something else went wrong.</summary>
    Failed,
}

/// <summary>Something the user can act on: the message is shown as it is on the answer page.</summary>
public sealed class AiException(AiErrorKind kind, string message, Exception? inner = null) : Exception(message, inner)
{
    public AiErrorKind Kind { get; } = kind;
}

/// <summary>An earlier question and its answer in the same conversation.</summary>
public sealed record AiTurn(string Question, string Answer);

/// <param name="Instructions">How to answer (the system prompt).</param>
/// <param name="History">Earlier exchanges, oldest first, sent before <paramref name="Prompt"/> so it is answered in context.</param>
public sealed record AiRequest(AiProvider Provider, string Model, string Prompt, string Instructions, IReadOnlyList<AiTurn>? History = null)
{
    public IReadOnlyList<AiTurn> Turns => History ?? [];
}

/// <summary>Sends a question to a provider's API and yields the answer as it is written.</summary>
public interface IAiClient
{
    /// <exception cref="AiException">The provider refused the request or the connection failed.</exception>
    IAsyncEnumerable<string> StreamAsync(AiRequest request, string apiKey, CancellationToken cancellationToken);
}

/// <summary>KeePassXC refused, isn't running, or its database is locked.</summary>
public sealed class KeePassXCException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Reads passwords from a running KeePassXC through its browser integration; never touches the database file.</summary>
public interface IKeePassXCClient
{
    /// <summary>Asks KeePassXC to remember Keynova. KeePassXC shows a dialog where the user names the connection.</summary>
    /// <exception cref="KeePassXCException">KeePassXC isn't running, its database is locked, or the user declined.</exception>
    Task<KeePassXCAssociation> AssociateAsync(CancellationToken cancellationToken);

    /// <summary>The password of the entry whose URL matches <paramref name="url"/>, or null when there is none.</summary>
    /// <exception cref="KeePassXCException">KeePassXC isn't running, its database is locked, or the connection was removed.</exception>
    Task<string?> GetPasswordAsync(string url, KeePassXCAssociation association, CancellationToken cancellationToken);
}

/// <summary>A program and its arguments, as typed in one line.</summary>
public sealed record CommandLine(string Program, IReadOnlyList<string> Arguments)
{
    /// <summary>
    /// Splits <paramref name="text"/> at spaces; "double" or 'single' quotes keep spaces inside one argument. There is no
    /// escaping, so Windows paths with backslashes work as typed. Null when it's empty or a quote isn't closed.
    /// </summary>
    public static CommandLine? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var parts = new List<string>();
        var current = new System.Text.StringBuilder();
        var inPart = false;
        char? quote = null;
        foreach (var c in text)
        {
            if (quote is { } open)
            {
                if (c == open)
                {
                    quote = null;
                }
                else
                {
                    current.Append(c);
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
                inPart = true;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (inPart)
                {
                    parts.Add(current.ToString());
                    current.Clear();
                    inPart = false;
                }
            }
            else
            {
                current.Append(c);
                inPart = true;
            }
        }

        if (quote is not null)
        {
            return null;
        }

        if (inPart)
        {
            parts.Add(current.ToString());
        }

        return parts.Count == 0 || parts[0].Length == 0 ? null : new CommandLine(parts[0], parts[1..]);
    }
}

public sealed record CommandOutput(int ExitCode, string Output, string Error);

/// <summary>Runs a program without a shell and collects what it prints.</summary>
public interface IKeyCommandRunner
{
    /// <exception cref="TimeoutException">It didn't finish within <paramref name="timeout"/>; it was stopped.</exception>
    /// <exception cref="InvalidOperationException">It couldn't be started.</exception>
    Task<CommandOutput> RunAsync(CommandLine command, TimeSpan timeout, CancellationToken cancellationToken);
}
