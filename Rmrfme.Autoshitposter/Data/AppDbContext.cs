using Autoshitposter.Domain;
using Microsoft.EntityFrameworkCore;

namespace Autoshitposter.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<BotUser>          BotUsers          => Set<BotUser>();
    public DbSet<ManagedChannel>   ManagedChannels   => Set<ManagedChannel>();
    public DbSet<ChannelSchedule>  ChannelSchedules  => Set<ChannelSchedule>();
    public DbSet<Post>             Posts             => Set<Post>();
    public DbSet<SentNotification> SentNotifications => Set<SentNotification>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // ── BotUser ───────────────────────────────────────────────────────────────
        modelBuilder.Entity<BotUser>(b =>
        {
            b.ToTable("bot_users");
            b.HasKey(u => u.Id).HasName("pk_bot_users");

            b.Property(u => u.Id)
                .HasColumnName("id")
                .ValueGeneratedNever();   // Telegram user ID

            b.Property(u => u.Username).HasColumnName("username").HasMaxLength(64);
            b.Property(u => u.FirstName).HasColumnName("first_name").HasMaxLength(128);
            b.Property(u => u.CreatedAt).HasColumnName("created_at");
            b.Property(u => u.LastSeenAt).HasColumnName("last_seen_at");
        });

        // ── ManagedChannel ────────────────────────────────────────────────────────
        modelBuilder.Entity<ManagedChannel>(b =>
        {
            b.ToTable("managed_channels");
            b.HasKey(c => c.Id).HasName("pk_managed_channels");

            b.Property(c => c.Id)
                .HasColumnName("id")
                .ValueGeneratedOnAdd();

            b.Property(c => c.TelegramChannelId)
                .HasColumnName("telegram_channel_id")
                .IsRequired()
                .HasMaxLength(100);

            b.Property(c => c.Title).HasColumnName("title").HasMaxLength(256);
            b.Property(c => c.OwnerUserId).HasColumnName("owner_user_id");
            b.Property(c => c.Footer).HasColumnName("footer").HasMaxLength(512);
            b.Property(c => c.IsActive).HasColumnName("is_active");
            b.Property(c => c.CreatedAt).HasColumnName("created_at");

            b.HasOne(c => c.Owner)
                .WithMany(u => u.ManagedChannels)
                .HasForeignKey(c => c.OwnerUserId)
                .HasConstraintName("fk_managed_channels_owner")
                .OnDelete(DeleteBehavior.Cascade);

            b.HasIndex(c => c.OwnerUserId).HasDatabaseName("ix_managed_channels_owner_user_id");
            b.HasIndex(c => c.TelegramChannelId).HasDatabaseName("ix_managed_channels_telegram_channel_id");
        });

        // ── ChannelSchedule ───────────────────────────────────────────────────────
        modelBuilder.Entity<ChannelSchedule>(b =>
        {
            b.ToTable("channel_schedules");
            b.HasKey(s => s.ManagedChannelId).HasName("pk_channel_schedules");

            b.Property(s => s.ManagedChannelId)
                .HasColumnName("managed_channel_id")
                .ValueGeneratedNever();

            b.Property(s => s.TimeZone)
                .HasColumnName("timezone")
                .IsRequired()
                .HasMaxLength(50);

            b.Property(s => s.WindowStart).HasColumnName("window_start");
            b.Property(s => s.WindowEnd).HasColumnName("window_end");
            b.Property(s => s.IntervalMode).HasColumnName("interval_mode");
            b.Property(s => s.IntervalValue).HasColumnName("interval_value");
            b.Property(s => s.HourMinuteMode).HasColumnName("hour_minute_mode");
            b.Property(s => s.FixedMinute).HasColumnName("fixed_minute");
            b.Property(s => s.IsEnabled).HasColumnName("is_enabled");

            b.HasOne(s => s.Channel)
                .WithOne(c => c.Schedule)
                .HasForeignKey<ChannelSchedule>(s => s.ManagedChannelId)
                .HasConstraintName("fk_channel_schedules_channel")
                .OnDelete(DeleteBehavior.Cascade);
        });

        // ── Post ──────────────────────────────────────────────────────────────────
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

            b.Property(p => p.Caption).HasColumnName("caption").HasMaxLength(1024);
            b.Property(p => p.Status).HasColumnName("status");
            b.Property(p => p.ScheduledAt).HasColumnName("scheduled_at");
            b.Property(p => p.PublishedAt).HasColumnName("published_at");
            b.Property(p => p.CreatedAt).HasColumnName("created_at");

            b.Property(p => p.ManagedChannelId).HasColumnName("managed_channel_id");
            b.Property(p => p.SourceChannelId).HasColumnName("source_channel_id").HasMaxLength(200);
            b.Property(p => p.SourceChannelTitle).HasColumnName("source_channel_title").HasMaxLength(256);
            b.Property(p => p.SkipFooter).HasColumnName("skip_footer").HasDefaultValue(false);

            b.HasOne(p => p.Channel)
                .WithMany(c => c.Posts)
                .HasForeignKey(p => p.ManagedChannelId)
                .HasConstraintName("fk_posts_channel")
                .OnDelete(DeleteBehavior.SetNull)
                .IsRequired(false);

            b.HasIndex(p => new { p.Status, p.ScheduledAt })
                .HasDatabaseName("ix_posts_status_scheduled_at");
            b.HasIndex(p => p.ManagedChannelId)
                .HasDatabaseName("ix_posts_managed_channel_id");
        });

        // ── SentNotification ──────────────────────────────────────────────────────
        modelBuilder.Entity<SentNotification>(b =>
        {
            b.ToTable("sent_notifications");
            b.HasKey(n => n.Id).HasName("pk_sent_notifications");

            b.Property(n => n.Id)
                .HasColumnName("id")
                .ValueGeneratedOnAdd();

            b.Property(n => n.ManagedChannelId).HasColumnName("managed_channel_id");
            b.Property(n => n.Type).HasColumnName("type");
            b.Property(n => n.SentAt).HasColumnName("sent_at");
            b.Property(n => n.QueueEndWhenSent).HasColumnName("queue_end_when_sent");

            b.HasOne(n => n.Channel)
                .WithMany()
                .HasForeignKey(n => n.ManagedChannelId)
                .HasConstraintName("fk_sent_notifications_channel")
                .OnDelete(DeleteBehavior.Cascade);

            b.HasIndex(n => new { n.ManagedChannelId, n.Type })
                .HasDatabaseName("ix_sent_notifications_channel_type");
        });
    }
}
