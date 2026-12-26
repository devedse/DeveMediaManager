using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace DeveMediaManager.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Activity> Activities => Set<Activity>();
    public DbSet<ActivityStep> ActivitySteps => Set<ActivityStep>();
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<UserPreference> UserPreferences => Set<UserPreference>();
    public DbSet<ServiceConnection> ServiceConnections => Set<ServiceConnection>();
    public DbSet<FeatureSetting> FeatureSettings => Set<FeatureSetting>();
    public DbSet<AppSetting> Settings => Set<AppSetting>();
    public DbSet<MediaItem> MediaItems => Set<MediaItem>();
    public DbSet<MediaSeason> MediaSeasons => Set<MediaSeason>();
    public DbSet<MediaPlay> MediaPlays => Set<MediaPlay>();
    public DbSet<MediaRequest> MediaRequests => Set<MediaRequest>();
    public DbSet<MediaPoster> MediaPosters => Set<MediaPoster>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // SQLite does not store the kind of a date. Everything here is UTC, and without this the API would send dates
        // without a time zone, which browsers read as local time.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<Enum>().HaveConversion<string>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Activity>(activity =>
        {
            activity.HasIndex(a => a.StartedAt);
            activity.HasMany(a => a.Steps).WithOne().HasForeignKey(s => s.ActivityId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AppUser>().Property(u => u.Username).UseCollation("NOCASE");
        modelBuilder.Entity<AppUser>().HasIndex(u => u.Username).IsUnique();
        modelBuilder.Entity<UserPreference>().HasKey(p => new { p.UserId, p.Key });
        modelBuilder.Entity<UserPreference>().HasOne<AppUser>().WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<FeatureSetting>().HasKey(f => f.Key);
        modelBuilder.Entity<FeatureSetting>().Property(f => f.MinimumPercent).HasDefaultValue(FeatureSetting.DefaultMinimumPercent).HasSentinel(-1);
        modelBuilder.Entity<AppSetting>().HasKey(s => s.Key);
        modelBuilder.Entity<MediaItem>(item =>
        {
            item.HasIndex(m => new { m.ServiceConnectionId, m.ExternalId }).IsUnique();
            item.HasOne(m => m.ServiceConnection).WithMany().HasForeignKey(m => m.ServiceConnectionId).OnDelete(DeleteBehavior.Cascade);
            item.HasMany(m => m.Seasons).WithOne().HasForeignKey(s => s.MediaItemId).OnDelete(DeleteBehavior.Cascade);
            item.HasMany(m => m.Requests).WithOne().HasForeignKey(r => r.MediaItemId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<MediaRequest>().HasOne<ServiceConnection>().WithMany().HasForeignKey(r => r.ServiceConnectionId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MediaPoster>(poster =>
        {
            poster.HasKey(p => p.MediaItemId);
            poster.Property(p => p.MediaItemId).ValueGeneratedNever();
            poster.HasOne<MediaItem>().WithOne().HasForeignKey<MediaPoster>(p => p.MediaItemId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<MediaPlay>(play =>
        {
            play.HasIndex(p => new { p.ServiceConnectionId, p.ExternalId }).IsUnique();
            play.HasIndex(p => p.WatchedAt);
            play.HasOne<MediaItem>().WithMany().HasForeignKey(p => p.MediaItemId).OnDelete(DeleteBehavior.SetNull);
            play.HasOne<ServiceConnection>().WithMany().HasForeignKey(p => p.ServiceConnectionId).OnDelete(DeleteBehavior.Cascade);
        });
    }

    private sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        value => value.ToUniversalTime(),
        value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
}

/// <summary>Only used by the "dotnet ef" command line tools.</summary>
public class AppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite("Data Source=design-time.db").Options);
}
