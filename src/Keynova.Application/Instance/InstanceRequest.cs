namespace Keynova.Application.Instance;

/// <summary>What a command-line invocation asks Keynova to do.</summary>
public enum InstanceAction
{
    /// <summary>No option: start, or bring the launcher up if Keynova is already running.</summary>
    Start,
    Toggle,
    Show,
    Hide,
    Settings,
    Reindex,
    Quit,
    Run,
    Command,
    Help,
}

public sealed record InstanceRequest(InstanceAction Action, string? Argument = null)
{
    public static InstanceRequest Start { get; } = new(InstanceAction.Start);
}

public sealed record InstanceReply(bool Ok, string? Message = null)
{
    public static InstanceReply Done { get; } = new(true);

    public static InstanceReply Fail(string message) => new(false, message);
}

/// <summary>Parses <c>keynova [--toggle | --show | … | --run &lt;id&gt; | --command &lt;id&gt;]</c>.</summary>
public static class CommandLine
{
    public const string Usage = """
        Usage: keynova [option]

          (no option)            Start Keynova, or show the launcher if it is already running
          --toggle               Show the launcher, or hide it if it is active
          --show                 Show the launcher
          --hide                 Hide the launcher
          --settings             Open settings
          --reindex              Rebuild the application index
          --quit                 Quit the running Keynova process
          --run <application-id> Launch an application without showing the launcher
          --command <command-id> Run a Keynova command, e.g. keynova.reindex
          --help                 Show this help

        Requests are forwarded to the running Keynova process when there is one.
        """;

    public static bool TryParse(IReadOnlyList<string> args, out InstanceRequest request, out string? error)
    {
        request = InstanceRequest.Start;
        error = null;
        if (args.Count == 0)
        {
            return true;
        }

        var option = args[0];
        InstanceAction? action = option.ToLowerInvariant() switch
        {
            "--toggle" => InstanceAction.Toggle,
            "--show" => InstanceAction.Show,
            "--hide" => InstanceAction.Hide,
            "--settings" => InstanceAction.Settings,
            "--reindex" => InstanceAction.Reindex,
            "--quit" => InstanceAction.Quit,
            "--run" => InstanceAction.Run,
            "--command" => InstanceAction.Command,
            "--help" or "-h" or "-?" or "/?" => InstanceAction.Help,
            _ => null,
        };

        if (action is not { } parsed)
        {
            error = $"Unknown option '{option}'.";
            return false;
        }

        var needsArgument = parsed is InstanceAction.Run or InstanceAction.Command;
        if (needsArgument)
        {
            if (args.Count < 2 || string.IsNullOrWhiteSpace(args[1]) || args[1].StartsWith("--", StringComparison.Ordinal))
            {
                error = $"{option} needs an identifier, e.g. keynova {option} {(parsed == InstanceAction.Run ? "<application-id>" : "keynova.reindex")}.";
                return false;
            }

            if (args.Count > 2)
            {
                error = $"Unexpected argument '{args[2]}'.";
                return false;
            }

            request = new InstanceRequest(parsed, args[1].Trim());
            return true;
        }

        if (args.Count > 1)
        {
            error = $"Unexpected argument '{args[1]}'.";
            return false;
        }

        request = new InstanceRequest(parsed);
        return true;
    }
}
