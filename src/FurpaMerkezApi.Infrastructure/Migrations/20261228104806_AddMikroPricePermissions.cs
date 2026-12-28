using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace FurpaMerkezApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddMikroPricePermissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "app_permissions",
                columns: new[] { "id", "code", "created_at_utc", "description", "name", "updated_at_utc" },
                values: new object[,]
                {
                    { new Guid("21313cb1-51be-ee32-f26d-8f24d85e5299"), "duzeltme-islemleri.mikro-evrak-duzenleme.price-all-warehouses", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Tüm Depoların Fiyatlarına Eriş yetkisi.", "MikroEvrakDuzenleme Tüm Depoların Fiyatlarına Eriş", null },
                    { new Guid("6dc6c8c6-907d-c9cd-adcf-bd40183c2532"), "duzeltme-islemleri.mikro-evrak-duzenleme.price-view", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Satış Fiyatlarını Gör yetkisi.", "MikroEvrakDuzenleme Satış Fiyatlarını Gör", null },
                    { new Guid("6f40c3f7-7b22-dd82-f8eb-520c809150eb"), "duzeltme-islemleri.mikro-evrak-duzenleme.price-delete", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Satış Fiyatını Pasifleştir yetkisi.", "MikroEvrakDuzenleme Satış Fiyatını Pasifleştir", null },
                    { new Guid("920b4863-74f2-ece8-d686-7c3dfc52e177"), "duzeltme-islemleri.mikro-evrak-duzenleme.price-manage", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Satış Fiyatını Değiştir yetkisi.", "MikroEvrakDuzenleme Satış Fiyatını Değiştir", null },
                    { new Guid("9e3199e1-4208-86e6-a714-827235ca056b"), "duzeltme-islemleri.mikro-evrak-duzenleme.price-general-manage", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Genel Fiyatı Yönet (Depo 0) yetkisi.", "MikroEvrakDuzenleme Genel Fiyatı Yönet (Depo 0)", null },
                    { new Guid("ba8e5b9e-a390-24a3-7c0d-9a918f0e5371"), "duzeltme-islemleri.mikro-evrak-duzenleme.price-history-view", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Fiyat Geçmişini Gör yetkisi.", "MikroEvrakDuzenleme Fiyat Geçmişini Gör", null },
                    { new Guid("fb8aa80f-b30e-2159-586b-fcf26c895b9b"), "duzeltme-islemleri.mikro-evrak-duzenleme.price-bulk-manage", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Toplu Fiyat Değiştir yetkisi.", "MikroEvrakDuzenleme Toplu Fiyat Değiştir", null }
                });

            migrationBuilder.InsertData(
                table: "app_role_permissions",
                columns: new[] { "permission_id", "role_id", "assigned_at_utc" },
                values: new object[,]
                {
                    { new Guid("21313cb1-51be-ee32-f26d-8f24d85e5299"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("6dc6c8c6-907d-c9cd-adcf-bd40183c2532"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("6f40c3f7-7b22-dd82-f8eb-520c809150eb"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("920b4863-74f2-ece8-d686-7c3dfc52e177"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("9e3199e1-4208-86e6-a714-827235ca056b"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("ba8e5b9e-a390-24a3-7c0d-9a918f0e5371"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("fb8aa80f-b30e-2159-586b-fcf26c895b9b"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("21313cb1-51be-ee32-f26d-8f24d85e5299"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("6dc6c8c6-907d-c9cd-adcf-bd40183c2532"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("6f40c3f7-7b22-dd82-f8eb-520c809150eb"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("920b4863-74f2-ece8-d686-7c3dfc52e177"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("9e3199e1-4208-86e6-a714-827235ca056b"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("ba8e5b9e-a390-24a3-7c0d-9a918f0e5371"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("fb8aa80f-b30e-2159-586b-fcf26c895b9b"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("21313cb1-51be-ee32-f26d-8f24d85e5299"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("6dc6c8c6-907d-c9cd-adcf-bd40183c2532"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("6f40c3f7-7b22-dd82-f8eb-520c809150eb"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("920b4863-74f2-ece8-d686-7c3dfc52e177"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("9e3199e1-4208-86e6-a714-827235ca056b"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("ba8e5b9e-a390-24a3-7c0d-9a918f0e5371"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("fb8aa80f-b30e-2159-586b-fcf26c895b9b"));
        }
    }
}
