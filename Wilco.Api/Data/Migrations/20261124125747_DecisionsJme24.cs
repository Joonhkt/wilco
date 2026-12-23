using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wilco.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class DecisionsJme24 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "allow_critical",
                table: "notification_silences",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.CreateTable(
                name: "ceph_pause_marks",
                columns: table => new
                {
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    noout_set_by_wilco = table.Column<bool>(type: "boolean", nullable: false),
                    set_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ceph_pause_marks", x => x.datacenter_id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ceph_pause_marks");

            migrationBuilder.DropColumn(
                name: "allow_critical",
                table: "notification_silences");
        }
    }
}
