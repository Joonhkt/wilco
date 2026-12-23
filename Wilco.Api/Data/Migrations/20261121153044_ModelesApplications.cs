using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Wilco.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ModelesApplications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "app_file_links",
                columns: table => new
                {
                    token_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    template_id = table.Column<long>(type: "bigint", nullable: false),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    vm_id = table.Column<int>(type: "integer", nullable: false),
                    job_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_app_file_links", x => x.token_hash);
                });

            migrationBuilder.CreateTable(
                name: "app_installs",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    template_key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    vm_id = table.Column<int>(type: "integer", nullable: false),
                    version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    job_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    success = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_app_installs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "app_templates",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    source = table.Column<int>(type: "integer", nullable: false),
                    source_command = table.Column<string>(type: "text", nullable: false),
                    url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    file_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    file_size = table.Column<long>(type: "bigint", nullable: true),
                    install_command = table.Column<string>(type: "text", nullable: false),
                    parameters_json = table.Column<string>(type: "text", nullable: false),
                    secrets_json = table.Column<string>(type: "text", nullable: false),
                    everyone = table.Column<bool>(type: "boolean", nullable: false),
                    groups_json = table.Column<string>(type: "text", nullable: false),
                    users_json = table.Column<string>(type: "text", nullable: false),
                    where = table.Column<int>(type: "integer", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_app_templates", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_app_file_links_expires_at",
                table: "app_file_links",
                column: "expires_at");

            migrationBuilder.CreateIndex(
                name: "ix_app_installs_datacenter_id_vm_id",
                table: "app_installs",
                columns: new[] { "datacenter_id", "vm_id" });

            migrationBuilder.CreateIndex(
                name: "ix_app_templates_key",
                table: "app_templates",
                column: "key",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "app_file_links");

            migrationBuilder.DropTable(
                name: "app_installs");

            migrationBuilder.DropTable(
                name: "app_templates");
        }
    }
}
