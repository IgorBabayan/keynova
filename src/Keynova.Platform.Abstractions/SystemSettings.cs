namespace Keynova.Platform.Abstractions;

/// <summary>
/// A page of the operating system's settings app (Display, Wi‑Fi, Bluetooth…), or one setting on a page
/// ("Use the Print screen key to open screen capture"), which opens the page it is on.
/// </summary>
/// <param name="Id">Stable across runs: favorites, aliases and usage are stored under it.</param>
/// <param name="Location">Where the page lives, shown under its title ("Settings › System").</param>
/// <param name="Keywords">Other words the page is found by.</param>
public sealed record SystemSettingsPage(string Id, string Title, string Location, IReadOnlyList<string> Keywords);

/// <summary>Lists the pages of the system settings app and opens one.</summary>
public interface ISystemSettingsService
{
    /// <summary>Cheap: decides whether "Search System Settings" is offered at all.</summary>
    bool IsSupported { get; }

    /// <summary>Why the settings can't be searched here, shown in Settings → Extensions.</summary>
    string? UnavailableReason => null;

    /// <summary>
    /// The pages. Completes synchronously when they are built in (Windows); reads the disk on the thread pool
    /// where they are discovered (Linux). Called once; the caller keeps the result.
    /// </summary>
    ValueTask<IReadOnlyList<SystemSettingsPage>> LoadPagesAsync(CancellationToken cancellationToken);

    Task<LaunchResult> OpenAsync(SystemSettingsPage page, CancellationToken cancellationToken);
}

/// <summary>
/// Settings pages opened by URI through the shell: ms-settings: on Windows.
/// The table is a compile-time constant, so loading it costs nothing.
/// </summary>
public abstract class UriSystemSettingsService : ISystemSettingsService
{
    private readonly IShellService _shell;
    private readonly Lazy<(IReadOnlyList<SystemSettingsPage> Pages, Dictionary<string, Uri> Uris)> _table;

    protected UriSystemSettingsService(IShellService shell)
    {
        _shell = shell;
        _table = new(Build);
    }

    public virtual bool IsSupported => true;

    /// <summary>The URI scheme every page uses; anything else is refused.</summary>
    protected abstract string Scheme { get; }

    /// <summary>
    /// (URI, title, location, space-separated keywords); the URI is also the row's ID. A setting on a page is
    /// "page-uri#name": the part after '#' only tells the page's settings apart, and the page is what opens.
    /// </summary>
    protected abstract IReadOnlyList<(string Uri, string Title, string Location, string Keywords)> Table { get; }

    public ValueTask<IReadOnlyList<SystemSettingsPage>> LoadPagesAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(_table.Value.Pages);

    public Task<LaunchResult> OpenAsync(SystemSettingsPage page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        return _table.Value.Uris.TryGetValue(page.Id, out var uri)
            ? _shell.OpenUrlAsync(uri, cancellationToken)
            : Task.FromResult(LaunchResult.Failed($"{page.Title} isn't a settings page Keynova knows."));
    }

    private (IReadOnlyList<SystemSettingsPage>, Dictionary<string, Uri>) Build()
    {
        var table = Table;
        var prefix = Scheme + ":";
        var pages = new List<SystemSettingsPage>(table.Count);
        var uris = new Dictionary<string, Uri>(table.Count, StringComparer.Ordinal);
        foreach (var (target, title, location, keywords) in table)
        {
            var name = target.IndexOf('#', StringComparison.Ordinal);
            var address = name < 0 ? target : target[..name];
            if (address.StartsWith(prefix, StringComparison.Ordinal) && Uri.TryCreate(address, UriKind.Absolute, out var uri) && uris.TryAdd(target, uri))
            {
                pages.Add(new SystemSettingsPage(target, title, location, keywords.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
            }
        }

        return (pages, uris);
    }
}

/// <summary>For platforms where Keynova can't open settings pages.</summary>
public sealed class NoSystemSettings : ISystemSettingsService
{
    public bool IsSupported => false;

    public string? UnavailableReason => "Not available on this platform yet.";

    public ValueTask<IReadOnlyList<SystemSettingsPage>> LoadPagesAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<SystemSettingsPage>>([]);

    public Task<LaunchResult> OpenAsync(SystemSettingsPage page, CancellationToken cancellationToken) =>
        Task.FromResult(LaunchResult.Failed("System settings can't be opened on this platform yet."));
}
