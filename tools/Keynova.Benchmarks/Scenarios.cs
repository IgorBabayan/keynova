using System.Diagnostics;
using System.Globalization;
using Keynova.Application.Catalog;
using Keynova.Application.Commands;
using Keynova.Application.Search;
using Keynova.Application.Settings;
using KeynovaApp = Keynova.Desktop.Program;
using Keynova.Domain.Applications;
using Keynova.Infrastructure;
using Keynova.Infrastructure.Storage;
using Keynova.Platform.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.Benchmarks;

/// <summary>
/// One measurement in this process, written to <paramref name="output"/> as "key=milliseconds" lines. The cold
/// scenarios are only meaningful as the first work a fresh process does, so <see cref="Cli"/> runs each in a new one.
/// </summary>
internal static class Scenarios
{
    public const int SyntheticAppCount = 2000;

    public const string FirstKeystroke = "s";

    /// <summary>A user typing a few things the launcher answers: apps, commands and each kind of inline result.</summary>
    public static readonly string[] TypingSequence =
    [
        "v", "vi", "vis", "visu", "visua", "visual",
        "s", "se", "set", "sett", "setti", "settings",
        "1", "12", "12 ", "12 k", "12 km", "12 km ", "12 km t", "12 km to", "12 km to m", "12 km to mi",
        "2", "2+", "2+2", "2+2*", "2+2*3",
        "#", "#f", "#ff", "#ff8", "#ff88", "#ff880", "#ff8800",
        "k", "ki", "kil", "kill",
    ];

    public static readonly string[] Names = ["host", "index", "first-keystroke", "typing"];

    public static int Run(string name, TextWriter output)
    {
        switch (name)
        {
            case "host":
                Host(output);
                return 0;
            case "index":
                Index(output);
                return 0;
            case "first-keystroke":
                FirstKeystrokeScenario(output);
                return 0;
            case "typing":
                Typing(output);
                return 0;
            default:
                return -1;
        }
    }

    /// <summary>Process start (runtime start-up included) until the host is built and started.</summary>
    private static void Host(TextWriter output)
    {
        using var temp = new TempHome();
        using var host = KeynovaApp.BuildHost([], temp.Paths);
        host.Start();
        var elapsed = DateTime.Now - Process.GetCurrentProcess().StartTime;
        Write(output, "host.ms", elapsed.TotalMilliseconds);
    }

    /// <summary>The first index build: 2,000 apps plus every built-in command, on cold code.</summary>
    private static void Index(TextWriter output)
    {
        using var temp = new TempHome();
        using var host = StartHost(temp);
        var catalog = CreateCatalog(host.Services);
        var started = Stopwatch.GetTimestamp();
        catalog.RefreshAsync().GetAwaiter().GetResult();
        Write(output, "index.ms", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    /// <summary>The first query the launcher answers: search plus every inline provider, on cold code.</summary>
    private static void FirstKeystrokeScenario(TextWriter output)
    {
        using var temp = new TempHome();
        using var host = StartHost(temp);
        var catalog = CreateCatalog(host.Services);
        catalog.RefreshAsync().GetAwaiter().GetResult();
        var inline = host.Services.GetRequiredService<InlineResultService>();

        var started = Stopwatch.GetTimestamp();
        Answer(catalog, inline, FirstKeystroke);
        Write(output, "first-keystroke.ms", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    /// <summary>Warm typing: every keystroke of <see cref="TypingSequence"/> several times, p50 and p95.</summary>
    private static void Typing(TextWriter output)
    {
        using var temp = new TempHome();
        using var host = StartHost(temp);
        var catalog = CreateCatalog(host.Services);
        catalog.RefreshAsync().GetAwaiter().GetResult();
        var inline = host.Services.GetRequiredService<InlineResultService>();

        // Warm-up lets tiered compilation settle, as it has after a minute of real use.
        for (var round = 0; round < 30; round++)
        {
            foreach (var query in TypingSequence)
            {
                Answer(catalog, inline, query);
            }
        }

        var timings = new List<double>(TypingSequence.Length * 20);
        for (var round = 0; round < 20; round++)
        {
            foreach (var query in TypingSequence)
            {
                var started = Stopwatch.GetTimestamp();
                Answer(catalog, inline, query);
                timings.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
        }

        Write(output, "keystroke.p50.ms", Stats.Percentile(timings, 50));
        Write(output, "keystroke.p95.ms", Stats.Percentile(timings, 95));
    }

    /// <summary>A started host with storage open, as the app has it once start-up indexing has run (Program.StartIndexingAsync).</summary>
    private static IHost StartHost(TempHome temp)
    {
        var host = KeynovaApp.BuildHost([], temp.Paths);
        host.Start();
        host.Services.GetRequiredService<KeynovaDatabase>().InitializeAsync().GetAwaiter().GetResult();
        return host;
    }

    /// <summary>What the launcher does for each keystroke (LauncherViewModel: search with its result limit, then inline results).</summary>
    private static int Answer(ApplicationCatalog catalog, InlineResultService inline, string query)
    {
        var hits = catalog.Index.Search(query, 60);
        var results = inline.GetResults(query);
        return hits.Count + results.Top.Count + results.Fallback.Count;
    }

    /// <summary>The real catalog and command registry, with synthetic installed apps so every OS indexes the same.</summary>
    private static ApplicationCatalog CreateCatalog(IServiceProvider services) => new(
        new SyntheticApplications(SyntheticAppCount),
        services.GetRequiredService<ICommandRegistry>(),
        services.GetRequiredService<ISettingsService>(),
        new CatalogRefresher(),
        NullLogger<ApplicationCatalog>.Instance);

    private static void Write(TextWriter output, string key, double milliseconds) =>
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{key}={milliseconds:R}"));

    private sealed class TempHome : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "keynova-bench-" + Guid.NewGuid().ToString("N"));

        public TempHome() =>
            Paths = new AppPaths(Path.Combine(_root, "config"), Path.Combine(_root, "data"), Path.Combine(_root, "logs"));

        public AppPaths Paths { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}

/// <summary>Deterministic app names built from common words, so fuzzy matching does realistic work.</summary>
internal sealed class SyntheticApplications(int count) : IApplicationDiscoveryService
{
    private static readonly string[] Vendors = ["Adobe", "Microsoft", "Google", "Mozilla", "JetBrains", "Apple", "Gnome", "KDE", "Valve", "Oracle"];

    private static readonly string[] Products = ["Studio", "Code", "Visual", "Photo", "Music", "Video", "Terminal", "Office", "Notes", "Mail", "Calendar", "Settings", "Player", "Viewer", "Editor", "Manager", "Monitor", "Browser", "Recorder", "Designer"];

    private static readonly string[] Editions = ["", "Pro", "Lite", "Community", "Beta", "Preview", "2026", "Classic", "Portable", "Server"];

    public event EventHandler? ApplicationsChanged
    {
        add { }
        remove { }
    }

    public Task<IReadOnlyList<AppEntry>> DiscoverAsync(IReadOnlyList<string> additionalDirectories, CancellationToken cancellationToken) =>
        Task.FromResult(Create(count));

    public static IReadOnlyList<AppEntry> Create(int count)
    {
        var apps = new AppEntry[count];
        for (var i = 0; i < count; i++)
        {
            var name = $"{Vendors[i % Vendors.Length]} {Products[i / Vendors.Length % Products.Length]} {Editions[i / (Vendors.Length * Products.Length) % Editions.Length]}".TrimEnd();
            if (i >= Vendors.Length * Products.Length * Editions.Length)
            {
                name += " " + (i / (Vendors.Length * Products.Length * Editions.Length) + 1).ToString(CultureInfo.InvariantCulture);
            }

            apps[i] = new AppEntry
            {
                Id = "bench:" + i.ToString(CultureInfo.InvariantCulture),
                DisplayName = name,
                LaunchTarget = "/opt/bench/" + i.ToString(CultureInfo.InvariantCulture),
                Keywords = [Products[i % Products.Length].ToLowerInvariant()],
                Source = ApplicationSource.Manual,
            };
        }

        return apps;
    }
}
