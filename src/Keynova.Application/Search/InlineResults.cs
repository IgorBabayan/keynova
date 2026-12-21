using Keynova.Application.Settings;
using Keynova.Extensions.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.Application.Search;

public sealed record InlineResults(IReadOnlyList<SearchItem> Top, IReadOnlyList<SearchItem> Fallback)
{
    public static InlineResults None { get; } = new([], []);
}

/// <summary>Asks every enabled inline provider about the search text. A failing provider is skipped, never fatal.</summary>
public sealed class InlineResultService
{
    private readonly IReadOnlyList<IInlineResultProvider> _providers;
    private readonly ISettingsService _settings;
    private readonly ILogger<InlineResultService> _logger;

    public InlineResultService(IEnumerable<IInlineResultProvider> providers, ISettingsService settings, ILogger<InlineResultService>? logger = null)
    {
        _providers = providers.ToArray();
        _settings = settings;
        _logger = logger ?? NullLogger<InlineResultService>.Instance;
        foreach (var provider in _providers)
        {
            if (provider is IUpdatingInlineResultProvider updating)
            {
                // The sender may be whatever the provider forwards; the provider itself decides whether it is enabled.
                updating.ResultsChanged += (_, _) => OnProviderChanged(updating);
            }
        }
    }

    /// <summary>A provider may now answer the same text differently; raised on the provider's thread.</summary>
    public event EventHandler? Changed;

    public IReadOnlyList<IInlineResultProvider> Providers => _providers;

    public InlineResults GetResults(string query)
    {
        var trimmed = query.Trim();
        if (trimmed.Length == 0 || _providers.Count == 0)
        {
            return InlineResults.None;
        }

        var disabled = _settings.Current.DisabledCommands;
        List<SearchItem>? top = null;
        List<SearchItem>? fallback = null;
        foreach (var provider in _providers)
        {
            if (disabled.Contains(provider.Id, StringComparer.Ordinal))
            {
                continue;
            }

            IReadOnlyList<InlineResult> results;
            try
            {
                results = provider.GetResults(trimmed);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Inline provider {Provider} failed", provider.Id);
                continue;
            }

            foreach (var result in results)
            {
                var list = result.Placement == InlinePlacement.Top ? top ??= [] : fallback ??= [];
                list.Add(SearchItems.FromListItem(result.Item));
            }
        }

        return top is null && fallback is null ? InlineResults.None : new InlineResults(top ?? [], fallback ?? []);
    }

    private void OnProviderChanged(IInlineResultProvider provider)
    {
        if (_settings.Current.DisabledCommands.Contains(provider.Id, StringComparer.Ordinal))
        {
            return;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>A group that arrived after the instant results.</summary>
public sealed record DeferredGroup(string Title, IReadOnlyList<SearchItem> Items);

/// <summary>Asks the deferred providers (file names) about the main search text. A failing provider is skipped, never fatal.</summary>
public sealed class DeferredResultService
{
    private readonly IDeferredResultProvider[] _providers;
    private readonly ILogger<DeferredResultService> _logger;

    public DeferredResultService(IEnumerable<IDeferredResultProvider> providers, ILogger<DeferredResultService>? logger = null)
    {
        _providers = providers.ToArray();
        _logger = logger ?? NullLogger<DeferredResultService>.Instance;
    }

    /// <summary>
    /// Starts every enabled provider, or returns null when none is: the launcher then has nothing to wait for.
    /// Called on the UI thread; the providers do their work on the thread pool.
    /// </summary>
    public Task<IReadOnlyList<DeferredGroup>>? Search(string query, CancellationToken cancellationToken)
    {
        var trimmed = query.Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        List<(IDeferredResultProvider Provider, Task<IReadOnlyList<ListItem>> Task)>? running = null;
        foreach (var provider in _providers)
        {
            try
            {
                if (provider.IsEnabled)
                {
                    (running ??= []).Add((provider, provider.SearchAsync(trimmed, cancellationToken)));
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "Deferred provider {Provider} failed", provider.Id);
            }
        }

        return running is null ? null : CollectAsync(running, cancellationToken);
    }

    /// <summary>The launcher was hidden.</summary>
    public void Close()
    {
        foreach (var provider in _providers)
        {
            try
            {
                provider.OnClosed();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "Closing {Provider} failed", provider.Id);
            }
        }
    }

    private async Task<IReadOnlyList<DeferredGroup>> CollectAsync(List<(IDeferredResultProvider Provider, Task<IReadOnlyList<ListItem>> Task)> running, CancellationToken cancellationToken)
    {
        var groups = new List<DeferredGroup>(running.Count);
        foreach (var (provider, task) in running)
        {
            IReadOnlyList<ListItem> items;
            try
            {
                items = await task.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "Deferred provider {Provider} failed", provider.Id);
                continue;
            }

            if (items.Count > 0)
            {
                var converted = new SearchItem[items.Count];
                for (var i = 0; i < converted.Length; i++)
                {
                    converted[i] = SearchItems.FromListItem(items[i]);
                }

                groups.Add(new DeferredGroup(provider.Title, converted));
            }
        }

        return groups;
    }
}
