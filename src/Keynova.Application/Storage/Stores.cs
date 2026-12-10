using Keynova.Domain.Applications;

namespace Keynova.Application.Storage;

public readonly record struct UsageStats(int Count, DateTimeOffset LastUsed);

/// <summary>Local launch history. Never leaves the machine.</summary>
public interface IUsageStore
{
    /// <summary>Raised (on any thread) after the snapshot changed.</summary>
    event EventHandler? Changed;

    /// <summary>In-memory view, keyed by search item id; reading never touches the database.</summary>
    IReadOnlyDictionary<string, UsageStats> Snapshot { get; }

    void Record(string itemId, DateTimeOffset when);

    Task ClearAsync(CancellationToken cancellationToken = default);
}

/// <summary>User-defined search aliases ("ff" → Firefox), keyed by search item id.</summary>
public interface IAliasStore
{
    event EventHandler? Changed;

    IReadOnlyDictionary<string, string> Snapshot { get; }

    /// <summary>Sets or (with a blank alias) removes the alias of <paramref name="itemId"/>.</summary>
    /// <exception cref="InvalidOperationException">The alias already belongs to another item.</exception>
    Task SetAsync(string itemId, string? alias, CancellationToken cancellationToken = default);
}

/// <summary>The last discovery result, so a cold start can search before rediscovery finishes.</summary>
public interface IApplicationCache
{
    Task<IReadOnlyList<AppEntry>> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(IReadOnlyList<AppEntry> applications, CancellationToken cancellationToken = default);
}

/// <summary>
/// Frecency: how often and how recently something was opened. The boost is capped below the gap between
/// match bands, so usage reorders comparable matches but never lifts a weak fuzzy match over a prefix match.
/// </summary>
public static class UsageRanking
{
    public const int MaxBoost = 45;

    public static int Boost(UsageStats stats, DateTimeOffset now)
    {
        if (stats.Count <= 0)
        {
            return 0;
        }

        var frequency = Math.Min(30, (int)Math.Round(8 * Math.Log2(1 + stats.Count)));
        var age = now - stats.LastUsed;
        var recency = age <= TimeSpan.FromHours(24) ? 15
            : age <= TimeSpan.FromDays(7) ? 10
            : age <= TimeSpan.FromDays(30) ? 5
            : 0;
        return Math.Min(MaxBoost, frequency + recency);
    }

    /// <summary>Normalised alias text, or null when it should be removed.</summary>
    public static string? NormalizeAlias(string? alias)
    {
        var trimmed = alias?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed.ToLowerInvariant();
    }
}

/// <summary>No-op stores for hosts without a database (tests, tools).</summary>
public sealed class InMemoryUsageStore : IUsageStore
{
    private readonly Lock _gate = new();
    private Dictionary<string, UsageStats> _snapshot = new(StringComparer.Ordinal);

    public event EventHandler? Changed;

    public IReadOnlyDictionary<string, UsageStats> Snapshot => _snapshot;

    public void Record(string itemId, DateTimeOffset when)
    {
        lock (_gate)
        {
            var next = new Dictionary<string, UsageStats>(_snapshot, StringComparer.Ordinal);
            next[itemId] = new UsageStats((next.TryGetValue(itemId, out var s) ? s.Count : 0) + 1, when);
            _snapshot = next;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        _snapshot = new Dictionary<string, UsageStats>(StringComparer.Ordinal);
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }
}

public sealed class InMemoryAliasStore : IAliasStore
{
    private Dictionary<string, string> _snapshot = new(StringComparer.Ordinal);

    public event EventHandler? Changed;

    public IReadOnlyDictionary<string, string> Snapshot => _snapshot;

    public Task SetAsync(string itemId, string? alias, CancellationToken cancellationToken = default)
    {
        var normalized = UsageRanking.NormalizeAlias(alias);
        if (normalized is not null && _snapshot.Any(p => p.Key != itemId && p.Value == normalized))
        {
            throw new InvalidOperationException($"\"{normalized}\" is already used as an alias.");
        }

        var next = new Dictionary<string, string>(_snapshot, StringComparer.Ordinal);
        if (normalized is null)
        {
            next.Remove(itemId);
        }
        else
        {
            next[itemId] = normalized;
        }

        _snapshot = next;
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }
}

public sealed class NullApplicationCache : IApplicationCache
{
    public Task<IReadOnlyList<AppEntry>> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<AppEntry>>([]);

    public Task SaveAsync(IReadOnlyList<AppEntry> applications, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
