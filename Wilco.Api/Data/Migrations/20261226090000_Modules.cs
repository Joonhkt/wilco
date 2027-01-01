using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wilco.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Modules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "modules",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    picked = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    server = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    docker_place = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    invitation = table.Column<string>(type: "text", nullable: true),
                    product = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    maker = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    version = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    places = table.Column<string>(type: "text", nullable: false),
                    functions = table.Column<string>(type: "text", nullable: false),
                    accepted = table.Column<string>(type: "text", nullable: false),
                    refused = table.Column<string>(type: "text", nullable: false),
                    floors = table.Column<string>(type: "text", nullable: false),
                    last_contact = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_modules", x => x.id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "modules");
        }
    }
}
