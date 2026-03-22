using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Autoshitposter.Data.Migrations;

[Microsoft.EntityFrameworkCore.Infrastructure.DbContext(typeof(AppDbContext))]
[Migration("20260322000001_AddChannelSchedule")]
public partial class AddChannelSchedule : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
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

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "channel_schedules");
    }
}
