using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Keynova.Application.Storage;
using Keynova.Domain.Applications;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Keynova.Infrastructure.Storage;

/// <summary>
/// Local SQLite storage. EF Core owns the schema (<see cref="KeynovaDbContext"/> and its migrations) but is
/// only loaded when the schema is behind: first run or an upgrade. Everyday startups check the last applied
/// migration with one query and read and write through Microsoft.Data.Sqlite directly, which keeps opening
/// the database around 50 ms instead of a second and keeps EF Core out of memory.
/// Reads are served from in-memory snapshots (nothing touches the disk per keystroke); writes go through one
/// background queue, batched into a transaction, so the UI never waits for disk. A corrupted database is
/// moved aside and recreated, like a corrupted settings file.
/// </summary>
public sealed class KeynovaDatabase : IUsageStore, IAliasStore, IApplicationCache, IAsyncDisposable, IDisposable
{
    public const string FileName = "keynova.db";

    /// <summary>The newest migration in this build. A test keeps it in step with the migrations folder.</summary>
    public const string LatestMigration = "20261210065941_InitialCreate";

    private const char KeywordSeparator = '\u001F';

    // EF Core's SQLite format for DateTime, so rows written here and by EF read back the same way.
    private const string DateFormat = "yyyy-MM-dd HH:mm:ss.FFFFFFF";

    private readonly string _path;
    private readonly string _connectionString;
    private readonly ILogger<KeynovaDatabase> _logger;
    private readonly Channel<PendingWrite> _writes = Channel.CreateUnbounded<PendingWrite>(new UnboundedChannelOptions { SingleReader = true });
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _gate = new();
    private readonly Task _writer;
    private SqliteConnection? _connection;
    private Dictionary<string, UsageStats> _usage = new(StringComparer.Ordinal);
    private Dictionary<string, string> _aliases = new(StringComparer.Ordinal);
    private int _initializing;
    private int _disposed;

    public KeynovaDatabase(AppPaths paths, ILogger<KeynovaDatabase> logger)
        : this(Path.Combine(paths.DataDirectory, FileName), logger)
    {
    }

    public KeynovaDatabase(string path, ILogger<KeynovaDatabase> logger)
    {
        _path = path;
        _logger = logger;
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = true }.ToString();
        _writer = Task.Run(ProcessWritesAsync);
    }

    event EventHandler? IUsageStore.Changed
    {
        add => UsageChanged += value;
        remove => UsageChanged -= value;
    }

    event EventHandler? IAliasStore.Changed
    {
        add => AliasesChanged += value;
        remove => AliasesChanged -= value;
    }

    public event EventHandler? UsageChanged;

    public event EventHandler? AliasesChanged;

    public string FilePath => _path;

    /// <summary>Completes once the schema is current and the snapshots are loaded.</summary>
    public Task Ready => _ready.Task;

    /// <summary>True when this session had to run EF Core migrations (first run or upgrade).</summary>
    public bool MigrationsApplied { get; private set; }

    IReadOnlyDictionary<string, UsageStats> IUsageStore.Snapshot => _usage;

    IReadOnlyDictionary<string, string> IAliasStore.Snapshot => _aliases;

    /// <summary>Brings the schema up to date and loads usage and aliases into memory. Safe to call more than once.</summary>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _initializing, 1) != 0)
        {
            await _ready.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            try
            {
                await OpenAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode is 11 or 26)
            {
                // SQLITE_CORRUPT / SQLITE_NOTADB: keep the damaged file for inspection and start fresh.
                await CloseConnectionAsync().ConfigureAwait(false);
                var backup = $"{_path}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmss}";
                File.Move(_path, backup, overwrite: true);
                _logger.LogWarning(ex, "Database was corrupted; moved it to {Backup} and created a new one", backup);
                await OpenAsync(cancellationToken).ConfigureAwait(false);
            }

            _logger.LogInformation(
                "Database ready in {Elapsed:F0} ms{Migrated}",
                System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                MigrationsApplied ? " (schema updated)" : string.Empty);
            _ready.TrySetResult();
        }
        catch (Exception ex)
        {
            await CloseConnectionAsync().ConfigureAwait(false);
            _logger.LogError(ex, "Database could not be opened; usage history and aliases are kept for this session only");
            _ready.TrySetException(ex);
            throw;
        }

        UsageChanged?.Invoke(this, EventArgs.Empty);
        AliasesChanged?.Invoke(this, EventArgs.Empty);
    }

    // ── Usage ─────────────────────────────────────────────────────────────────

    public void Record(string itemId, DateTimeOffset when)
    {
        UsageStats updated;
        lock (_gate)
        {
            var next = new Dictionary<string, UsageStats>(_usage, StringComparer.Ordinal);
            updated = new UsageStats((next.TryGetValue(itemId, out var current) ? current.Count : 0) + 1, when);
            next[itemId] = updated;
            _usage = next;
        }

        Enqueue(new PendingWrite(connection => Execute(
            connection,
            "INSERT INTO Usage (ItemId, Count, LastUsedUtc) VALUES ($id, 1, $when) "
            + "ON CONFLICT(ItemId) DO UPDATE SET Count = Count + 1, LastUsedUtc = excluded.LastUsedUtc;",
            ("$id", itemId),
            ("$when", FormatDate(when)))));
        UsageChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _usage = new Dictionary<string, UsageStats>(StringComparer.Ordinal);
        }

        await EnqueueAndWaitAsync(connection => Execute(connection, "DELETE FROM Usage;"), cancellationToken).ConfigureAwait(false);
        UsageChanged?.Invoke(this, EventArgs.Empty);
    }

    // ── Aliases ───────────────────────────────────────────────────────────────

    public async Task SetAsync(string itemId, string? alias, CancellationToken cancellationToken = default)
    {
        var normalized = UsageRanking.NormalizeAlias(alias);
        Dictionary<string, string> previous;
        lock (_gate)
        {
            if (normalized is not null && _aliases.Any(p => p.Key != itemId && p.Value == normalized))
            {
                throw new InvalidOperationException($"\"{normalized}\" is already used as an alias.");
            }

            previous = _aliases;
            var next = new Dictionary<string, string>(_aliases, StringComparer.Ordinal);
            if (normalized is null)
            {
                next.Remove(itemId);
            }
            else
            {
                next[itemId] = normalized;
            }

            _aliases = next;
        }

        try
        {
            await EnqueueAndWaitAsync(connection =>
            {
                Execute(connection, "DELETE FROM Aliases WHERE ItemId = $id;", ("$id", itemId));
                if (normalized is not null)
                {
                    Execute(connection, "INSERT INTO Aliases (ItemId, Alias) VALUES ($id, $alias);", ("$id", itemId), ("$alias", normalized));
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException)
        {
            // The database refused it: the session must not show an alias that was never saved.
            lock (_gate)
            {
                var restored = new Dictionary<string, string>(_aliases, StringComparer.Ordinal);
                if (previous.TryGetValue(itemId, out var old))
                {
                    restored[itemId] = old;
                }
                else
                {
                    restored.Remove(itemId);
                }

                _aliases = restored;
            }

            throw;
        }
        AliasesChanged?.Invoke(this, EventArgs.Empty);
    }

    // ── Application cache ─────────────────────────────────────────────────────

    public async Task<IReadOnlyList<AppEntry>> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _ready.Task.WaitAsync(cancellationToken).ConfigureAwait(false);

        // A separate pooled connection: the writer owns the long-lived one.
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, DisplayName, LaunchTarget, ExecutablePath, Arguments, WorkingDirectory, Description, "
            + "IconPath, IconIndex, Keywords, Source FROM CachedApplications ORDER BY \"Order\";";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var entries = new List<AppEntry>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var keywords = reader.GetString(9);
            entries.Add(new AppEntry
            {
                Id = reader.GetString(0),
                DisplayName = reader.GetString(1),
                LaunchTarget = reader.GetString(2),
                ExecutablePath = NullableString(reader, 3),
                Arguments = NullableString(reader, 4),
                WorkingDirectory = NullableString(reader, 5),
                Description = NullableString(reader, 6),
                IconPath = NullableString(reader, 7),
                IconIndex = reader.GetInt32(8),
                Keywords = keywords.Length == 0 ? [] : keywords.Split(KeywordSeparator),
                Source = (ApplicationSource)reader.GetInt32(10),
            });
        }

        return entries;
    }

    public Task SaveAsync(IReadOnlyList<AppEntry> applications, CancellationToken cancellationToken = default) =>
        EnqueueAndWaitAsync(connection =>
        {
            Execute(connection, "DELETE FROM CachedApplications;");
            using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO CachedApplications (Id, \"Order\", DisplayName, LaunchTarget, ExecutablePath, Arguments, "
                + "WorkingDirectory, Description, IconPath, IconIndex, Keywords, Source) VALUES "
                + "($id, $order, $name, $target, $exe, $args, $dir, $desc, $icon, $iconIndex, $keywords, $source);";
            var parameters = new[] { "$id", "$order", "$name", "$target", "$exe", "$args", "$dir", "$desc", "$icon", "$iconIndex", "$keywords", "$source" }
                .Select(name => command.Parameters.Add(new SqliteParameter { ParameterName = name }))
                .ToArray();
            command.Prepare();

            // One prepared statement reused for every row; the batch transaction makes this a single disk write.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var order = 0;
            foreach (var app in applications)
            {
                if (!seen.Add(app.Id))
                {
                    continue;
                }

                parameters[0].Value = app.Id;
                parameters[1].Value = order++;
                parameters[2].Value = app.DisplayName;
                parameters[3].Value = app.LaunchTarget;
                parameters[4].Value = (object?)app.ExecutablePath ?? DBNull.Value;
                parameters[5].Value = (object?)app.Arguments ?? DBNull.Value;
                parameters[6].Value = (object?)app.WorkingDirectory ?? DBNull.Value;
                parameters[7].Value = (object?)app.Description ?? DBNull.Value;
                parameters[8].Value = (object?)app.IconPath ?? DBNull.Value;
                parameters[9].Value = app.IconIndex;
                parameters[10].Value = string.Join(KeywordSeparator, app.Keywords);
                parameters[11].Value = (int)app.Source;
                command.ExecuteNonQuery();
            }
        }, cancellationToken);

    // ── Lifetime ──────────────────────────────────────────────────────────────

    /// <summary>Finishes queued writes, then closes the database.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _writes.Writer.TryComplete();
        try
        {
            await _writer.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _logger.LogWarning("Pending database writes did not finish before shutdown");
        }

        await CloseConnectionAsync().ConfigureAwait(false);
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    private async Task OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        _connection = connection;
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        // Also the first read of the file, so a damaged database fails here (SQLITE_NOTADB).
        Execute(connection, "PRAGMA journal_mode=WAL;");

        if (!string.Equals(ReadAppliedMigration(connection), LatestMigration, StringComparison.Ordinal))
        {
            await SchemaMigrator.MigrateAsync(_connectionString, cancellationToken).ConfigureAwait(false);
            MigrationsApplied = true;
        }

        var usage = new Dictionary<string, UsageStats>(StringComparer.Ordinal);
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT ItemId, Count, LastUsedUtc FROM Usage;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var lastUsed = DateTime.SpecifyKind(DateTime.Parse(reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.None), DateTimeKind.Utc);
                usage[reader.GetString(0)] = new UsageStats(reader.GetInt32(1), new DateTimeOffset(lastUsed));
            }
        }

        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT ItemId, Alias FROM Aliases;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                aliases[reader.GetString(0)] = reader.GetString(1);
            }
        }

        lock (_gate)
        {
            // Merge: anything recorded before the database was ready stays counted.
            foreach (var (id, early) in _usage)
            {
                usage[id] = usage.TryGetValue(id, out var stored)
                    ? new UsageStats(stored.Count + early.Count, early.LastUsed > stored.LastUsed ? early.LastUsed : stored.LastUsed)
                    : early;
            }

            _usage = usage;
            _aliases = aliases;
        }
    }

    private static string? ReadAppliedMigration(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name = '__EFMigrationsHistory';";
        if (command.ExecuteScalar() is null)
        {
            return null;
        }

        command.CommandText = "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId DESC LIMIT 1;";
        return command.ExecuteScalar() as string;
    }

    private async Task CloseConnectionAsync()
    {
        var connection = Interlocked.Exchange(ref _connection, null);
        if (connection is not null)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }

        SqliteConnection.ClearAllPools();
    }

    private void Enqueue(PendingWrite write)
    {
        if (!_writes.Writer.TryWrite(write))
        {
            write.Completion?.TrySetResult();
            _logger.LogWarning("A database write was dropped because Keynova is shutting down");
        }
    }

    private Task EnqueueAndWaitAsync(Action<SqliteConnection> write, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(new PendingWrite(write, completion));
        return completion.Task.WaitAsync(cancellationToken);
    }

    private async Task ProcessWritesAsync()
    {
        var available = true;
        try
        {
            await _ready.Task.ConfigureAwait(false);
        }
        catch
        {
            available = false;
        }

        var batch = new List<PendingWrite>();
        while (await _writes.Reader.WaitToReadAsync().ConfigureAwait(false))
        {
            while (_writes.Reader.TryRead(out var write))
            {
                batch.Add(write);
            }

            var connection = _connection;
            if (!available || connection is null)
            {
                // Without a database the in-memory snapshots still serve this session; nobody waits forever.
                foreach (var write in batch)
                {
                    write.Completion?.TrySetResult();
                }
            }
            else
            {
                WriteBatch(connection, batch);
            }

            batch.Clear();
        }
    }

    private void WriteBatch(SqliteConnection connection, List<PendingWrite> batch)
    {
        try
        {
            using (var transaction = connection.BeginTransaction())
            {
                foreach (var write in batch)
                {
                    write.Apply(connection);
                }

                transaction.Commit();
            }

            foreach (var write in batch)
            {
                write.Completion?.TrySetResult();
            }

            return;
        }
        catch (Exception ex) when (batch.Count > 1)
        {
            _logger.LogDebug(ex, "A batched database write failed; retrying the writes one by one");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "A database write failed");
            batch[0].Completion?.TrySetException(ex);
            return;
        }

        foreach (var write in batch)
        {
            try
            {
                using var transaction = connection.BeginTransaction();
                write.Apply(connection);
                transaction.Commit();
                write.Completion?.TrySetResult();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "A database write failed");
                write.Completion?.TrySetException(ex);
            }
        }
    }

    private static void Execute(SqliteConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
    }

    private static string FormatDate(DateTimeOffset value) => value.UtcDateTime.ToString(DateFormat, CultureInfo.InvariantCulture);

    private static string? NullableString(SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private sealed record PendingWrite(Action<SqliteConnection> Apply, TaskCompletionSource? Completion = null);

    /// <summary>
    /// The only place EF Core runs. Kept in its own class and method so its assemblies load (and its code is
    /// compiled) only when a migration is actually needed.
    /// </summary>
    private static class SchemaMigrator
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static async Task MigrateAsync(string connectionString, CancellationToken cancellationToken)
        {
            var options = new DbContextOptionsBuilder<KeynovaDbContext>()
                .UseSqlite(connectionString)
                .Options;
            await using var db = new KeynovaDbContext(options);
            await db.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
