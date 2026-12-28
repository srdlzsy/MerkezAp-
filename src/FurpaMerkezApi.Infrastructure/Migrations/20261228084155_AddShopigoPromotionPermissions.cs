using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace FurpaMerkezApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddShopigoPromotionPermissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "app_permissions",
                columns: new[] { "id", "code", "created_at_utc", "description", "name", "updated_at_utc" },
                values: new object[,]
                {
                    { new Guid("08b7a6f8-395a-f3d2-792a-93e2e280837b"), "ayar-islemleri.yeni-kasa-yonetimi.urun-gruplari", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "AyarIslemleri > YeniKasaYonetimi > Promosyon Ürün Gruplarını Yönet yetkisi.", "YeniKasaYonetimi Promosyon Ürün Gruplarını Yönet", null },
                    { new Guid("1a7da8af-5abe-b4f9-fccf-06cccb01eb06"), "ayar-islemleri.yeni-kasa-yonetimi.promosyon-create", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "AyarIslemleri > YeniKasaYonetimi > Promosyon Oluştur yetkisi.", "YeniKasaYonetimi Promosyon Oluştur", null },
                    { new Guid("49a29529-3580-b630-a6d8-cf3713e2082a"), "ayar-islemleri.yeni-kasa-yonetimi.promosyon-delete", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "AyarIslemleri > YeniKasaYonetimi > Promosyon Sil yetkisi.", "YeniKasaYonetimi Promosyon Sil", null },
                    { new Guid("4e56a226-81db-cf73-93e9-3633214d69c4"), "ayar-islemleri.yeni-kasa-yonetimi.musteri-gruplari", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "AyarIslemleri > YeniKasaYonetimi > Promosyon Müşteri Gruplarını Yönet yetkisi.", "YeniKasaYonetimi Promosyon Müşteri Gruplarını Yönet", null },
                    { new Guid("5042e7b8-9a0d-0133-414f-aabb423d1051"), "ayar-islemleri.yeni-kasa-yonetimi.promosyon-update", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "AyarIslemleri > YeniKasaYonetimi > Promosyon Düzenle yetkisi.", "YeniKasaYonetimi Promosyon Düzenle", null },
                    { new Guid("5a3a6d54-dce6-3ee7-6e3f-edaf02f2fadc"), "ayar-islemleri.yeni-kasa-yonetimi.promosyon-list", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "AyarIslemleri > YeniKasaYonetimi > Promosyonları Görüntüle yetkisi.", "YeniKasaYonetimi Promosyonları Görüntüle", null },
                    { new Guid("9bae11bc-36cf-1ce0-c6e3-b374d7dd4509"), "kasa-islemleri.yeni-kasa-analizleri.promosyon-analizi", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "KasaIslemleri > YeniKasaAnalizleri > Promosyon Analizi yetkisi.", "YeniKasaAnalizleri Promosyon Analizi", null },
                    { new Guid("a368fbe1-c9bf-42df-305a-c50677a5c7d1"), "ayar-islemleri.yeni-kasa-yonetimi.promosyon-publish", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "AyarIslemleri > YeniKasaYonetimi > Promosyon Yayınla ve Durdur yetkisi.", "YeniKasaYonetimi Promosyon Yayınla ve Durdur", null },
                    { new Guid("de5aacb1-9427-faee-88ae-671c43273fcb"), "ayar-islemleri.yeni-kasa-yonetimi.promosyon-haric", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "AyarIslemleri > YeniKasaYonetimi > İndirime Kapalı Ürünleri Yönet yetkisi.", "YeniKasaYonetimi İndirime Kapalı Ürünleri Yönet", null }
                });

            migrationBuilder.InsertData(
                table: "app_role_permissions",
                columns: new[] { "permission_id", "role_id", "assigned_at_utc" },
                values: new object[,]
                {
                    { new Guid("08b7a6f8-395a-f3d2-792a-93e2e280837b"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("1a7da8af-5abe-b4f9-fccf-06cccb01eb06"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("49a29529-3580-b630-a6d8-cf3713e2082a"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("4e56a226-81db-cf73-93e9-3633214d69c4"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("5042e7b8-9a0d-0133-414f-aabb423d1051"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("5a3a6d54-dce6-3ee7-6e3f-edaf02f2fadc"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("9bae11bc-36cf-1ce0-c6e3-b374d7dd4509"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("a368fbe1-c9bf-42df-305a-c50677a5c7d1"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("de5aacb1-9427-faee-88ae-671c43273fcb"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("08b7a6f8-395a-f3d2-792a-93e2e280837b"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("1a7da8af-5abe-b4f9-fccf-06cccb01eb06"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("49a29529-3580-b630-a6d8-cf3713e2082a"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("4e56a226-81db-cf73-93e9-3633214d69c4"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("5042e7b8-9a0d-0133-414f-aabb423d1051"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("5a3a6d54-dce6-3ee7-6e3f-edaf02f2fadc"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("9bae11bc-36cf-1ce0-c6e3-b374d7dd4509"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("a368fbe1-c9bf-42df-305a-c50677a5c7d1"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("de5aacb1-9427-faee-88ae-671c43273fcb"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("08b7a6f8-395a-f3d2-792a-93e2e280837b"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("1a7da8af-5abe-b4f9-fccf-06cccb01eb06"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("49a29529-3580-b630-a6d8-cf3713e2082a"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("4e56a226-81db-cf73-93e9-3633214d69c4"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("5042e7b8-9a0d-0133-414f-aabb423d1051"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("5a3a6d54-dce6-3ee7-6e3f-edaf02f2fadc"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("9bae11bc-36cf-1ce0-c6e3-b374d7dd4509"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("a368fbe1-c9bf-42df-305a-c50677a5c7d1"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("de5aacb1-9427-faee-88ae-671c43273fcb"));
        }
    }
}
