using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wilco.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ModulePlaces : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "module_places",
                columns: table => new
                {
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    record = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    module = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    place = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_module_places", x => new { x.kind, x.record });
                });

            migrationBuilder.CreateIndex(
                name: "ix_module_places_module_place",
                table: "module_places",
                columns: new[] { "module", "place" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "module_places");
        }
    }
}
