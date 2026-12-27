using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Keynova.Application.Actions;
using Keynova.Application.Applications;
using Keynova.Application.Catalog;
using Keynova.Application.Commands;
using Keynova.Application.Search;
using Keynova.Domain.Applications;
using Keynova.Platform.Abstractions;
using Keynova.Presentation.Services;
using Keynova.Presentation.ViewModels;
using Keynova.Presentation.Views;
using Keynova.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.UITests;

/// <summary>Deterministic, original placeholder icons: a coloured rounded tile per application.</summary>
internal sealed class SyntheticIconCache : IIconCache
{
    private static readonly uint[] Palette = [0xFF5865F2, 0xFFFF7139, 0xFF21D789, 0xFF3C3C44, 0xFF7B61FF, 0xFF2F80ED];
    private readonly Dictionary<string, IImage> _cache = [];

    public IImage? TryGet(AppEntry app) => Get(app);

    public void Request(AppEntry app, Action<IImage> loaded) => loaded(Get(app));

    public Task PreloadAsync(IReadOnlyList<AppEntry> apps, CancellationToken cancellationToken) => Task.CompletedTask;

    private IImage Get(AppEntry app)
    {
        if (_cache.TryGetValue(app.Id, out var image))
        {
            return image;
        }

        // String hash codes are randomised per process, so derive the colour from the length instead.
        var color = Palette[app.DisplayName.Length % Palette.Length];
        const int size = 64;
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var inside = InsideRoundedSquare(x + 0.5, y + 0.5, size, 14);
                var i = (y * size + x) * 4;
                pixels[i] = (byte)(color & 0xFF);
                pixels[i + 1] = (byte)((color >> 8) & 0xFF);
                pixels[i + 2] = (byte)((color >> 16) & 0xFF);
                pixels[i + 3] = inside ? (byte)255 : (byte)0;
            }
        }

        image = IconCache.ToBitmap(new IconImage(size, size, pixels));
        _cache[app.Id] = image;
        return image;
    }

    private static bool InsideRoundedSquare(double x, double y, int size, double radius)
    {
        var cx = Math.Clamp(x, radius, size - radius);
        var cy = Math.Clamp(y, radius, size - radius);
        return (x - cx) * (x - cx) + (y - cy) * (y - cy) <= radius * radius;
    }
}

/// <summary>A launcher window wired to test doubles, shown in the headless platform.</summary>
internal sealed class LauncherUi : IDisposable
{
    /// <param name="builtIns">Adds a list command, Restart (with confirmation) and the inline providers.</param>
    /// <param name="deferred">Late results for the main search (file names), given the launcher's settings.</param>
    public LauncherUi(bool index = true, bool icons = true, bool builtIns = false, Keynova.Application.Updates.UpdateService? updates = null,
        Func<InMemorySettingsService, DeferredResultService>? deferred = null)
    {
        Command = new FakeCommand("keynova.reindex", "Rebuild Application Index", "refresh", hidesLauncher: false);
        IReadOnlyList<Keynova.Extensions.Abstractions.IKeynovaCommand> commands = builtIns
            ? [Command, new FakeCommand("keynova.quit", "Quit Keynova", "power"), List, new Keynova.Extensions.BuiltIn.PowerCommand(PowerAction.Restart, Power)]
            : [Command, new FakeCommand("keynova.quit", "Quit Keynova", "power")];
        Catalog = new ApplicationCatalog(Discovery, new CommandRegistry(commands),
            Settings, new CatalogRefresher(), NullLogger<ApplicationCatalog>.Instance, Usage, Aliases);
        if (index)
        {
            Catalog.RefreshAsync().GetAwaiter().GetResult();
        }

        var opener = new ApplicationOpener(Launcher, Activation, NullLogger<ApplicationOpener>.Instance, Usage, Settings);
        Shortcuts = new ApplicationShortcutManager(Hotkeys, Settings, Catalog, opener, NullLogger<ApplicationShortcutManager>.Instance);
        Shortcuts.Start();
        ViewModel = new LauncherViewModel(
            new SearchService(Catalog),
            Catalog,
            new ActionService(Launcher, opener, new FakeClipboard(), Settings),
            Settings,
            icons ? new SyntheticIconCache() : new NoIcons(),
            new AvaloniaUiDispatcher(),
            new ShortcutRecorderViewModel(Settings, Shortcuts, Catalog),
            NullLogger<LauncherViewModel>.Instance,
            Usage,
            Aliases,
            builtIns
                ? new InlineResultService(
                [
                    new Keynova.Extensions.BuiltIn.CalculatorProvider(Clipboard, System.Globalization.NumberFormatInfo.InvariantInfo),
                    new Keynova.Extensions.BuiltIn.UnitConverterProvider(Clipboard, System.Globalization.NumberFormatInfo.InvariantInfo),
                    new Keynova.Extensions.BuiltIn.SearchShortcutProvider(Shell, Clipboard, Settings, AiAnswers()),
                    new Keynova.Extensions.BuiltIn.TranslateProvider(new Keynova.Application.Translation.Translator(Translations), Clipboard, Shell, Settings),
                    new Keynova.Extensions.BuiltIn.WebSearchProvider(Shell, Settings),
                    new Keynova.Extensions.BuiltIn.ColorProvider(Clipboard),
                ], Settings)
                : null,
            updates: updates,
            deferred: deferred?.Invoke(Settings));
        ViewModel.HideRequested += (_, _) => HideRequests++;
        Window = new LauncherWindow(ViewModel);
        ViewModel.OnOpening();
        Window.Show();
        Window.FocusActiveInput();
        Pump();
    }

    public FakeDiscoveryService Discovery { get; } = new();

    public FakeLauncher Launcher { get; } = new();

    public FakeActivation Activation { get; } = new();

    public FakeListCommand List { get; } = new("test.files", "Search Files");

    public FakePower Power { get; } = new(PowerAction.Restart);

    public FakeShell Shell { get; } = new();

    public FakeAiClient AiClient { get; } = new();

    public FakeTranslationSource Translations { get; } = new();

    private Keynova.Extensions.BuiltIn.AiAnswers AiAnswers() => new(
        new Keynova.Application.Ai.AiService(Settings, new Keynova.Application.Ai.ApiKeyResolver(Settings, new FakeSecretStore(), new FakeKeyCommandRunner(), new FakeKeePassXC()), AiClient),
        Clipboard,
        new FakeSettingsWindow());

    public FakeClipboard Clipboard { get; } = new();

    public Keynova.Application.Storage.InMemoryUsageStore Usage { get; } = new();

    public Keynova.Application.Storage.InMemoryAliasStore Aliases { get; } = new();

    public FakeHotkeyService Hotkeys { get; } = new();

    public ApplicationShortcutManager Shortcuts { get; }

    public InMemorySettingsService Settings { get; } = new();

    public FakeCommand Command { get; }

    public ApplicationCatalog Catalog { get; }

    public LauncherViewModel ViewModel { get; }

    public LauncherWindow Window { get; }

    public int HideRequests { get; private set; }

    public IInputElement? Focused => Window.FocusManager?.GetFocusedElement();

    public static void Pump()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Re-discovers applications in the background, then lets the UI apply the new index.</summary>
    public void Reindex(IReadOnlyList<AppEntry> apps)
    {
        Discovery.Apps = apps;
        Catalog.RefreshAsync().GetAwaiter().GetResult();
        Pump();
    }

    public void Type(string text)
    {
        Window.KeyTextInput(text);
        Pump();
    }

    public void Press(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        Window.KeyPressQwerty(key, modifiers);
        Window.KeyReleaseQwerty(key, modifiers);
        Pump();
    }

    public static void UseTheme(ThemeVariant variant)
    {
        Avalonia.Application.Current!.RequestedThemeVariant = variant;
        Pump();
    }

    public void Dispose()
    {
        Window.Close();
        ViewModel.Dispose();
        Shortcuts.Dispose();
        Catalog.Dispose();
        Pump();
    }

    private sealed class NoIcons : IIconCache
    {
        public IImage? TryGet(AppEntry app) => null;

        public void Request(AppEntry app, Action<IImage> loaded)
        {
        }

        public Task PreloadAsync(IReadOnlyList<AppEntry> apps, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
