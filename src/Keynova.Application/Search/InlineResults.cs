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
