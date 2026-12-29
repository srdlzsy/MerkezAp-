using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FurpaMerkezApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddTerminalDiagnostics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "app_cache_bytes",
                table: "terminal_installations",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "battery_percent",
                table: "terminal_installations",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "density_dpi",
                table: "terminal_installations",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "diagnostics_measured_at_utc",
                table: "terminal_installations",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_charging",
                table: "terminal_installations",
                type: "bit",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_successful_sync_at_utc",
                table: "terminal_installations",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_update_error_at_utc",
                table: "terminal_installations",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "last_update_error_code",
                table: "terminal_installations",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "network_type",
                table: "terminal_installations",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "oldest_pending_at_utc",
                table: "terminal_installations",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "pending_offline_count",
                table: "terminal_installations",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "screen_height_px",
                table: "terminal_installations",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "screen_width_px",
                table: "terminal_installations",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "security_patch",
                table: "terminal_installations",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "text_scale",
                table: "terminal_installations",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "total_ram_bytes",
                table: "terminal_installations",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "usable_height_dp",
                table: "terminal_installations",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "usable_width_dp",
                table: "terminal_installations",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "viewport_height_dp",
                table: "terminal_installations",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "viewport_width_dp",
                table: "terminal_installations",
                type: "int",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "app_cache_bytes",
                table: "terminal_installations");

            migrationBuilder.DropColumn(
                name: "battery_percent",
                table: "terminal_installations");

            migrationBuilder.DropColumn(
                name: "density_dpi",
                table: "terminal_installations");

            migrationBuilder.DropColumn(
                name: "diagnostics_measured_at_utc",
                table: "terminal_installations");

            migrationBuilder.DropColumn(
                name: "is_charging",
                table: "terminal_installations");

            migrationBuilder.DropColumn(
                name: "last_successful_sync_at_utc",
                table: "terminal_installations");

            migrationBuilder.DropColumn(
                name: "last_update_error_at_utc",
                table: "terminal_installations");

            migrationBuilder.DropColumn(
                name: "last_update_error_code",
                table: "terminal_installations");

            migrationBuilder.DropColumn(
                name: "network_type",
                table: "terminal_installations");

            migrationBuilder.DropColumn(
                name: "oldest_pending_at_utc",
                table: "terminal_installations");

            migrationBuilder.DropColumn(
                name: "pending_offline_count",
                table: "terminal_installations");

            migrationBuilder.DropColumn(
                name: "screen_height_px",
                table: "terminal_installations");

            migrationBuilder.DropColumn(
                name: "screen_width_px",
                table: "terminal_installations");

            migrationBuilder.DropColumn(
                name: "security_patch",
                table: "terminal_installations");

            migrationBuilder.DropColumn(
                name: "text_scale",
                table: "terminal_installations");

            migrationBuilder.DropColumn(
                name: "total_ram_bytes",
                table: "terminal_installations");

            migrationBuilder.DropColumn(
                name: "usable_height_dp",
                table: "terminal_installations");

            migrationBuilder.DropColumn(
                name: "usable_width_dp",
                table: "terminal_installations");

            migrationBuilder.DropColumn(
                name: "viewport_height_dp",
                table: "terminal_installations");

            migrationBuilder.DropColumn(
                name: "viewport_width_dp",
                table: "terminal_installations");
        }
    }
}
