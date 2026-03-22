using Autoshitposter.Domain;
using Microsoft.EntityFrameworkCore;

namespace Autoshitposter.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Post>            Posts            => Set<Post>();
    public DbSet<ChannelSchedule> ChannelSchedules => Set<ChannelSchedule>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Post>(b =>
        {
            b.ToTable("posts");

            b.HasKey(p => p.Id).HasName("pk_posts");

            b.Property(p => p.Id)
                .HasColumnName("id")
                .ValueGeneratedNever();

            b.Property(p => p.FileId)
                .HasColumnName("file_id")
                .IsRequired()
                .HasMaxLength(200);

            b.Property(p => p.MediaType)
                .HasColumnName("media_type")
                .HasDefaultValue(MediaType.Photo);

            b.Property(p => p.Caption)
                .HasColumnName("caption")
                .HasMaxLength(1024);

            b.Property(p => p.Status)
                .HasColumnName("status");

            b.Property(p => p.ScheduledAt)
                .HasColumnName("scheduled_at");

            b.Property(p => p.PublishedAt)
                .HasColumnName("published_at");

            b.Property(p => p.CreatedAt)
                .HasColumnName("created_at");

            b.HasIndex(p => new { p.Status, p.ScheduledAt })
                .HasDatabaseName("ix_posts_status_scheduled_at");
        });

        modelBuilder.Entity<ChannelSchedule>(b =>
        {
            b.ToTable("channel_schedules");

            b.HasKey(s => s.Id).HasName("pk_channel_schedules");

            b.Property(s => s.Id)
                .HasColumnName("id")
                .ValueGeneratedNever();

            b.Property(s => s.TimeZone)
                .HasColumnName("timezone")
                .IsRequired()
                .HasMaxLength(50);

            b.Property(s => s.WindowStart)
                .HasColumnName("window_start");

            b.Property(s => s.WindowEnd)
                .HasColumnName("window_end");

            b.Property(s => s.IntervalMode)
                .HasColumnName("interval_mode");

            b.Property(s => s.IntervalValue)
                .HasColumnName("interval_value");

            b.Property(s => s.HourMinuteMode)
                .HasColumnName("hour_minute_mode");

            b.Property(s => s.FixedMinute)
                .HasColumnName("fixed_minute");

            b.Property(s => s.IsEnabled)
                .HasColumnName("is_enabled");
        });
    }
}
