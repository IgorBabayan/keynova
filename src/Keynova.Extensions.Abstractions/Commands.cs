namespace Keynova.Extensions.Abstractions;

public enum CommandStatus
{
    Success,
    Cancelled,
    Failed,
}

public readonly record struct CommandResult(CommandStatus Status, string? Message = null)
{
    public static CommandResult Done { get; } = new(CommandStatus.Success);

    public static CommandResult Success(string message) => new(CommandStatus.Success, message);

    public static CommandResult Failed(string message) => new(CommandStatus.Failed, message);
}

/// <summary>An immediate-action command shown in launcher search. Built-ins and extensions use the same contract.</summary>
public interface IKeynovaCommand
{
    /// <summary>Globally unique, stable identifier such as <c>keynova.reindex</c>.</summary>
    string Id { get; }

    string Title { get; }

    string? Subtitle { get; }

    IReadOnlyList<string> Keywords { get; }

    /// <summary>Name of an icon in the Keynova icon set.</summary>
    string IconKey { get; }

    /// <summary>Whether the launcher should hide after a successful run.</summary>
    bool HidesLauncher { get; }

    Task<CommandResult> ExecuteAsync(CancellationToken cancellationToken);
}
