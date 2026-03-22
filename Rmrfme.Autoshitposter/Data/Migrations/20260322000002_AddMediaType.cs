using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Autoshitposter.Data.Migrations;

[Microsoft.EntityFrameworkCore.Infrastructure.DbContext(typeof(AppDbContext))]
[Migration("20260322000002_AddMediaType")]
public partial class AddMediaType : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Добавляем колонку с default=0 (Photo), чтобы существующие посты остались корректными
        migrationBuilder.AddColumn<int>(
            name:         "media_type",
            table:        "posts",
            type:         "integer",
            nullable:     false,
            defaultValue: 0);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "media_type", table: "posts");
    }
}
