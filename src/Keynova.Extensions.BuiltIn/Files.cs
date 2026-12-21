using Keynova.Application.Settings;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.Extensions.BuiltIn;

internal static class FileItems
{
    public static ListItem Create(string path, bool isDirectory, IShellService shell, IClipboardService clipboard, string? home)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        if (name.Length == 0)
        {
            name = path;
        }

        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path));
        var actions = new List<ItemAction>
        {
            new("open", isDirectory ? "Open Folder" : "Open File", isDirectory ? "folder" : "file", ct => Results.FromLaunch(shell.OpenPathAsync(path, ct))),
        };
        if (!isDirectory || parent is not null)
        {
            actions.Add(new ItemAction("reveal", "Show in Folder", "folder", ct => Results.FromLaunch(shell.RevealPathAsync(path, ct))));
        }

        actions.Add(new ItemAction("copy-path", "Copy Path", "copy", ct => Results.CopyAsync(clipboard, path, ct)));
        actions.Add(new ItemAction("copy-name", "Copy Name", "copy", ct => Results.CopyAsync(clipboard, name, ct)));
        return new ListItem
        {
            Id = "path:" + path,
            Title = name,
            Subtitle = parent is null ? null : Abbreviate(parent, home),
            IconKey = isDirectory ? "folder" : "file",
            Accessory = isDirectory ? "Folder" : null,
            Actions = actions,
            PreviewPath = path,
        };
    }

    /// <summary>Shows the home folder as "~".</summary>
    public static string Abbreviate(string path, string? home)
    {
        home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 0 && path.StartsWith(home, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            && (path.Length == home.Length || path[home.Length] is '/' or '\\'))
        {
            return "~" + path[home.Length..];
        }

        return path;
    }
}

/// <summary>
/// In-memory index of file and folder names under the search folders. Built in the background the first time
/// it is needed, searched without touching the disk, and dropped when it hasn't been used for a while.
/// </summary>
public sealed class FileIndex : IDisposable
{
    public const int MaxEntries = 200_000;
    public const int MaxDepth = 8;

    /// <summary>Folders that are huge and never what people look for.</summary>
    public static readonly IReadOnlySet<string> SkippedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", ".git", ".svn", ".hg", "__pycache__", ".cache", ".gradle", ".m2", ".nuget", "obj",
        ".venv", "venv", "$RECYCLE.BIN", "System Volume Information", ".Trash", "Library",
    };

    private readonly ISettingsService _settings;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private Task<Snapshot>? _building;
    private FileSearchSettings? _buildingSettings;
    private Snapshot? _snapshot;
    private ITimer? _releaseTimer;

    public FileIndex(ISettingsService settings, ILogger<FileIndex>? logger = null, TimeProvider? time = null)
    {
        _settings = settings;
        _logger = logger ?? NullLogger<FileIndex>.Instance;
        _time = time ?? TimeProvider.System;
        _settings.Changed += OnSettingsChanged;
    }

    /// <summary>How old an index may be before the next use rebuilds it in the background.</summary>
    public static TimeSpan RefreshAfter { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>How long an unused index stays in memory.</summary>
    public static TimeSpan ReleaseAfter { get; set; } = TimeSpan.FromMinutes(5);

    public bool IsLoaded => Volatile.Read(ref _snapshot) is not null;

    public int Count => Volatile.Read(ref _snapshot)?.Entries.Length ?? 0;

    public IReadOnlyList<string> Roots() => ResolveRoots(_settings.Current.FileSearch);

    public static IReadOnlyList<string> ResolveRoots(FileSearchSettings settings)
    {
        if (settings.Folders.Count > 0)
        {
            return settings.Folders.Where(Directory.Exists).ToArray();
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return home.Length > 0 && Directory.Exists(home) ? [home] : [];
    }

    /// <summary>Returns the current index, building it first when there is none. Stale indexes are refreshed in the background.</summary>
    public Task<Snapshot> GetAsync()
    {
        lock (_gate)
        {
            _releaseTimer?.Dispose();
            _releaseTimer = null;
            var current = _snapshot;
            if (current is not null)
            {
                if (_time.GetUtcNow() - current.BuiltAt > RefreshAfter && _building is null)
                {
                    StartBuild();
                }

                return Task.FromResult(current);
            }

            return _building ?? StartBuild();
        }
    }

    /// <summary>Schedules the index to be dropped once it has not been used for <see cref="ReleaseAfter"/>.</summary>
    public void ScheduleRelease()
    {
        lock (_gate)
        {
            _releaseTimer?.Dispose();
            _releaseTimer = _time.CreateTimer(_ => Release(), null, ReleaseAfter, Timeout.InfiniteTimeSpan);
        }
    }

    public void Release()
    {
        lock (_gate)
        {
            _releaseTimer?.Dispose();
            _releaseTimer = null;
            _snapshot = null;
        }
    }

    public void Dispose()
    {
        _settings.Changed -= OnSettingsChanged;
        Release();
    }

    private Task<Snapshot> StartBuild()
    {
        var settings = _settings.Current.FileSearch;
        Task<Snapshot>? task = null;
        task = Task.Run(() =>
        {
            var snapshot = Build(ResolveRoots(settings), settings.IncludeHidden) with { Settings = settings };
            lock (_gate)
            {
                // Stored here, not in a continuation, so a settings change can never slip in between.
                if (ReferenceEquals(_building, task))
                {
                    _building = null;
                    _buildingSettings = null;
                    _snapshot = snapshot;
                }
            }

            return snapshot;
        });
        _building = task;
        _buildingSettings = settings;
        return task;
    }

    private Snapshot Build(IReadOnlyList<string> roots, bool includeHidden)
    {
        var started = _time.GetTimestamp();
        var entries = new List<Entry>(4096);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false,
            AttributesToSkip = includeHidden ? FileAttributes.System : FileAttributes.System | FileAttributes.Hidden,
        };

        var pending = new Queue<(string Path, int Depth)>(roots.Select(r => (r, 0)));
        while (pending.Count > 0 && entries.Count < MaxEntries)
        {
            var (folder, depth) = pending.Dequeue();
            try
            {
                foreach (var info in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options))
                {
                    var isDirectory = (info.Attributes & FileAttributes.Directory) != 0;
                    if (!includeHidden && info.Name.StartsWith('.'))
                    {
                        continue;
                    }

                    if (isDirectory && SkippedFolders.Contains(info.Name))
                    {
                        continue;
                    }

                    entries.Add(new Entry(info.FullName, info.FullName.Length - info.Name.Length, isDirectory));
                    if (isDirectory && depth + 1 < MaxDepth && (info.Attributes & FileAttributes.ReparsePoint) == 0)
                    {
                        pending.Enqueue((info.FullName, depth + 1));
                    }

                    if (entries.Count >= MaxEntries)
                    {
                        break;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
            }
        }

        _logger.LogInformation("Indexed {Count} files and folders in {Elapsed:F0} ms", entries.Count, _time.GetElapsedTime(started).TotalMilliseconds);
        return new Snapshot(entries.ToArray(), _time.GetUtcNow());
    }

    private void OnSettingsChanged(object? sender, KeynovaSettings settings)
    {
        lock (_gate)
        {
            if (Differs(_snapshot?.Settings, settings.FileSearch) || Differs(_buildingSettings, settings.FileSearch))
            {
                _snapshot = null;
                _building = null;
                _buildingSettings = null;
            }
        }
    }

    // Settings are normalized into new instances on every change: compare what matters.
    private static bool Differs(FileSearchSettings? built, FileSearchSettings current) =>
        built is not null && (built.IncludeHidden != current.IncludeHidden || !built.Folders.SequenceEqual(current.Folders));

    public readonly record struct Entry(string Path, int NameStart, bool IsDirectory)
    {
        public ReadOnlySpan<char> Name => Path.AsSpan(NameStart);
    }

    public sealed record Snapshot(Entry[] Entries, DateTimeOffset BuiltAt)
    {
        internal FileSearchSettings? Settings { get; init; }

        /// <summary>
        /// Matches every word of <paramref name="query"/> against the names. Exact names first, then names
        /// starting with the text, then word starts, then anywhere; shorter names win ties.
        /// </summary>
        public IReadOnlyList<Entry> Search(string query, int limit, CancellationToken cancellationToken)
        {
            var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (words.Length == 0)
            {
                return [];
            }

            // Only the best `limit` are kept, in order, so a short text matching half the index is neither
            // collected nor sorted: most matches fail one comparison against the current last place.
            var best = new List<(int Score, int Index)>(Math.Clamp(limit, 0, 64) + 1);
            for (var i = 0; i < Entries.Length; i++)
            {
                if ((i & 0x3FFF) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var name = Entries[i].Name;
                var score = Score(name, words[0], query);
                for (var w = 1; w < words.Length && score > 0; w++)
                {
                    if (name.IndexOf(words[w], StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        score = 0;
                    }
                }

                if (score <= 0 || limit <= 0)
                {
                    continue;
                }

                var candidate = (Score: score - Math.Min(name.Length, 99), Index: i);
                if (best.Count == limit && !Better(candidate, best[^1]))
                {
                    continue;
                }

                var at = best.Count;
                while (at > 0 && Better(candidate, best[at - 1]))
                {
                    at--;
                }

                best.Insert(at, candidate);
                if (best.Count > limit)
                {
                    best.RemoveAt(limit);
                }
            }

            var result = new Entry[best.Count];
            for (var i = 0; i < result.Length; i++)
            {
                result[i] = Entries[best[i].Index];
            }

            return result;
        }

        /// <summary>Higher score first, then the shorter path, then the order they were found in.</summary>
        private bool Better((int Score, int Index) a, (int Score, int Index) b)
        {
            if (a.Score != b.Score)
            {
                return a.Score > b.Score;
            }

            var byLength = Entries[a.Index].Path.Length - Entries[b.Index].Path.Length;
            return byLength != 0 ? byLength < 0 : a.Index < b.Index;
        }

        private static int Score(ReadOnlySpan<char> name, string word, string query)
        {
            if (name.Equals(query.AsSpan().Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return 1000;
            }

            var index = name.IndexOf(word, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                return 0;
            }

            if (index == 0)
            {
                return 800;
            }

            return name[index - 1] is ' ' or '-' or '_' or '.' ? 600 : 400;
        }
    }
}

/// <summary>Finds files and folders by name; with nothing typed it lists the usual folders.</summary>
public sealed class SearchFilesCommand(FileIndex index, IShellService shell, IClipboardService clipboard) : IListCommand
{
    public const string CommandId = "keynova.search-files";
    public const int ResultLimit = 50;

    public string Id => CommandId;

    public string Title => "Search Files";

    public string? Subtitle => "Files and folders";

    public IReadOnlyList<string> Keywords { get; } = ["find", "files", "folders", "open folder", "documents", "downloads"];

    public string IconKey => "file-search";

    public bool HidesLauncher => false;

    public string Placeholder => "Search files and folders by name…";

    public string EmptyMessage => index.Roots().Count == 0 ? "No folders to search. Add one in Settings → Extensions." : "No files or folders with that name.";

    public Task<CommandResult> ExecuteAsync(CancellationToken cancellationToken) =>
        Task.FromResult(CommandResult.Failed("Search Files opens in the launcher."));

    public ValueTask<IReadOnlyList<ListSection>> SearchAsync(string query, CancellationToken cancellationToken)
    {
        var loading = index.GetAsync();
        if (string.IsNullOrWhiteSpace(query))
        {
            return ValueTask.FromResult<IReadOnlyList<ListSection>>([new ListSection("Folders", KnownFolders())]);
        }

        return new ValueTask<IReadOnlyList<ListSection>>(SearchCoreAsync(loading, query.Trim(), cancellationToken));
    }

    public void OnClosed() => index.ScheduleRelease();

    private async Task<IReadOnlyList<ListSection>> SearchCoreAsync(Task<FileIndex.Snapshot> loading, string query, CancellationToken cancellationToken)
    {
        var snapshot = await loading.WaitAsync(cancellationToken).ConfigureAwait(false);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var matches = await Task.Run(() => snapshot.Search(query, ResultLimit, cancellationToken), cancellationToken).ConfigureAwait(false);
        var folders = matches.Where(m => m.IsDirectory).Select(m => FileItems.Create(m.Path, true, shell, clipboard, home)).ToArray();
        var files = matches.Where(m => !m.IsDirectory).Select(m => FileItems.Create(m.Path, false, shell, clipboard, home)).ToArray();
        var sections = new List<ListSection>(2);
        if (files.Length > 0)
        {
            sections.Add(new ListSection("Files", files));
        }

        if (folders.Length > 0)
        {
            sections.Add(new ListSection("Folders", folders));
        }

        return sections;
    }

    private IReadOnlyList<ListItem> KnownFolders()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var candidates = new List<string>();
        if (home.Length > 0)
        {
            candidates.Add(home);
            candidates.Add(Path.Combine(home, "Downloads"));
        }

        candidates.Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        candidates.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        candidates.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
        candidates.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
        candidates.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
        candidates.AddRange(index.Roots());
        return candidates
            .Where(p => p.Length > 0 && Directory.Exists(p))
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .Select(p => FileItems.Create(p, true, shell, clipboard, home))
            .ToArray();
    }
}

/// <summary>
/// Shows files and folders whose names match in the main search, under the applications and commands. It shares
/// Search Files' index and never searches on the UI thread.
/// </summary>
public sealed class FileResultProvider(FileIndex index, IShellService shell, IClipboardService clipboard, ISettingsService settings) : IDeferredResultProvider
{
    public const string ProviderId = "keynova.files-in-search";

    /// <summary>Few enough to leave the applications and commands in view.</summary>
    public const int ResultLimit = 6;

    /// <summary>One letter matches most of the index and says nothing about what is wanted.</summary>
    public const int MinQueryLength = 2;

    private static readonly Task<IReadOnlyList<ListItem>> Nothing = Task.FromResult<IReadOnlyList<ListItem>>([]);

    public string Id => ProviderId;

    public string Title => "Files";

    public bool IsEnabled
    {
        get
        {
            var current = settings.Current;
            return current.FileSearch.ShowInMainSearch && !current.DisabledCommands.Contains(SearchFilesCommand.CommandId, StringComparer.Ordinal);
        }
    }

    public Task<IReadOnlyList<ListItem>> SearchAsync(string query, CancellationToken cancellationToken)
    {
        query = query.Trim();
        return query.Length < MinQueryLength ? Nothing : SearchCoreAsync(index.GetAsync(), query, cancellationToken);
    }

    public void OnClosed() => index.ScheduleRelease();

    private async Task<IReadOnlyList<ListItem>> SearchCoreAsync(Task<FileIndex.Snapshot> loading, string query, CancellationToken cancellationToken)
    {
        var snapshot = await loading.WaitAsync(cancellationToken).ConfigureAwait(false);
        var matches = await Task.Run(() => snapshot.Search(query, ResultLimit, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (matches.Count == 0)
        {
            return [];
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var items = new ListItem[matches.Count];
        for (var i = 0; i < items.Length; i++)
        {
            items[i] = FileItems.Create(matches[i].Path, matches[i].IsDirectory, shell, clipboard, home);
        }

        return items;
    }
}
