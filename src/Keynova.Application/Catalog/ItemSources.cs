using Keynova.Application.Search;
using Keynova.Extensions.Abstractions;

namespace Keynova.Application.Catalog;

/// <summary>Adds rows to the main search index (Quick Links). Rebuilt whenever <see cref="Changed"/> fires or settings change.</summary>
public interface IItemSource
{
    event EventHandler? Changed;

    /// <summary>What the rows are, which decides their group in the launcher: <see cref="SearchItemKind.Link"/> or <see cref="SearchItemKind.Setting"/>.</summary>
    SearchItemKind Kind => SearchItemKind.Link;

    /// <summary>Called while the index is rebuilt; must be cheap and in-memory.</summary>
    IReadOnlyList<ListItem> GetItems();
}
