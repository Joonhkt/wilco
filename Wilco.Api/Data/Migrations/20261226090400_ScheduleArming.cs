using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wilco.Api.Data.Migrations
{
    /// <summary>Arming that a schedule carries, sealed with its content. Without one it starts nothing on production.</summary>
    public partial class ScheduleArming : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(name: "arming", table: "action_schedules", type: "text", nullable: true);
            migrationBuilder.AddColumn<string>(name: "arming", table: "scheduled_maintenances", type: "text", nullable: true);
            migrationBuilder.AddColumn<string>(name: "arming", table: "snapshot_expiries", type: "text", nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "arming", table: "action_schedules");
            migrationBuilder.DropColumn(name: "arming", table: "scheduled_maintenances");
            migrationBuilder.DropColumn(name: "arming", table: "snapshot_expiries");
        }
    }
}
