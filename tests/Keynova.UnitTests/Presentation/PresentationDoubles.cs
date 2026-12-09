using Avalonia.Media;
using Keynova.Application.Actions;
using Keynova.Application.Catalog;
using Keynova.Application.Commands;
using Keynova.Application.Search;
using Keynova.Domain.Applications;
using Keynova.Presentation.Services;
using Keynova.Presentation.ViewModels;
using Keynova.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.UnitTests.Presentation;

internal sealed class ImmediateUiDispatcher : IUiDispatcher
{
    public bool CheckAccess() => true;

    public void Post(Action action) => action();
}

internal sealed class NullIconCache : IIconCache
{
    public List<AppEntry> Requested { get; } = [];

    public IImage? TryGet(AppEntry app) => null;

    public void Request(AppEntry app, Action<IImage> loaded) => Requested.Add(app);

    public Task PreloadAsync(IReadOnlyList<AppEntry> apps, CancellationToken cancellationToken) => Task.CompletedTask;
}

internal sealed class LauncherFixture : IDisposable
{
    public LauncherFixture(bool index = true)
    {
        Command = new FakeCommand("keynova.reindex", "Rebuild Application Index", "refresh", hidesLauncher: false);
        Catalog = new ApplicationCatalog(Discovery, new CommandRegistry([Command]), Settings, new CatalogRefresher(), NullLogger<ApplicationCatalog>.Instance);
        if (index)
        {
            Catalog.RefreshAsync().GetAwaiter().GetResult();
        }

        ViewModel = new LauncherViewModel(
            new SearchService(Catalog),
            Catalog,
            new ActionService(Launcher, new FakeClipboard(), Settings),
            Settings,
            Icons,
            new ImmediateUiDispatcher(),
            NullLogger<LauncherViewModel>.Instance);
    }

    public FakeDiscoveryService Discovery { get; } = new();

    public FakeLauncher Launcher { get; } = new();

    public InMemorySettingsService Settings { get; } = new();

    public NullIconCache Icons { get; } = new();

    public FakeCommand Command { get; }

    public ApplicationCatalog Catalog { get; }

    public LauncherViewModel ViewModel { get; }

    public void Dispose()
    {
        ViewModel.Dispose();
        Catalog.Dispose();
    }
}
