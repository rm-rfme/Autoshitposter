using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Autoshitposter.Data.Migrations;

[Microsoft.EntityFrameworkCore.Infrastructure.DbContext(typeof(AppDbContext))]
[Migration("20260323000004_AddQueueNotifications")]
public partial class AddQueueNotifications : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "sent_notifications",
            columns: table => new
            {
                id                   = table.Column<int>     (type: "integer",                  nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                managed_channel_id   = table.Column<int>     (type: "integer",                  nullable: false),
                type                 = table.Column<int>     (type: "integer",                  nullable: false),
                sent_at              = table.Column<DateTime>(type: "timestamp with time zone",  nullable: false),
                queue_end_when_sent  = table.Column<DateTime>(type: "timestamp with time zone",  nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_sent_notifications", x => x.id);
                table.ForeignKey(
                    name: "fk_sent_notifications_channel",
                    column: x => x.managed_channel_id,
                    principalTable: "managed_channels",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_sent_notifications_channel_type",
            table: "sent_notifications",
            columns: ["managed_channel_id", "type"]);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "sent_notifications");
    }
}
