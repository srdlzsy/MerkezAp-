using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace FurpaMerkezApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddApiRuntimeSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "api_runtime_setting_audits",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    section_name = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    action = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    previous_value_json = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    new_value_json = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    previous_version = table.Column<int>(type: "int", nullable: true),
                    new_version = table.Column<int>(type: "int", nullable: true),
                    changed_by = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    changed_at_utc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    change_reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_api_runtime_setting_audits", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "api_runtime_settings",
                columns: table => new
                {
                    section_name = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    value_json = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    version = table.Column<int>(type: "int", nullable: false),
                    is_active = table.Column<bool>(type: "bit", nullable: false),
                    updated_by = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    change_reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_api_runtime_settings", x => x.section_name);
                });

            migrationBuilder.InsertData(
                table: "app_permissions",
                columns: new[] { "id", "code", "created_at_utc", "description", "name", "updated_at_utc" },
                values: new object[,]
                {
                    { new Guid("38cab5c7-7f79-8294-1085-057d2f0329a4"), "ayar-islemleri.api-ayarlari.critical-settings", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "AyarIslemleri > ApiAyarlari > Kritik Ayarlari Degistir yetkisi.", "ApiAyarlari Kritik Ayarlari Degistir", null },
                    { new Guid("4290df6c-fa94-6fdf-8f98-0c6a6a15c713"), "ayar-islemleri.api-ayarlari.detail", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "AyarIslemleri > ApiAyarlari > Detay yetkisi.", "ApiAyarlari Detay", null },
                    { new Guid("8bbeab37-3532-13e7-8a74-0da9bc00e2da"), "ayar-islemleri.api-ayarlari.update", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "AyarIslemleri > ApiAyarlari > Guncelle yetkisi.", "ApiAyarlari Guncelle", null },
                    { new Guid("a6426564-04fb-9336-33af-eb843833e20d"), "ayar-islemleri.api-ayarlari.list", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "AyarIslemleri > ApiAyarlari > Listele yetkisi.", "ApiAyarlari Listele", null },
                    { new Guid("c2e70687-2ffa-5aea-2f80-5a8061c36f05"), "ayar-islemleri.api-ayarlari.manage", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "AyarIslemleri > ApiAyarlari > Yonet yetkisi.", "ApiAyarlari Yonet", null }
                });

            migrationBuilder.InsertData(
                table: "app_role_permissions",
                columns: new[] { "permission_id", "role_id", "assigned_at_utc" },
                values: new object[,]
                {
                    { new Guid("38cab5c7-7f79-8294-1085-057d2f0329a4"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("4290df6c-fa94-6fdf-8f98-0c6a6a15c713"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("8bbeab37-3532-13e7-8a74-0da9bc00e2da"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("a6426564-04fb-9336-33af-eb843833e20d"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("c2e70687-2ffa-5aea-2f80-5a8061c36f05"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) }
                });

            migrationBuilder.CreateIndex(
                name: "IX_api_runtime_setting_audits_section_changed",
                table: "api_runtime_setting_audits",
                columns: new[] { "section_name", "changed_at_utc" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "IX_api_runtime_settings_active_updated",
                table: "api_runtime_settings",
                columns: new[] { "is_active", "updated_at_utc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "api_runtime_setting_audits");

            migrationBuilder.DropTable(
                name: "api_runtime_settings");

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("38cab5c7-7f79-8294-1085-057d2f0329a4"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("4290df6c-fa94-6fdf-8f98-0c6a6a15c713"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("8bbeab37-3532-13e7-8a74-0da9bc00e2da"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("a6426564-04fb-9336-33af-eb843833e20d"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("c2e70687-2ffa-5aea-2f80-5a8061c36f05"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("38cab5c7-7f79-8294-1085-057d2f0329a4"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("4290df6c-fa94-6fdf-8f98-0c6a6a15c713"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("8bbeab37-3532-13e7-8a74-0da9bc00e2da"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("a6426564-04fb-9336-33af-eb843833e20d"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("c2e70687-2ffa-5aea-2f80-5a8061c36f05"));
        }
    }
}
