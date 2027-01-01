using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wilco.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class TokenArmingContent_Required : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "content",
                table: "token_arming_requests",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "used_at",
                table: "token_arming_requests",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "content",
                table: "token_arming_requests");

            migrationBuilder.DropColumn(
                name: "used_at",
                table: "token_arming_requests");
        }
    }
}
