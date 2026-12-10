using Keynova.Extensions.Abstractions;

namespace Keynova.Application.Commands;

public interface ICommandRegistry
{
    IReadOnlyList<IKeynovaCommand> Commands { get; }

    IKeynovaCommand? Find(string id);

    /// <summary>Commands were added or removed (an extension was installed, approved or removed).</summary>
    event EventHandler? Changed
    {
        add { }
        remove { }
    }
}

/// <summary>Commands that come and go at run time: installed extensions.</summary>
public interface ICommandProvider
{
    event EventHandler? Changed;

    IReadOnlyList<IKeynovaCommand> GetCommands();
}

/// <summary>
/// Built-in commands, fixed at startup, plus provider commands, rebuilt when a provider changes. A provider
/// command whose identifier is already taken is left out rather than replacing a built-in.
/// </summary>
public sealed class CommandRegistry : ICommandRegistry
{
    private readonly IReadOnlyList<IKeynovaCommand> _builtIn;
    private readonly ICommandProvider[] _providers;
    private readonly Lock _gate = new();
    private (IReadOnlyList<IKeynovaCommand> List, Dictionary<string, IKeynovaCommand> ById) _snapshot;

    public CommandRegistry(IEnumerable<IKeynovaCommand> commands, IEnumerable<ICommandProvider>? providers = null)
    {
        _builtIn = commands.ToList();
        var byId = new Dictionary<string, IKeynovaCommand>(_builtIn.Count, StringComparer.Ordinal);
        foreach (var command in _builtIn)
        {
            if (string.IsNullOrWhiteSpace(command.Id))
            {
                throw new ArgumentException($"Command '{command.Title}' has no identifier.", nameof(commands));
            }

            if (!byId.TryAdd(command.Id, command))
            {
                throw new ArgumentException($"Command identifier '{command.Id}' is registered twice.", nameof(commands));
            }
        }

        _providers = providers?.ToArray() ?? [];
        _snapshot = Build();
        foreach (var provider in _providers)
        {
            provider.Changed += OnProviderChanged;
        }
    }

    public event EventHandler? Changed;

    public IReadOnlyList<IKeynovaCommand> Commands
    {
        get
        {
            lock (_gate)
            {
                return _snapshot.List;
            }
        }
    }

    public IKeynovaCommand? Find(string id)
    {
        lock (_gate)
        {
            return _snapshot.ById.GetValueOrDefault(id);
        }
    }

    private (IReadOnlyList<IKeynovaCommand>, Dictionary<string, IKeynovaCommand>) Build()
    {
        var list = new List<IKeynovaCommand>(_builtIn);
        var byId = _builtIn.ToDictionary(c => c.Id, StringComparer.Ordinal);
        foreach (var provider in _providers)
        {
            foreach (var command in provider.GetCommands())
            {
                if (!string.IsNullOrWhiteSpace(command.Id) && byId.TryAdd(command.Id, command))
                {
                    list.Add(command);
                }
            }
        }

        return (list, byId);
    }

    private void OnProviderChanged(object? sender, EventArgs e)
    {
        var snapshot = Build();
        lock (_gate)
        {
            _snapshot = snapshot;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}
