using Microsoft.Data.Sqlite;

namespace Keynova.Infrastructure.Storage;

/// <summary>One schema change: plain SQL, applied once and recorded under <paramref name="Id"/>.</summary>
internal sealed record SchemaMigration(string Id, string Sql);

/// <summary>
/// The database schema, as SQL scripts. EF Core created it up to 0.3, so the history table and the first id are
/// EF Core's: databases from those versions open unchanged, and those versions can still open this one's.
/// To change the schema, add a migration at the end; never edit one that was released.
/// </summary>
internal static class SchemaMigrations
{
    private const string HistoryTable = "__EFMigrationsHistory";

    /// <summary>What EF Core writes next to each id. Nothing reads it, but the column can't be empty.</summary>
    private const string ProductVersion = "10.0.16";

    /// <summary>Oldest first; ids sort in the same order.</summary>
    public static IReadOnlyList<SchemaMigration> All { get; } =
    [
        new("20261210065941_InitialCreate",
            """
            CREATE TABLE "Aliases" (
                "ItemId" TEXT NOT NULL CONSTRAINT "PK_Aliases" PRIMARY KEY,
                "Alias" TEXT NOT NULL
            );
            CREATE TABLE "CachedApplications" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_CachedApplications" PRIMARY KEY,
                "Order" INTEGER NOT NULL,
                "DisplayName" TEXT NOT NULL,
                "LaunchTarget" TEXT NOT NULL,
                "ExecutablePath" TEXT NULL,
                "Arguments" TEXT NULL,
                "WorkingDirectory" TEXT NULL,
                "Description" TEXT NULL,
                "IconPath" TEXT NULL,
                "IconIndex" INTEGER NOT NULL,
                "Keywords" TEXT NOT NULL,
                "Source" INTEGER NOT NULL
            );
            CREATE TABLE "Usage" (
                "ItemId" TEXT NOT NULL CONSTRAINT "PK_Usage" PRIMARY KEY,
                "Count" INTEGER NOT NULL,
                "LastUsedUtc" TEXT NOT NULL
            );
            CREATE UNIQUE INDEX "IX_Aliases_Alias" ON "Aliases" ("Alias");
            """),
    ];

    /// <summary>Applies the migrations the database doesn't have yet, all or none. True when there were any.</summary>
    public static bool Apply(SqliteConnection connection) => Apply(connection, All);

    internal static bool Apply(SqliteConnection connection, IReadOnlyList<SchemaMigration> migrations)
    {
        // Every start comes through here: usually one query, and no write lock.
        if (Pending(connection, migrations).Count == 0)
        {
            return false;
        }

        // Takes the write lock at once; then looks again, in case another process migrated in between.
        using var transaction = connection.BeginTransaction(deferred: false);
        var pending = Pending(connection, migrations, transaction);
        if (pending.Count == 0)
        {
            return false;
        }

        Execute(connection, transaction,
            $"""
            CREATE TABLE IF NOT EXISTS "{HistoryTable}" (
                "MigrationId" TEXT NOT NULL CONSTRAINT "PK_{HistoryTable}" PRIMARY KEY,
                "ProductVersion" TEXT NOT NULL
            );
            """);
        foreach (var migration in pending)
        {
            Execute(connection, transaction, migration.Sql);
            using var record = connection.CreateCommand();
            record.Transaction = transaction;
            record.CommandText = $"""INSERT INTO "{HistoryTable}" ("MigrationId", "ProductVersion") VALUES ($id, $version);""";
            record.Parameters.AddWithValue("$id", migration.Id);
            record.Parameters.AddWithValue("$version", ProductVersion);
            record.ExecuteNonQuery();
        }

        transaction.Commit();
        return true;
    }

    private static List<SchemaMigration> Pending(SqliteConnection connection, IReadOnlyList<SchemaMigration> migrations, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = '{HistoryTable}';";
        if (command.ExecuteScalar() is null)
        {
            return [.. migrations];
        }

        var applied = new HashSet<string>(StringComparer.Ordinal);
        command.CommandText = $"""SELECT "MigrationId" FROM "{HistoryTable}";""";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            applied.Add(reader.GetString(0));
        }

        return [.. migrations.Where(m => !applied.Contains(m.Id))];
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
