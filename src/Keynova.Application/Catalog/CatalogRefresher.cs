namespace Keynova.Application.Catalog;

/// <summary>
/// Lets commands trigger a reindex without depending on <see cref="ApplicationCatalog"/> directly
/// (the catalog indexes those same commands, so a direct dependency would be circular).
/// </summary>
public sealed class CatalogRefresher
{
    private Func<CancellationToken, Task<int>>? _refresh;

    internal void Attach(Func<CancellationToken, Task<int>> refresh) => _refresh = refresh;

    /// <summary>Re-discovers applications and returns how many were indexed.</summary>
    public Task<int> RefreshAsync(CancellationToken cancellationToken = default) =>
        _refresh is { } refresh
            ? refresh(cancellationToken)
            : throw new InvalidOperationException("The application catalog has not been created yet.");
}
