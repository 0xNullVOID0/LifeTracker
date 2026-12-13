using LifeTracker.Entities;
using LifeTracker.Entities.Assistant;
using LifeTracker.Entities.ESP32;
using LifeTracker.Entities.Buienradar;
using LifeTracker.Entities.ActivityWatch;
using LifeTracker.Entities.Garmin;
using LifeTracker.Services;
using Microsoft.EntityFrameworkCore;

namespace LifeTracker;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<BuienradarStationMeasurement> BuienradarStationMeasurements { get; set; }
    public DbSet<RoomClimateMeasurement> RoomClimateMeasurements { get; set; }
    public DbSet<ActivityEvent> ActivityWatchEvents { get; set; }
    public DbSet<HeartRateSample> HeartRateSamples { get; set; }
    public DbSet<DailyHeartRate> DailyHeartRates { get; set; }
    public DbSet<DailyStress> DailyStresses { get; set; }
    public DbSet<DailySleep> DailySleeps { get; set; }
    public DbSet<DailyHRV> DailyHRVs { get; set; }
    public DbSet<HrvSample> HrvSamples { get; set; }
    public DbSet<DailySummary> DailySummaries { get; set; }

    // TODO proper db health checks, checking if schemas are properly setup even if db is running can still fail if schema is not setup properly

    public override int SaveChanges()
    {
        SetAuditProperties();
        return base.SaveChanges();
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        SetAuditProperties();
        return base.SaveChangesAsync(cancellationToken);
    }

    // Sets CreatedAt and UpdatedAt properties for all derived BaseEntities
    private void SetAuditProperties()
    {
        var now = DateTimeOffset.UtcNow;
        var entries = ChangeTracker.Entries<BaseEntity>();

        foreach (var entry in entries)
        {
            if (entry.State == EntityState.Added)
            {
                if (entry.Entity.CreatedAt == default)
                {
                    entry.Entity.CreatedAt = now;
                }
                entry.Entity.UpdatedAt = now;
            }
            else if (entry.State == EntityState.Modified)
            {
                entry.Entity.UpdatedAt = now;
            }
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // descending index for timestamp since its used for fetching only new events
        modelBuilder.Entity<ActivityEvent>().HasIndex(e => e.Timestamp).IsDescending();

        // composite key with the measurements most important and relevant differentiators 
        modelBuilder.Entity<BuienradarStationMeasurement>().HasKey(m => new { m.StationID, m.Timestamp });

        modelBuilder.Entity<DailyHeartRate>().HasKey(d => d.Date);
        modelBuilder.Entity<DailyStress>().HasKey(d => d.Date);
        modelBuilder.Entity<DailySleep>().HasKey(d => d.Date);
        modelBuilder.Entity<DailyHRV>().HasKey(d => d.Date);
        modelBuilder.Entity<DailySummary>().HasKey(d => d.Date);

        // Convert HRV status enum numbers to their text so DB contains "Balanced/Unbalanced" instead of 0/1 and such
        modelBuilder.Entity<DailyHRV>().Property(d => d.Status).HasConversion<string>();

        modelBuilder.Entity<HeartRateSample>(e =>
        {
            e.HasKey(s => new { s.Date, s.Timestamp }); // composite PK

            // 1 DailyHeartRate to many HeartRateSamples 
            e.HasOne(s => s.DailyHeartRate)
                .WithMany(d => d.Samples)
                .HasForeignKey(s => s.Date)
                .IsRequired()
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<HrvSample>(e =>
        {
            e.HasKey(s => new { s.Date, s.Timestamp }); // composite PK

            // 1 DailyHRV to many HrvSamples
            e.HasOne(s => s.DailyHRV)
                .WithMany(d => d.Samples)
                .HasForeignKey(s => s.Date)
                .IsRequired()
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Adjust column order in DB due to ClimateMeasurement already being an extension of BaseEntity 
        modelBuilder.Entity<RoomClimateMeasurement>(entity =>
        {
            entity.Property(e => e.ID).HasColumnOrder(1);
            entity.Property(e => e.Timestamp).HasColumnOrder(2);
            entity.Property(e => e.CO2).HasColumnOrder(3);
            entity.Property(e => e.Temperature).HasColumnOrder(4);
            entity.Property(e => e.Humidity).HasColumnOrder(5);
            entity.Property(e => e.CreatedAt).HasColumnOrder(6);
            entity.Property(e => e.UpdatedAt).HasColumnOrder(7);

            // Readings are append only and queried by day/range, so a BRIN index on the timestamps is far smaller than a B-tree for the same scans
            entity.HasIndex(e => e.Timestamp, "IX_RoomClimateMeasurements_Timestamp").HasMethod("brin");

            // One device stamps one reading per second, so Timestamp is unique and a retried ESP32 POST hits this index instead of duplicating a reading
            // Both indexes need an explicit name HasIndex(expression) identifies an index by its columns, so an unnamed call would return the BRIN index and IsUnique() would try to turn that into a unique BRIN instead of adding a second index
            entity.HasIndex(e => e.Timestamp, "IX_RoomClimateMeasurements_Timestamp_Unique").IsUnique();
        });

        // Set column order manually
        modelBuilder.Entity<BuienradarStationMeasurement>(entity =>
        {
            entity.Property(e => e.StationID).HasColumnOrder(1);
            entity.Property(e => e.Timestamp).HasColumnOrder(2);
            entity.Property(e => e.StationName).HasColumnOrder(3);
            entity.Property(e => e.WeatherDescription).HasColumnOrder(4);
            entity.Property(e => e.Temperature).HasColumnOrder(5);
            entity.Property(e => e.Humidity).HasColumnOrder(6);
            entity.Property(e => e.WindDirection).HasColumnOrder(7);
            entity.Property(e => e.Precipitation).HasColumnOrder(8);
            entity.Property(e => e.SunPower).HasColumnOrder(9);
            entity.Property(e => e.RainFallLastHour).HasColumnOrder(10);
            entity.Property(e => e.RainFallLast24Hour).HasColumnOrder(11);
            entity.Property(e => e.Windspeed).HasColumnOrder(12);
            entity.Property(e => e.AirPressure).HasColumnOrder(13);
            entity.Property(e => e.CreatedAt).HasColumnOrder(15);
            entity.Property(e => e.UpdatedAt).HasColumnOrder(16);
        });

    }

}


