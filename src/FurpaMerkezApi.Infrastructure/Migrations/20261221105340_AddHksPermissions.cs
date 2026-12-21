using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace FurpaMerkezApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddHksPermissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "app_permissions",
                columns: new[] { "id", "code", "created_at_utc", "description", "name", "updated_at_utc" },
                values: new object[,]
                {
                    { new Guid("8b67ee68-76b7-b81c-f1cd-b4304cd75a4d"), "entegrasyon-islemleri.hks.notifications-view", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "EntegrasyonIslemleri > HalKayitSistemi > Bildirimleri Gor yetkisi.", "HalKayitSistemi Bildirimleri Gor", null },
                    { new Guid("aa7142aa-9e5a-96f9-829f-d2fcc30b888d"), "entegrasyon-islemleri.hks.page", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "EntegrasyonIslemleri > HalKayitSistemi > Sayfa yetkisi.", "HalKayitSistemi Sayfa", null },
                    { new Guid("e43b3096-1330-1193-56a1-90c800333ac8"), "entegrasyon-islemleri.hks.references-view", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "EntegrasyonIslemleri > HalKayitSistemi > Referanslari Gor yetkisi.", "HalKayitSistemi Referanslari Gor", null },
                    { new Guid("ffbd30f6-b55e-a0e9-7e71-5cc939667d79"), "entegrasyon-islemleri.hks.notifications-create", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "EntegrasyonIslemleri > HalKayitSistemi > Bildirim Kaydet yetkisi.", "HalKayitSistemi Bildirim Kaydet", null }
                });

            migrationBuilder.InsertData(
                table: "app_role_permissions",
                columns: new[] { "permission_id", "role_id", "assigned_at_utc" },
                values: new object[,]
                {
                    { new Guid("8b67ee68-76b7-b81c-f1cd-b4304cd75a4d"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("aa7142aa-9e5a-96f9-829f-d2fcc30b888d"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("e43b3096-1330-1193-56a1-90c800333ac8"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("ffbd30f6-b55e-a0e9-7e71-5cc939667d79"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("8b67ee68-76b7-b81c-f1cd-b4304cd75a4d"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("aa7142aa-9e5a-96f9-829f-d2fcc30b888d"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("e43b3096-1330-1193-56a1-90c800333ac8"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("ffbd30f6-b55e-a0e9-7e71-5cc939667d79"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("8b67ee68-76b7-b81c-f1cd-b4304cd75a4d"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("aa7142aa-9e5a-96f9-829f-d2fcc30b888d"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("e43b3096-1330-1193-56a1-90c800333ac8"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("ffbd30f6-b55e-a0e9-7e71-5cc939667d79"));
        }
    }
}
