using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wilco.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ApiTokenRenewal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "renewed_as",
                table: "api_tokens",
                type: "bigint",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "renewed_as",
                table: "api_tokens");
        }
    }
}
