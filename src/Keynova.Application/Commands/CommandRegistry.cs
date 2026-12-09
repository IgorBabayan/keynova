using Keynova.Extensions.Abstractions;

namespace Keynova.Application.Commands;

public interface ICommandRegistry
{
    IReadOnlyList<IKeynovaCommand> Commands { get; }

    IKeynovaCommand? Find(string id);
}

public sealed class CommandRegistry : ICommandRegistry
{
    private readonly Dictionary<string, IKeynovaCommand> _byId;

    public CommandRegistry(IEnumerable<IKeynovaCommand> commands)
    {
        var list = commands.ToList();
        _byId = new Dictionary<string, IKeynovaCommand>(list.Count, StringComparer.Ordinal);
        foreach (var command in list)
        {
            if (string.IsNullOrWhiteSpace(command.Id))
            {
                throw new ArgumentException($"Command '{command.Title}' has no identifier.", nameof(commands));
            }

            if (!_byId.TryAdd(command.Id, command))
            {
                throw new ArgumentException($"Command identifier '{command.Id}' is registered twice.", nameof(commands));
            }
        }

        Commands = list;
    }

    public IReadOnlyList<IKeynovaCommand> Commands { get; }

    public IKeynovaCommand? Find(string id) => _byId.GetValueOrDefault(id);
}
