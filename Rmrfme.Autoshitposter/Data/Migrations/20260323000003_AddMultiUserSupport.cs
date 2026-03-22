using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Autoshitposter.Data.Migrations;

[Microsoft.EntityFrameworkCore.Infrastructure.DbContext(typeof(AppDbContext))]
[Migration("20260323000003_AddMultiUserSupport")]
public partial class AddMultiUserSupport : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // ── bot_users ─────────────────────────────────────────────────────────────
        migrationBuilder.CreateTable(
            name: "bot_users",
            columns: table => new
            {
                id           = table.Column<long>  (type: "bigint",                 nullable: false),
                username     = table.Column<string>(type: "character varying(64)",   maxLength: 64,  nullable: true),
                first_name   = table.Column<string>(type: "character varying(128)",  maxLength: 128, nullable: true),
                created_at   = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                last_seen_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_bot_users", x => x.id);
            });

        // ── managed_channels ──────────────────────────────────────────────────────
        migrationBuilder.CreateTable(
            name: "managed_channels",
            columns: table => new
            {
                id                  = table.Column<int>   (type: "integer",                  nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                telegram_channel_id = table.Column<string>(type: "character varying(100)",   maxLength: 100,  nullable: false),
                title               = table.Column<string>(type: "character varying(256)",   maxLength: 256,  nullable: true),
                owner_user_id       = table.Column<long>  (type: "bigint",                   nullable: false),
                footer              = table.Column<string>(type: "character varying(512)",   maxLength: 512,  nullable: true),
                is_active           = table.Column<bool>  (type: "boolean",                  nullable: false),
                created_at          = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_managed_channels", x => x.id);
                table.ForeignKey(
                    name: "fk_managed_channels_owner",
                    column: x => x.owner_user_id,
                    principalTable: "bot_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_managed_channels_owner_user_id",
            table: "managed_channels",
            column: "owner_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_managed_channels_telegram_channel_id",
            table: "managed_channels",
            column: "telegram_channel_id");

        // ── Replace channel_schedules (drop old, create new with ManagedChannelId as PK) ──
        migrationBuilder.DropTable(name: "channel_schedules");

        migrationBuilder.CreateTable(
            name: "channel_schedules",
            columns: table => new
            {
                managed_channel_id = table.Column<int>     (type: "integer",               nullable: false),
                timezone           = table.Column<string>  (type: "character varying(50)",  maxLength: 50,  nullable: false),
                window_start       = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                window_end         = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                interval_mode      = table.Column<int>     (type: "integer",               nullable: false),
                interval_value     = table.Column<int>     (type: "integer",               nullable: false),
                hour_minute_mode   = table.Column<int>     (type: "integer",               nullable: true),
                fixed_minute       = table.Column<int>     (type: "integer",               nullable: true),
                is_enabled         = table.Column<bool>    (type: "boolean",               nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_channel_schedules", x => x.managed_channel_id);
                table.ForeignKey(
                    name: "fk_channel_schedules_channel",
                    column: x => x.managed_channel_id,
                    principalTable: "managed_channels",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        // ── Add new columns to posts ───────────────────────────────────────────────
        migrationBuilder.AddColumn<int>(
            name: "managed_channel_id",
            table: "posts",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "source_channel_id",
            table: "posts",
            type: "character varying(200)",
            maxLength: 200,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "source_channel_title",
            table: "posts",
            type: "character varying(256)",
            maxLength: 256,
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "skip_footer",
            table: "posts",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateIndex(
            name: "ix_posts_managed_channel_id",
            table: "posts",
            column: "managed_channel_id");

        migrationBuilder.AddForeignKey(
            name: "fk_posts_channel",
            table: "posts",
            column: "managed_channel_id",
            principalTable: "managed_channels",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(name: "fk_posts_channel", table: "posts");
        migrationBuilder.DropIndex(name: "ix_posts_managed_channel_id", table: "posts");
        migrationBuilder.DropColumn(name: "managed_channel_id",    table: "posts");
        migrationBuilder.DropColumn(name: "source_channel_id",     table: "posts");
        migrationBuilder.DropColumn(name: "source_channel_title",  table: "posts");
        migrationBuilder.DropColumn(name: "skip_footer",           table: "posts");

        migrationBuilder.DropTable(name: "channel_schedules");
        migrationBuilder.DropTable(name: "managed_channels");
        migrationBuilder.DropTable(name: "bot_users");

        // Restore old channel_schedules (no data migration — for rollback only)
        migrationBuilder.CreateTable(
            name: "channel_schedules",
            columns: table => new
            {
                id               = table.Column<int>     (type: "integer",               nullable: false),
                timezone         = table.Column<string>  (type: "character varying(50)",  maxLength: 50,  nullable: false),
                window_start     = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                window_end       = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                interval_mode    = table.Column<int>     (type: "integer",               nullable: false),
                interval_value   = table.Column<int>     (type: "integer",               nullable: false),
                hour_minute_mode = table.Column<int>     (type: "integer",               nullable: true),
                fixed_minute     = table.Column<int>     (type: "integer",               nullable: true),
                is_enabled       = table.Column<bool>    (type: "boolean",               nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_channel_schedules", x => x.id);
            });
    }
}
