using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FurpaMerkezApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddTerminalStorageMeasurement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "allocatable_storage_bytes",
                table: "terminal_installations",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "available_storage_bytes",
                table: "terminal_installations",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "storage_measured_at_utc",
                table: "terminal_installations",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "total_storage_bytes",
                table: "terminal_installations",
                type: "bigint",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "allocatable_storage_bytes",
                table: "terminal_installations");

            migrationBuilder.DropColumn(
                name: "available_storage_bytes",
                table: "terminal_installations");

            migrationBuilder.DropColumn(
                name: "storage_measured_at_utc",
                table: "terminal_installations");

            migrationBuilder.DropColumn(
                name: "total_storage_bytes",
                table: "terminal_installations");
        }
    }
}
