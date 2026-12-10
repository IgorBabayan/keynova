using System.Reflection;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;

namespace Keynova.Extensions.BuiltIn;

/// <summary>Lock, Sleep, Sign Out, Restart and Shut Down. The last three ask for confirmation first.</summary>
public sealed class PowerCommand(PowerAction action, ISystemPowerService power) : IKeynovaCommand
{
    public PowerAction Action => action;

    public string Id => action switch
    {
        PowerAction.Lock => "keynova.lock",
        PowerAction.Sleep => "keynova.sleep",
        PowerAction.SignOut => "keynova.sign-out",
        PowerAction.Restart => "keynova.restart",
        _ => "keynova.shut-down",
    };

    public string Title => action switch
    {
        PowerAction.Lock => "Lock Screen",
        PowerAction.Sleep => "Sleep",
        PowerAction.SignOut => "Sign Out",
        PowerAction.Restart => "Restart",
        _ => "Shut Down",
    };

    public string? Subtitle => "System";

    public IReadOnlyList<string> Keywords => action switch
    {
        PowerAction.Lock => ["lock", "screen", "away"],
        PowerAction.Sleep => ["suspend", "standby"],
        PowerAction.SignOut => ["log out", "logout", "log off", "logoff"],
        PowerAction.Restart => ["reboot"],
        _ => ["power off", "shutdown", "turn off"],
    };

    public string IconKey => action switch
    {
        PowerAction.Lock => "lock",
        PowerAction.Sleep => "moon",
        PowerAction.SignOut => "sign-out",
        PowerAction.Restart => "refresh",
        _ => "power",
    };

    public bool HidesLauncher => true;

    public bool IsAvailable => power.IsSupported(action);

    public string? UnavailableReason => "Not available on this platform yet.";

    public CommandConfirmation? Confirmation => action switch
    {
        PowerAction.SignOut => new("Sign out?", "Open apps will be closed. They can ask to save your work first.", "Sign Out"),
        PowerAction.Restart => new("Restart the computer?", "Open apps will be closed. They can ask to save your work first.", "Restart"),
        PowerAction.ShutDown => new("Shut down the computer?", "Open apps will be closed. They can ask to save your work first.", "Shut Down"),
        _ => null,
    };

    public async Task<CommandResult> ExecuteAsync(CancellationToken cancellationToken) =>
        await Results.FromLaunch(power.ExecuteAsync(action, cancellationToken)).ConfigureAwait(false);
}

/// <summary>Operating system, hardware and storage details, each one copyable.</summary>
public sealed class SystemInformationCommand(ISystemInfoService info, IClipboardService clipboard) : IListCommand
{
    public const string CommandId = "keynova.system-information";
    private Task<IReadOnlyList<SystemInfoEntry>>? _loading;

    public string Id => CommandId;

    public string Title => "System Information";

    public string? Subtitle => "System";

    public IReadOnlyList<string> Keywords { get; } = ["about", "computer", "specs", "memory", "cpu", "disk", "os", "version"];

    public string IconKey => "info";

    public bool HidesLauncher => false;

    public string Placeholder => "Filter system information…";

    public Task<CommandResult> ExecuteAsync(CancellationToken cancellationToken) =>
        Task.FromResult(CommandResult.Failed("System Information opens in the launcher."));

    public ValueTask<IReadOnlyList<ListSection>> SearchAsync(string query, CancellationToken cancellationToken)
    {
        // Collected once per opening, off the UI thread (it reads disk sizes).
        var loading = _loading ??= Task.Run(Collect, CancellationToken.None);
        return loading.IsCompletedSuccessfully
            ? ValueTask.FromResult(Build(loading.Result, query))
            : new ValueTask<IReadOnlyList<ListSection>>(BuildAsync(loading, query, cancellationToken));
    }

    public void OnClosed() => _loading = null;

    private async Task<IReadOnlyList<ListSection>> BuildAsync(Task<IReadOnlyList<SystemInfoEntry>> loading, string query, CancellationToken cancellationToken) =>
        Build(await loading.WaitAsync(cancellationToken).ConfigureAwait(false), query);

    private IReadOnlyList<SystemInfoEntry> Collect()
    {
        var entries = info.GetInfo().ToList();
        var version = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (version is not null)
        {
            // Drop the source revision suffix ("1.0.0+abc123").
            var plus = version.IndexOf('+');
            entries.Insert(entries.FindIndex(e => e.Section == "Keynova") is var at and >= 0 ? at : entries.Count,
                new SystemInfoEntry("Keynova", "Version", plus > 0 ? version[..plus] : version));
        }

        return entries;
    }

    private IReadOnlyList<ListSection> Build(IReadOnlyList<SystemInfoEntry> entries, string query)
    {
        var term = query.Trim();
        var all = string.Join(Environment.NewLine, entries.Select(e => $"{e.Label}: {e.Value}"));
        return entries
            .Where(e => term.Length == 0
                || e.Label.Contains(term, StringComparison.OrdinalIgnoreCase)
                || e.Value.Contains(term, StringComparison.OrdinalIgnoreCase)
                || e.Section.Contains(term, StringComparison.OrdinalIgnoreCase))
            .GroupBy(e => e.Section)
            .Select(g => new ListSection(g.Key, g.Select(e => new ListItem
            {
                Id = $"{e.Section}:{e.Label}",
                Title = e.Value,
                Subtitle = e.Label,
                IconKey = "info",
                Actions =
                [
                    new ItemAction("copy", "Copy Value", "copy", ct => Results.CopyAsync(clipboard, e.Value, ct)),
                    new ItemAction("copy-all", "Copy All Information", "copy", ct => Results.CopyAsync(clipboard, all, ct)),
                ],
            }).ToArray()))
            .ToArray();
    }
}
