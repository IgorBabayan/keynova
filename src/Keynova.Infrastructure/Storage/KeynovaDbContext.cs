using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Keynova.Infrastructure.Storage;

public sealed class UsageRecord
{
    public required string ItemId { get; set; }

    public int Count { get; set; }

    public DateTime LastUsedUtc { get; set; }
}

public sealed class AliasRecord
{
    public required string ItemId { get; set; }

    public required string Alias { get; set; }
}

public sealed class CachedApplicationRecord
{
    public required string Id { get; set; }

    public int Order { get; set; }

    public required string DisplayName { get; set; }

    public required string LaunchTarget { get; set; }

    public string? ExecutablePath { get; set; }

    public string? Arguments { get; set; }

    public string? WorkingDirectory { get; set; }

    public string? Description { get; set; }

    public string? IconPath { get; set; }

    public int IconIndex { get; set; }

    /// <summary>Keywords joined with the unit separator (U+001F).</summary>
    public string Keywords { get; set; } = string.Empty;

    public int Source { get; set; }
}

/// <summary>Local Keynova data: usage history, aliases and the application discovery cache.</summary>
public sealed class KeynovaDbContext(DbContextOptions<KeynovaDbContext> options) : DbContext(options)
{
    public DbSet<UsageRecord> Usage => Set<UsageRecord>();

    public DbSet<AliasRecord> Aliases => Set<AliasRecord>();

    public DbSet<CachedApplicationRecord> CachedApplications => Set<CachedApplicationRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<UsageRecord>(e =>
        {
            e.ToTable("Usage");
            e.HasKey(u => u.ItemId);
        });

        modelBuilder.Entity<AliasRecord>(e =>
        {
            e.ToTable("Aliases");
            e.HasKey(a => a.ItemId);
            e.HasIndex(a => a.Alias).IsUnique();
        });

        modelBuilder.Entity<CachedApplicationRecord>(e =>
        {
            e.ToTable("CachedApplications");
            e.HasKey(a => a.Id);
        });
    }
}

/// <summary>Used by <c>dotnet ef</c> to create migrations; never at runtime.</summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<KeynovaDbContext>
{
    public KeynovaDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<KeynovaDbContext>().UseSqlite("Data Source=design-time.db").Options);
}
