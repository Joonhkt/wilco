using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wilco.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class KeptIdentitiesText : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "resume_data",
                table: "jobs",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(8000)",
                oldMaxLength: 8000,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "request_json",
                table: "scheduled_maintenances",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(4000)",
                oldMaxLength: 4000);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Longer than the former column: such a job is no longer resumable, as before this migration.
            migrationBuilder.Sql("UPDATE jobs SET resume_data = NULL WHERE length(resume_data) > 8000;");

            migrationBuilder.AlterColumn<string>(
                name: "resume_data",
                table: "jobs",
                type: "character varying(8000)",
                maxLength: 8000,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);

            // Longer than the former column: never started without the identity of its machines, to be scheduled again.
            migrationBuilder.Sql("DELETE FROM scheduled_maintenances WHERE length(request_json) > 4000;");

            migrationBuilder.AlterColumn<string>(
                name: "request_json",
                table: "scheduled_maintenances",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");
        }
    }
}
