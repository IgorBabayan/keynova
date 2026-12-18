using Keynova.Application.Storage;
using Keynova.Domain.Applications;
using Keynova.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.IntegrationTests;

[TestClass]
public sealed class DatabaseTests
{
    private static async Task<KeynovaDatabase> OpenAsync(TempDirectory temp)
    {
        var database = new KeynovaDatabase(temp.Combine("data", KeynovaDatabase.FileName), NullLogger<KeynovaDatabase>.Instance);
        await database.InitializeAsync();
        return database;
    }

    [TestMethod]
    public async Task Initialize_CreatesTheDatabaseInWalMode()
    {
        using var temp = new TempDirectory();
        await using var database = await OpenAsync(temp);

        Assert.IsTrue(File.Exists(database.FilePath));
        await using var connection = new SqliteConnection($"Data Source={database.FilePath}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode;";
        Assert.AreEqual("wal", (string?)await command.ExecuteScalarAsync());
    }

    /// <summary>A database as Keynova 0.3 left it: created by EF Core (its own SQL), with one row in each table.</summary>
    private static void WriteEntityFrameworkDatabase(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        Execute(connection, """
            CREATE TABLE "__EFMigrationsLock" ("Id" INTEGER NOT NULL CONSTRAINT "PK___EFMigrationsLock" PRIMARY KEY, "Timestamp" TEXT NOT NULL);
            CREATE TABLE "__EFMigrationsHistory" ("MigrationId" TEXT NOT NULL CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY, "ProductVersion" TEXT NOT NULL);
            CREATE TABLE "Aliases" ("ItemId" TEXT NOT NULL CONSTRAINT "PK_Aliases" PRIMARY KEY, "Alias" TEXT NOT NULL);
            CREATE TABLE "CachedApplications" ("Id" TEXT NOT NULL CONSTRAINT "PK_CachedApplications" PRIMARY KEY, "Order" INTEGER NOT NULL,
                "DisplayName" TEXT NOT NULL, "LaunchTarget" TEXT NOT NULL, "ExecutablePath" TEXT NULL, "Arguments" TEXT NULL, "WorkingDirectory" TEXT NULL,
                "Description" TEXT NULL, "IconPath" TEXT NULL, "IconIndex" INTEGER NOT NULL, "Keywords" TEXT NOT NULL, "Source" INTEGER NOT NULL);
            CREATE TABLE "Usage" ("ItemId" TEXT NOT NULL CONSTRAINT "PK_Usage" PRIMARY KEY, "Count" INTEGER NOT NULL, "LastUsedUtc" TEXT NOT NULL);
            CREATE UNIQUE INDEX "IX_Aliases_Alias" ON "Aliases" ("Alias");
            INSERT INTO "__EFMigrationsHistory" VALUES ('20261210065941_InitialCreate', '10.0.16');
            INSERT INTO "Usage" VALUES ('app:a', 7, '2026-12-01 06:30:15.123');
            INSERT INTO "Aliases" VALUES ('app:a', 'aa');
            """);
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static List<string> Read(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var rows = new List<string>();
        while (reader.Read())
        {
            rows.Add(string.Join('|', Enumerable.Range(0, reader.FieldCount).Select(reader.GetValue)));
        }

        return rows;
    }

    [TestMethod]
    public async Task DatabasesCreatedByEntityFramework_OpenUnchanged()
    {
        using var temp = new TempDirectory();
        WriteEntityFrameworkDatabase(temp.Combine("data", KeynovaDatabase.FileName));

        await using var database = await OpenAsync(temp);

        Assert.IsFalse(database.MigrationsApplied, "the schema is already current");
        Assert.AreEqual(new UsageStats(7, new DateTimeOffset(2026, 12, 1, 6, 30, 15, 123, TimeSpan.Zero)), ((IUsageStore)database).Snapshot["app:a"]);
        Assert.AreEqual("aa", ((IAliasStore)database).Snapshot["app:a"]);
    }

    [TestMethod]
    public async Task NewDatabases_HaveTheSchemaEntityFrameworkCreated()
    {
        using var temp = new TempDirectory();
        var old = temp.Combine("old", KeynovaDatabase.FileName);
        WriteEntityFrameworkDatabase(old);
        await using var database = await OpenAsync(temp);
        using var before = new SqliteConnection($"Data Source={old};Pooling=False");
        using var now = new SqliteConnection($"Data Source={database.FilePath};Pooling=False");
        before.Open();
        now.Open();

        foreach (var table in new[] { "Aliases", "CachedApplications", "Usage", "__EFMigrationsHistory" })
        {
            var columns = $"SELECT name, type, [notnull], pk FROM pragma_table_info('{table}') ORDER BY cid;";
            CollectionAssert.AreEqual(Read(before, columns), Read(now, columns), table);
        }

        const string Indexes = "SELECT name, tbl_name FROM sqlite_master WHERE type = 'index' ORDER BY name;";
        CollectionAssert.IsSubsetOf(Read(now, Indexes), Read(before, Indexes));
        CollectionAssert.Contains(Read(now, Indexes), "IX_Aliases_Alias|Aliases");
        const string History = "SELECT MigrationId FROM __EFMigrationsHistory;";
        CollectionAssert.AreEqual(Read(before, History), Read(now, History), "0.3 doesn't migrate it again");
    }

    [TestMethod]
    public async Task TheSchema_IsAppliedOnce()
    {
        using var temp = new TempDirectory();
        await using (var first = await OpenAsync(temp))
        {
            Assert.IsTrue(first.MigrationsApplied, "a new database gets its tables");
        }

        await using var second = await OpenAsync(temp);
        Assert.IsFalse(second.MigrationsApplied);
    }

    [TestMethod]
    public void Migrations_RunInOrder_AndAFailedOneLeavesNothingBehind()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        SchemaMigration first = new("1_First", "CREATE TABLE A (X TEXT); INSERT INTO A VALUES ('one');");
        SchemaMigration second = new("2_Second", "ALTER TABLE A ADD COLUMN Y TEXT;");
        SchemaMigration broken = new("3_Broken", "CREATE TABLE B (X TEXT); INSERT INTO Missing VALUES (1);");

        Assert.IsTrue(SchemaMigrations.Apply(connection, [first]));
        Assert.IsTrue(SchemaMigrations.Apply(connection, [first, second]), "only the new one runs");
        Assert.IsFalse(SchemaMigrations.Apply(connection, [first, second]));
        Assert.IsFalse(SchemaMigrations.Apply(connection, [first]), "an older Keynova opens a newer database");
        CollectionAssert.AreEqual(new[] { "one|" }, Read(connection, "SELECT X, Y FROM A;"));

        Assert.ThrowsExactly<SqliteException>(() => SchemaMigrations.Apply(connection, [first, second, broken]));
        Assert.IsEmpty(Read(connection, "SELECT name FROM sqlite_master WHERE name = 'B';"));
        CollectionAssert.AreEqual(new[] { "1_First", "2_Second" }, Read(connection, "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY 1;"));
    }

    [TestMethod]
    public void MigrationIds_AreUniqueAndSorted()
    {
        var ids = SchemaMigrations.All.Select(m => m.Id).ToList();

        CollectionAssert.AreEqual(ids.Distinct().Order(StringComparer.Ordinal).ToList(), ids);
        Assert.AreEqual("20261210065941_InitialCreate", ids[0], "EF Core's id: released databases have it");
    }

    [TestMethod]
    public async Task AFailedWrite_FailsOnlyItsCaller()
    {
        using var temp = new TempDirectory();
        await using var database = await OpenAsync(temp);
        IAliasStore aliases = database;
        await aliases.SetAsync("app:a", "aa");

        // Bypass the in-memory uniqueness check to hit the database's unique index.
        await using (var connection = new SqliteConnection($"Data Source={database.FilePath}"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO Aliases (ItemId, Alias) VALUES ('app:z', 'zz');";
            await command.ExecuteNonQueryAsync();
        }

        await Assert.ThrowsExactlyAsync<SqliteException>(() => aliases.SetAsync("app:b", "zz"));
        Assert.IsFalse(aliases.Snapshot.ContainsKey("app:b"), "the refused alias is not kept in memory either");
        ((IUsageStore)database).Record("app:c", DateTimeOffset.UtcNow);
        await aliases.SetAsync("app:c", "cc");
        await database.DisposeAsync();

        await using var reopened = await OpenAsync(temp);
        Assert.AreEqual(1, ((IUsageStore)reopened).Snapshot["app:c"].Count);
        Assert.AreEqual("cc", ((IAliasStore)reopened).Snapshot["app:c"]);
    }

    [TestMethod]
    public async Task WithoutADatabase_AwaitedWritesStillComplete()
    {
        using var temp = new TempDirectory();
        File.WriteAllText(temp.Combine("blocked"), "a file where the data folder should be");
        await using var database = new KeynovaDatabase(Path.Combine(temp.Combine("blocked"), KeynovaDatabase.FileName), NullLogger<KeynovaDatabase>.Instance);

        await Assert.ThrowsAsync<Exception>(() => database.InitializeAsync());
        await ((IAliasStore)database).SetAsync("app:a", "aa").WaitAsync(TimeSpan.FromSeconds(5));
        await ((IUsageStore)database).ClearAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.AreEqual("aa", ((IAliasStore)database).Snapshot["app:a"], "kept for this session");
    }

    [TestMethod]
    public async Task ManyWrites_AreBatchedAndAllPersisted()
    {
        using var temp = new TempDirectory();
        await using (var database = await OpenAsync(temp))
        {
            for (var i = 0; i < 500; i++)
            {
                ((IUsageStore)database).Record("app:" + (i % 25), DateTimeOffset.UtcNow);
            }
        }

        await using var reopened = await OpenAsync(temp);
        Assert.HasCount(25, ((IUsageStore)reopened).Snapshot);
        Assert.AreEqual(500, ((IUsageStore)reopened).Snapshot.Values.Sum(s => s.Count));
    }

    [TestMethod]
    public async Task Usage_SurvivesARestartAndAccumulates()
    {
        using var temp = new TempDirectory();
        var when = new DateTimeOffset(2026, 12, 1, 8, 30, 0, TimeSpan.Zero);
        await using (var database = await OpenAsync(temp))
        {
            IUsageStore usage = database;
            usage.Record("app:a", when);
            usage.Record("app:a", when.AddHours(1));
            usage.Record("cmd:b", when);
        }

        await using var reopened = await OpenAsync(temp);
        IUsageStore store = reopened;
        Assert.AreEqual(new UsageStats(2, when.AddHours(1)), store.Snapshot["app:a"]);
        Assert.AreEqual(1, store.Snapshot["cmd:b"].Count);
    }

    [TestMethod]
    public async Task RecordsMadeBeforeInitialization_AreKept()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("data", KeynovaDatabase.FileName);
        await using (var first = await OpenAsync(temp))
        {
            ((IUsageStore)first).Record("app:a", DateTimeOffset.UtcNow);
        }

        await using var database = new KeynovaDatabase(path, NullLogger<KeynovaDatabase>.Instance);
        ((IUsageStore)database).Record("app:a", DateTimeOffset.UtcNow);
        await database.InitializeAsync();

        Assert.AreEqual(2, ((IUsageStore)database).Snapshot["app:a"].Count);
    }

    [TestMethod]
    public async Task ClearingUsage_IsPersisted()
    {
        using var temp = new TempDirectory();
        await using (var database = await OpenAsync(temp))
        {
            ((IUsageStore)database).Record("app:a", DateTimeOffset.UtcNow);
            await ((IUsageStore)database).ClearAsync();
        }

        await using var reopened = await OpenAsync(temp);
        Assert.IsEmpty(((IUsageStore)reopened).Snapshot);
    }

    [TestMethod]
    public async Task Aliases_PersistAndStayUnique()
    {
        using var temp = new TempDirectory();
        await using (var database = await OpenAsync(temp))
        {
            IAliasStore aliases = database;
            await aliases.SetAsync("app:firefox", " FF ");
            await aliases.SetAsync("app:rider", "rd");
            await aliases.SetAsync("app:rider", "ij");
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => aliases.SetAsync("app:other", "ff"));
        }

        await using var reopened = await OpenAsync(temp);
        IAliasStore store = reopened;
        Assert.AreEqual("ff", store.Snapshot["app:firefox"]);
        Assert.AreEqual("ij", store.Snapshot["app:rider"]);
        Assert.HasCount(2, store.Snapshot);

        await store.SetAsync("app:firefox", null);
        Assert.IsFalse(store.Snapshot.ContainsKey("app:firefox"));
    }

    [TestMethod]
    public async Task ApplicationCache_RoundTripsEveryField()
    {
        using var temp = new TempDirectory();
        AppEntry[] apps =
        [
            new() { Id = "b", DisplayName = "Beta", LaunchTarget = @"C:\Start\Beta.lnk", ExecutablePath = @"C:\Beta\beta.exe", Arguments = "--x",
                WorkingDirectory = @"C:\Beta", Description = "The beta", IconPath = @"C:\Beta\beta.ico", IconIndex = 3, Keywords = ["Vendor", "Tools"],
                Source = ApplicationSource.StartMenu },
            new() { Id = "a", DisplayName = "Alpha", LaunchTarget = "/usr/bin/alpha", Source = ApplicationSource.Manual },
        ];
        await using (var database = await OpenAsync(temp))
        {
            await database.SaveAsync(apps);
            await database.SaveAsync(apps);
        }

        await using var reopened = await OpenAsync(temp);
        var loaded = await reopened.LoadAsync();

        Assert.HasCount(2, loaded);
        Assert.AreEqual("b", loaded[0].Id, "discovery order is preserved");
        Assert.AreEqual(apps[0] with { Keywords = loaded[0].Keywords }, loaded[0]);
        CollectionAssert.AreEqual(new[] { "Vendor", "Tools" }, loaded[0].Keywords.ToArray());
        Assert.IsEmpty(loaded[1].Keywords);
    }

    [TestMethod]
    public async Task CorruptedDatabases_AreKeptAsideAndReplaced()
    {
        using var temp = new TempDirectory();
        var path = temp.WriteFile("data/" + KeynovaDatabase.FileName, System.Text.Encoding.ASCII.GetBytes(new string('x', 8192)));

        await using var database = await OpenAsync(temp);
        ((IUsageStore)database).Record("app:a", DateTimeOffset.UtcNow);

        Assert.HasCount(1, Directory.GetFiles(temp.Combine("data"), KeynovaDatabase.FileName + ".corrupt-*"));
        Assert.AreEqual(1, ((IUsageStore)database).Snapshot["app:a"].Count);
        Assert.IsTrue(File.Exists(path));
    }

    [TestMethod]
    public async Task Changes_AreAnnounced()
    {
        using var temp = new TempDirectory();
        await using var database = await OpenAsync(temp);
        var usageChanges = 0;
        var aliasChanges = 0;
        ((IUsageStore)database).Changed += (_, _) => usageChanges++;
        ((IAliasStore)database).Changed += (_, _) => aliasChanges++;

        ((IUsageStore)database).Record("app:a", DateTimeOffset.UtcNow);
        await ((IAliasStore)database).SetAsync("app:a", "aa");

        Assert.AreEqual(1, usageChanges);
        Assert.AreEqual(1, aliasChanges);
    }

    [TestMethod]
    public async Task Writes_DoNotBlockTheCaller()
    {
        using var temp = new TempDirectory();
        await using var database = await OpenAsync(temp);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 200; i++)
        {
            ((IUsageStore)database).Record("app:" + (i % 10), DateTimeOffset.UtcNow);
        }

        watch.Stop();
        Assert.IsLessThan(200, watch.ElapsedMilliseconds, "recording only updates memory and queues the write");
    }
}
