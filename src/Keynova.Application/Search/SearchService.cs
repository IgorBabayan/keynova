using Keynova.Application.Catalog;

namespace Keynova.Application.Search;

public interface ISearchService
{
    SearchIndex Index { get; }

    IReadOnlyList<SearchHit> Search(string query, int limit, CancellationToken cancellationToken = default);
}

/// <summary>Searches the catalog's in-memory index. Never touches disk or a database per keystroke.</summary>
public sealed class SearchService(ApplicationCatalog catalog) : ISearchService
{
    public SearchIndex Index => catalog.Index;

    public IReadOnlyList<SearchHit> Search(string query, int limit, CancellationToken cancellationToken = default) =>
        catalog.Index.Search(query, limit, cancellationToken);
}
