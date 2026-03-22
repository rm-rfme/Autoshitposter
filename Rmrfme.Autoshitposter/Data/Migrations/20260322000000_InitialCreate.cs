using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Autoshitposter.Data.Migrations;

[Microsoft.EntityFrameworkCore.Infrastructure.DbContext(typeof(AppDbContext))]
[Migration("20260322000000_InitialCreate")]
public partial class InitialCreate : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "posts",
            columns: table => new
            {
                id           = table.Column<Guid>    (type: "uuid",                           nullable: false),
                file_id      = table.Column<string>  (type: "character varying(200)",  maxLength: 200,  nullable: false),
                caption      = table.Column<string>  (type: "character varying(1024)", maxLength: 1024, nullable: true),
                status       = table.Column<int>     (type: "integer",                          nullable: false),
                scheduled_at = table.Column<DateTime>(type: "timestamp with time zone",          nullable: false),
                published_at = table.Column<DateTime>(type: "timestamp with time zone",          nullable: true),
                created_at   = table.Column<DateTime>(type: "timestamp with time zone",          nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_posts", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "ix_posts_status_scheduled_at",
            table: "posts",
            columns: ["status", "scheduled_at"]);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "posts");
    }
}
