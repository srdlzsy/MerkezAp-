using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace FurpaMerkezApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAccountingMonitoringPermissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "app_permissions",
                columns: new[] { "id", "code", "created_at_utc", "description", "name", "updated_at_utc" },
                values: new object[,]
                {
                    { new Guid("17ddbab0-b7e9-b24c-379e-33958bba4e8c"), "muhasebe-islemleri.muhasebe-izleme-merkezi.page", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "MuhasebeIslemleri > MuhasebeIzlemeMerkezi > Sayfa yetkisi.", "MuhasebeIzlemeMerkezi Sayfa", null },
                    { new Guid("1c59b98c-871f-4786-af6d-a51a681d471b"), "muhasebe-islemleri.muhasebe-izleme-merkezi.list", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "MuhasebeIslemleri > MuhasebeIzlemeMerkezi > Listele yetkisi.", "MuhasebeIzlemeMerkezi Listele", null },
                    { new Guid("627c9583-806b-6d0f-6de8-f39a18e0506a"), "muhasebe-islemleri.muhasebe-izleme-merkezi.detail", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "MuhasebeIslemleri > MuhasebeIzlemeMerkezi > Detay yetkisi.", "MuhasebeIzlemeMerkezi Detay", null },
                    { new Guid("96a50375-7adb-a8d5-8aa8-27884c53638a"), "muhasebe-islemleri.muhasebe-izleme-merkezi.all-warehouses", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "MuhasebeIslemleri > MuhasebeIzlemeMerkezi > Tum Depolar yetkisi.", "MuhasebeIzlemeMerkezi Tum Depolar", null }
                });

            migrationBuilder.InsertData(
                table: "app_role_permissions",
                columns: new[] { "permission_id", "role_id", "assigned_at_utc" },
                values: new object[,]
                {
                    { new Guid("17ddbab0-b7e9-b24c-379e-33958bba4e8c"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("1c59b98c-871f-4786-af6d-a51a681d471b"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("627c9583-806b-6d0f-6de8-f39a18e0506a"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("96a50375-7adb-a8d5-8aa8-27884c53638a"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("17ddbab0-b7e9-b24c-379e-33958bba4e8c"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("1c59b98c-871f-4786-af6d-a51a681d471b"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("627c9583-806b-6d0f-6de8-f39a18e0506a"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("96a50375-7adb-a8d5-8aa8-27884c53638a"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("17ddbab0-b7e9-b24c-379e-33958bba4e8c"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("1c59b98c-871f-4786-af6d-a51a681d471b"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("627c9583-806b-6d0f-6de8-f39a18e0506a"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("96a50375-7adb-a8d5-8aa8-27884c53638a"));
        }
    }
}
