using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace FurpaMerkezApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SplitTrendyolGoAndMikroEditorPermissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TABLE #LegacyPermissionAssignments
                (
                    role_id uniqueidentifier NOT NULL,
                    permission_code nvarchar(200) NOT NULL
                );

                INSERT INTO #LegacyPermissionAssignments (role_id, permission_code)
                SELECT rp.role_id, p.code
                FROM dbo.app_role_permissions rp
                INNER JOIN dbo.app_permissions p ON p.id = rp.permission_id
                WHERE p.code IN
                (
                    N'entegrasyon-islemleri.trendyol-go.list',
                    N'entegrasyon-islemleri.trendyol-go.detail',
                    N'entegrasyon-islemleri.trendyol-go.update',
                    N'duzeltme-islemleri.mikro-evrak-duzenleme.list',
                    N'duzeltme-islemleri.mikro-evrak-duzenleme.detail',
                    N'duzeltme-islemleri.mikro-evrak-duzenleme.update',
                    N'duzeltme-islemleri.mikro-evrak-duzenleme.delete'
                );

                DELETE rp
                FROM dbo.app_role_permissions rp
                INNER JOIN dbo.app_permissions p ON p.id = rp.permission_id
                WHERE p.code IN
                (
                    N'entegrasyon-islemleri.trendyol-go.list',
                    N'entegrasyon-islemleri.trendyol-go.detail',
                    N'entegrasyon-islemleri.trendyol-go.update',
                    N'duzeltme-islemleri.mikro-evrak-duzenleme.list',
                    N'duzeltme-islemleri.mikro-evrak-duzenleme.detail',
                    N'duzeltme-islemleri.mikro-evrak-duzenleme.update',
                    N'duzeltme-islemleri.mikro-evrak-duzenleme.delete'
                );
                """);

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("2f7527cd-497f-48b9-9188-399d18b42614"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("8af7c4b4-f27d-ccb4-88dc-3668b09b709a"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("9d824ac7-7354-7184-c824-efd0122e5491"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("9ffcf087-2f26-584c-4d92-e4abf2655bf5"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("d68e59be-25fa-4ca2-b223-bd5ee887d732"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("e5e3e8c2-9405-68ee-5ef6-2cb1fd77617f"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("eff6075a-bfb4-5e21-a409-93bacf8eba9b"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("2f7527cd-497f-48b9-9188-399d18b42614"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("8af7c4b4-f27d-ccb4-88dc-3668b09b709a"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("9d824ac7-7354-7184-c824-efd0122e5491"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("9ffcf087-2f26-584c-4d92-e4abf2655bf5"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("d68e59be-25fa-4ca2-b223-bd5ee887d732"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("e5e3e8c2-9405-68ee-5ef6-2cb1fd77617f"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("eff6075a-bfb4-5e21-a409-93bacf8eba9b"));

            migrationBuilder.InsertData(
                table: "app_permissions",
                columns: new[] { "id", "code", "created_at_utc", "description", "name", "updated_at_utc" },
                values: new object[,]
                {
                    { new Guid("0094be30-827c-59ea-c48f-84c8d6038018"), "duzeltme-islemleri.mikro-evrak-duzenleme.inventory-count-manage", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Sayim Sonucunu Yonet yetkisi.", "MikroEvrakDuzenleme Sayim Sonucunu Yonet", null },
                    { new Guid("0fd29e6d-8b87-8eb8-6d65-4e77926469ab"), "entegrasyon-islemleri.trendyol-go.all-warehouses", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "EntegrasyonIslemleri > TrendyolGo > Tum Depolar yetkisi.", "TrendyolGo Tum Depolar", null },
                    { new Guid("110b17e0-2504-f336-c3b1-8d5f323902fc"), "duzeltme-islemleri.mikro-evrak-duzenleme.warehouse-order-manage", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Depo Siparisini Yonet yetkisi.", "MikroEvrakDuzenleme Depo Siparisini Yonet", null },
                    { new Guid("1286d1ed-e7a3-5797-b7c3-0e0f29ef7645"), "entegrasyon-islemleri.trendyol-go.price-stock-manage", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "EntegrasyonIslemleri > TrendyolGo > Fiyat ve Stok Gonder yetkisi.", "TrendyolGo Fiyat ve Stok Gonder", null },
                    { new Guid("1b14888a-2f42-1987-71ee-d7af5f459fc0"), "duzeltme-islemleri.mikro-evrak-duzenleme.customer-card-manage", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Cari Kartini Yonet yetkisi.", "MikroEvrakDuzenleme Cari Kartini Yonet", null },
                    { new Guid("1cbd000c-0c88-94a5-0f93-db8dd5ffff40"), "entegrasyon-islemleri.trendyol-go.claims-view", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "EntegrasyonIslemleri > TrendyolGo > Iadeleri Gor yetkisi.", "TrendyolGo Iadeleri Gor", null },
                    { new Guid("1fd27bf4-a195-879b-3871-a52f91b1fc09"), "entegrasyon-islemleri.trendyol-go.management-manage", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "EntegrasyonIslemleri > TrendyolGo > Yonetimi Degistir yetkisi.", "TrendyolGo Yonetimi Degistir", null },
                    { new Guid("25315c70-b2f8-9b5c-9400-5d8aee898941"), "entegrasyon-islemleri.trendyol-go.store-products-view", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "EntegrasyonIslemleri > TrendyolGo > Magaza Urunlerini Gor yetkisi.", "TrendyolGo Magaza Urunlerini Gor", null },
                    { new Guid("2b5c20ca-5074-db83-00d7-38924ac04736"), "duzeltme-islemleri.mikro-evrak-duzenleme.customer-movement-view", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Cari Hareketini Gor yetkisi.", "MikroEvrakDuzenleme Cari Hareketini Gor", null },
                    { new Guid("2b658501-ee77-4df5-5e6b-fa6c28b4aa31"), "entegrasyon-islemleri.trendyol-go.orders-view", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "EntegrasyonIslemleri > TrendyolGo > Siparisleri Gor yetkisi.", "TrendyolGo Siparisleri Gor", null },
                    { new Guid("2e8c4ba9-ceca-3374-5767-cd8e1447828e"), "duzeltme-islemleri.mikro-evrak-duzenleme.warehouse-order-view", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Depo Siparisini Gor yetkisi.", "MikroEvrakDuzenleme Depo Siparisini Gor", null },
                    { new Guid("30222eb8-c7e1-bc6d-a408-b55d3bfc86f3"), "entegrasyon-islemleri.trendyol-go.advanced-view", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "EntegrasyonIslemleri > TrendyolGo > Diger Islemleri Gor yetkisi.", "TrendyolGo Diger Islemleri Gor", null },
                    { new Guid("30560d3f-b356-5fd0-0495-ff666dcb9cb8"), "entegrasyon-islemleri.trendyol-go.catalog-view", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "EntegrasyonIslemleri > TrendyolGo > Katalogu Gor yetkisi.", "TrendyolGo Katalogu Gor", null },
                    { new Guid("344b83ce-a3b5-9049-a1aa-6923259fc964"), "duzeltme-islemleri.mikro-evrak-duzenleme.customer-movement-manage", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Cari Hareketini Yonet yetkisi.", "MikroEvrakDuzenleme Cari Hareketini Yonet", null },
                    { new Guid("35a9e7a5-cac7-6280-319d-be40bea63651"), "entegrasyon-islemleri.trendyol-go.orders-manage", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "EntegrasyonIslemleri > TrendyolGo > Siparisleri Yonet yetkisi.", "TrendyolGo Siparisleri Yonet", null },
                    { new Guid("393bcffa-106d-350f-3921-1b3724924c4e"), "duzeltme-islemleri.mikro-evrak-duzenleme.company-order-delete", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Firma Siparisini Sil yetkisi.", "MikroEvrakDuzenleme Firma Siparisini Sil", null },
                    { new Guid("439585ba-c62b-6ab5-f378-156fd40f7887"), "duzeltme-islemleri.mikro-evrak-duzenleme.customer-movement-delete", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Cari Hareketini Sil yetkisi.", "MikroEvrakDuzenleme Cari Hareketini Sil", null },
                    { new Guid("505abbc2-e8a7-f5c4-8867-870bb489a3ce"), "entegrasyon-islemleri.trendyol-go.catalog-manage", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "EntegrasyonIslemleri > TrendyolGo > Katalogu Yonet yetkisi.", "TrendyolGo Katalogu Yonet", null },
                    { new Guid("6a2e2195-ed0a-728f-955a-5b18326b36c0"), "duzeltme-islemleri.mikro-evrak-duzenleme.company-order-manage", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Firma Siparisini Yonet yetkisi.", "MikroEvrakDuzenleme Firma Siparisini Yonet", null },
                    { new Guid("7cbb1aef-8851-3403-a344-32d481541bce"), "entegrasyon-islemleri.trendyol-go.advanced-manage", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "EntegrasyonIslemleri > TrendyolGo > Diger Islemleri Yonet yetkisi.", "TrendyolGo Diger Islemleri Yonet", null },
                    { new Guid("7cda249b-fe40-ac45-6c63-99540319e290"), "duzeltme-islemleri.mikro-evrak-duzenleme.banknote-track-view", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Banknot Takibini Gor yetkisi.", "MikroEvrakDuzenleme Banknot Takibini Gor", null },
                    { new Guid("83083419-477a-ee08-bc70-3e96585bf692"), "duzeltme-islemleri.mikro-evrak-duzenleme.stock-card-view", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Stok Kartini Gor yetkisi.", "MikroEvrakDuzenleme Stok Kartini Gor", null },
                    { new Guid("840efde4-fc74-1867-ba83-61eca97569ce"), "duzeltme-islemleri.mikro-evrak-duzenleme.banknote-track-delete", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Banknot Takibini Sil yetkisi.", "MikroEvrakDuzenleme Banknot Takibini Sil", null },
                    { new Guid("86e13703-29e0-5e9c-05d0-5ed2c3b77338"), "entegrasyon-islemleri.trendyol-go.workflows-view", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "EntegrasyonIslemleri > TrendyolGo > Islem Takibini Gor yetkisi.", "TrendyolGo Islem Takibini Gor", null },
                    { new Guid("909b688f-9efb-2aba-604f-69e93d1809c0"), "duzeltme-islemleri.mikro-evrak-duzenleme.company-order-view", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Firma Siparisini Gor yetkisi.", "MikroEvrakDuzenleme Firma Siparisini Gor", null },
                    { new Guid("92f72dae-7ae3-ba20-5f53-f633fee1902f"), "duzeltme-islemleri.mikro-evrak-duzenleme.inventory-count-view", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Sayim Sonucunu Gor yetkisi.", "MikroEvrakDuzenleme Sayim Sonucunu Gor", null },
                    { new Guid("97fed7b7-d61d-8621-dbd6-8b293925f3f3"), "entegrasyon-islemleri.trendyol-go.store-products-manage", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "EntegrasyonIslemleri > TrendyolGo > Magaza Urunlerini Yonet yetkisi.", "TrendyolGo Magaza Urunlerini Yonet", null },
                    { new Guid("a3784902-f9cf-8fbe-4ac2-58cc55ac428f"), "duzeltme-islemleri.mikro-evrak-duzenleme.stock-card-manage", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Stok Kartini Yonet yetkisi.", "MikroEvrakDuzenleme Stok Kartini Yonet", null },
                    { new Guid("a95b499f-f497-e21a-b4c5-46540e479f15"), "duzeltme-islemleri.mikro-evrak-duzenleme.warehouse-card-view", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Depo Kartini Gor yetkisi.", "MikroEvrakDuzenleme Depo Kartini Gor", null },
                    { new Guid("ba85a8d7-6130-0d3a-5b61-660e7b9c00a4"), "duzeltme-islemleri.mikro-evrak-duzenleme.warehouse-order-delete", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Depo Siparisini Sil yetkisi.", "MikroEvrakDuzenleme Depo Siparisini Sil", null },
                    { new Guid("cbad7c0b-5bc6-1e76-19ce-cd2be58f423c"), "entegrasyon-islemleri.trendyol-go.price-stock-view", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "EntegrasyonIslemleri > TrendyolGo > Fiyat ve Stogu Gor yetkisi.", "TrendyolGo Fiyat ve Stogu Gor", null },
                    { new Guid("d4190abc-3091-fe47-702d-ac61c3d87371"), "duzeltme-islemleri.mikro-evrak-duzenleme.stock-movement-view", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Stok Hareketini Gor yetkisi.", "MikroEvrakDuzenleme Stok Hareketini Gor", null },
                    { new Guid("d6549de3-5669-3996-5cc0-e1681c6dd633"), "duzeltme-islemleri.mikro-evrak-duzenleme.customer-card-view", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Cari Kartini Gor yetkisi.", "MikroEvrakDuzenleme Cari Kartini Gor", null },
                    { new Guid("dd0448db-0d98-2af0-a71c-73b84a336028"), "duzeltme-islemleri.mikro-evrak-duzenleme.stock-movement-delete", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Stok Hareketini Sil yetkisi.", "MikroEvrakDuzenleme Stok Hareketini Sil", null },
                    { new Guid("dff5079f-fa49-f3a3-7db8-638c7fe5cad1"), "duzeltme-islemleri.mikro-evrak-duzenleme.warehouse-card-manage", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Depo Kartini Yonet yetkisi.", "MikroEvrakDuzenleme Depo Kartini Yonet", null },
                    { new Guid("ece6af51-b298-7a2d-e334-558a38698c61"), "duzeltme-islemleri.mikro-evrak-duzenleme.stock-movement-manage", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Stok Hareketini Yonet yetkisi.", "MikroEvrakDuzenleme Stok Hareketini Yonet", null },
                    { new Guid("ed64002f-4aa0-d604-50b5-9ab6a8217cbe"), "entegrasyon-islemleri.trendyol-go.management-view", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "EntegrasyonIslemleri > TrendyolGo > Yonetimi Gor yetkisi.", "TrendyolGo Yonetimi Gor", null },
                    { new Guid("efbe141b-881c-4a75-ae6e-b6b069319bf4"), "entegrasyon-islemleri.trendyol-go.workflows-manage", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "EntegrasyonIslemleri > TrendyolGo > Islem Takibini Yonet yetkisi.", "TrendyolGo Islem Takibini Yonet", null },
                    { new Guid("f7a127cd-a24f-e8f9-6f80-e34254649078"), "duzeltme-islemleri.mikro-evrak-duzenleme.banknote-track-manage", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Banknot Takibini Yonet yetkisi.", "MikroEvrakDuzenleme Banknot Takibini Yonet", null },
                    { new Guid("f88ba3d2-ca66-ac36-55de-7a1205e3990c"), "entegrasyon-islemleri.trendyol-go.claims-manage", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "EntegrasyonIslemleri > TrendyolGo > Iadeleri Yonet yetkisi.", "TrendyolGo Iadeleri Yonet", null }
                });

            migrationBuilder.InsertData(
                table: "app_role_permissions",
                columns: new[] { "permission_id", "role_id", "assigned_at_utc" },
                values: new object[,]
                {
                    { new Guid("0094be30-827c-59ea-c48f-84c8d6038018"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("0fd29e6d-8b87-8eb8-6d65-4e77926469ab"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("110b17e0-2504-f336-c3b1-8d5f323902fc"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("1286d1ed-e7a3-5797-b7c3-0e0f29ef7645"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("1b14888a-2f42-1987-71ee-d7af5f459fc0"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("1cbd000c-0c88-94a5-0f93-db8dd5ffff40"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("1fd27bf4-a195-879b-3871-a52f91b1fc09"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("25315c70-b2f8-9b5c-9400-5d8aee898941"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("2b5c20ca-5074-db83-00d7-38924ac04736"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("2b658501-ee77-4df5-5e6b-fa6c28b4aa31"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("2e8c4ba9-ceca-3374-5767-cd8e1447828e"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("30222eb8-c7e1-bc6d-a408-b55d3bfc86f3"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("30560d3f-b356-5fd0-0495-ff666dcb9cb8"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("344b83ce-a3b5-9049-a1aa-6923259fc964"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("35a9e7a5-cac7-6280-319d-be40bea63651"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("393bcffa-106d-350f-3921-1b3724924c4e"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("439585ba-c62b-6ab5-f378-156fd40f7887"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("505abbc2-e8a7-f5c4-8867-870bb489a3ce"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("6a2e2195-ed0a-728f-955a-5b18326b36c0"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("7cbb1aef-8851-3403-a344-32d481541bce"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("7cda249b-fe40-ac45-6c63-99540319e290"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("83083419-477a-ee08-bc70-3e96585bf692"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("840efde4-fc74-1867-ba83-61eca97569ce"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("86e13703-29e0-5e9c-05d0-5ed2c3b77338"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("909b688f-9efb-2aba-604f-69e93d1809c0"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("92f72dae-7ae3-ba20-5f53-f633fee1902f"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("97fed7b7-d61d-8621-dbd6-8b293925f3f3"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("a3784902-f9cf-8fbe-4ac2-58cc55ac428f"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("a95b499f-f497-e21a-b4c5-46540e479f15"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("ba85a8d7-6130-0d3a-5b61-660e7b9c00a4"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("cbad7c0b-5bc6-1e76-19ce-cd2be58f423c"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("d4190abc-3091-fe47-702d-ac61c3d87371"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("d6549de3-5669-3996-5cc0-e1681c6dd633"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("dd0448db-0d98-2af0-a71c-73b84a336028"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("dff5079f-fa49-f3a3-7db8-638c7fe5cad1"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("ece6af51-b298-7a2d-e334-558a38698c61"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("ed64002f-4aa0-d604-50b5-9ab6a8217cbe"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("efbe141b-881c-4a75-ae6e-b6b069319bf4"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("f7a127cd-a24f-e8f9-6f80-e34254649078"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("f88ba3d2-ca66-ac36-55de-7a1205e3990c"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) }
                });

            migrationBuilder.Sql("""
                DECLARE @AssignedAtUtc datetime2 = SYSUTCDATETIME();

                INSERT INTO dbo.app_role_permissions (role_id, permission_id, assigned_at_utc)
                SELECT DISTINCT legacy.role_id, permission.id, @AssignedAtUtc
                FROM #LegacyPermissionAssignments legacy
                INNER JOIN dbo.app_permissions permission ON
                    (
                        legacy.permission_code IN
                        (
                            N'entegrasyon-islemleri.trendyol-go.list',
                            N'entegrasyon-islemleri.trendyol-go.detail'
                        )
                        AND permission.code IN
                        (
                            N'entegrasyon-islemleri.trendyol-go.orders-view',
                            N'entegrasyon-islemleri.trendyol-go.claims-view',
                            N'entegrasyon-islemleri.trendyol-go.price-stock-view',
                            N'entegrasyon-islemleri.trendyol-go.store-products-view',
                            N'entegrasyon-islemleri.trendyol-go.catalog-view',
                            N'entegrasyon-islemleri.trendyol-go.workflows-view',
                            N'entegrasyon-islemleri.trendyol-go.management-view',
                            N'entegrasyon-islemleri.trendyol-go.advanced-view'
                        )
                    )
                    OR
                    (
                        legacy.permission_code = N'entegrasyon-islemleri.trendyol-go.update'
                        AND permission.code IN
                        (
                            N'entegrasyon-islemleri.trendyol-go.orders-manage',
                            N'entegrasyon-islemleri.trendyol-go.claims-manage',
                            N'entegrasyon-islemleri.trendyol-go.price-stock-manage',
                            N'entegrasyon-islemleri.trendyol-go.store-products-manage',
                            N'entegrasyon-islemleri.trendyol-go.catalog-manage',
                            N'entegrasyon-islemleri.trendyol-go.workflows-manage',
                            N'entegrasyon-islemleri.trendyol-go.management-manage',
                            N'entegrasyon-islemleri.trendyol-go.advanced-manage'
                        )
                    )
                    OR
                    (
                        legacy.permission_code LIKE N'entegrasyon-islemleri.trendyol-go.%'
                        AND permission.code = N'entegrasyon-islemleri.trendyol-go.all-warehouses'
                    )
                WHERE NOT EXISTS
                  (
                      SELECT 1 FROM dbo.app_role_permissions existing
                      WHERE existing.role_id = legacy.role_id AND existing.permission_id = permission.id
                  );

                INSERT INTO dbo.app_role_permissions (role_id, permission_id, assigned_at_utc)
                SELECT DISTINCT legacy.role_id, permission.id, @AssignedAtUtc
                FROM #LegacyPermissionAssignments legacy
                INNER JOIN dbo.app_permissions permission ON
                    (
                        legacy.permission_code IN
                        (
                            N'duzeltme-islemleri.mikro-evrak-duzenleme.list',
                            N'duzeltme-islemleri.mikro-evrak-duzenleme.detail'
                        )
                        AND permission.code LIKE N'duzeltme-islemleri.mikro-evrak-duzenleme.%-view'
                    )
                    OR
                    (
                        legacy.permission_code = N'duzeltme-islemleri.mikro-evrak-duzenleme.update'
                        AND permission.code LIKE N'duzeltme-islemleri.mikro-evrak-duzenleme.%-manage'
                    )
                    OR
                    (
                        legacy.permission_code = N'duzeltme-islemleri.mikro-evrak-duzenleme.delete'
                        AND permission.code LIKE N'duzeltme-islemleri.mikro-evrak-duzenleme.%-delete'
                    )
                WHERE NOT EXISTS
                (
                    SELECT 1 FROM dbo.app_role_permissions existing
                    WHERE existing.role_id = legacy.role_id AND existing.permission_id = permission.id
                );

                DROP TABLE #LegacyPermissionAssignments;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TABLE #GranularPermissionAssignments
                (
                    role_id uniqueidentifier NOT NULL,
                    permission_code nvarchar(200) NOT NULL
                );

                INSERT INTO #GranularPermissionAssignments (role_id, permission_code)
                SELECT rp.role_id, p.code
                FROM dbo.app_role_permissions rp
                INNER JOIN dbo.app_permissions p ON p.id = rp.permission_id
                WHERE
                    (p.code LIKE N'entegrasyon-islemleri.trendyol-go.%-view')
                    OR (p.code LIKE N'entegrasyon-islemleri.trendyol-go.%-manage')
                    OR (p.code = N'entegrasyon-islemleri.trendyol-go.all-warehouses')
                    OR (p.code LIKE N'duzeltme-islemleri.mikro-evrak-duzenleme.%-view')
                    OR (p.code LIKE N'duzeltme-islemleri.mikro-evrak-duzenleme.%-manage')
                    OR (p.code LIKE N'duzeltme-islemleri.mikro-evrak-duzenleme.%-delete');

                DELETE rp
                FROM dbo.app_role_permissions rp
                INNER JOIN dbo.app_permissions p ON p.id = rp.permission_id
                WHERE
                    (p.code LIKE N'entegrasyon-islemleri.trendyol-go.%-view')
                    OR (p.code LIKE N'entegrasyon-islemleri.trendyol-go.%-manage')
                    OR (p.code = N'entegrasyon-islemleri.trendyol-go.all-warehouses')
                    OR (p.code LIKE N'duzeltme-islemleri.mikro-evrak-duzenleme.%-view')
                    OR (p.code LIKE N'duzeltme-islemleri.mikro-evrak-duzenleme.%-manage')
                    OR (p.code LIKE N'duzeltme-islemleri.mikro-evrak-duzenleme.%-delete');
                """);

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("0094be30-827c-59ea-c48f-84c8d6038018"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("0fd29e6d-8b87-8eb8-6d65-4e77926469ab"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("110b17e0-2504-f336-c3b1-8d5f323902fc"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("1286d1ed-e7a3-5797-b7c3-0e0f29ef7645"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("1b14888a-2f42-1987-71ee-d7af5f459fc0"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("1cbd000c-0c88-94a5-0f93-db8dd5ffff40"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("1fd27bf4-a195-879b-3871-a52f91b1fc09"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("25315c70-b2f8-9b5c-9400-5d8aee898941"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("2b5c20ca-5074-db83-00d7-38924ac04736"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("2b658501-ee77-4df5-5e6b-fa6c28b4aa31"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("2e8c4ba9-ceca-3374-5767-cd8e1447828e"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("30222eb8-c7e1-bc6d-a408-b55d3bfc86f3"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("30560d3f-b356-5fd0-0495-ff666dcb9cb8"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("344b83ce-a3b5-9049-a1aa-6923259fc964"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("35a9e7a5-cac7-6280-319d-be40bea63651"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("393bcffa-106d-350f-3921-1b3724924c4e"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("439585ba-c62b-6ab5-f378-156fd40f7887"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("505abbc2-e8a7-f5c4-8867-870bb489a3ce"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("6a2e2195-ed0a-728f-955a-5b18326b36c0"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("7cbb1aef-8851-3403-a344-32d481541bce"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("7cda249b-fe40-ac45-6c63-99540319e290"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("83083419-477a-ee08-bc70-3e96585bf692"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("840efde4-fc74-1867-ba83-61eca97569ce"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("86e13703-29e0-5e9c-05d0-5ed2c3b77338"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("909b688f-9efb-2aba-604f-69e93d1809c0"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("92f72dae-7ae3-ba20-5f53-f633fee1902f"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("97fed7b7-d61d-8621-dbd6-8b293925f3f3"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("a3784902-f9cf-8fbe-4ac2-58cc55ac428f"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("a95b499f-f497-e21a-b4c5-46540e479f15"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("ba85a8d7-6130-0d3a-5b61-660e7b9c00a4"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("cbad7c0b-5bc6-1e76-19ce-cd2be58f423c"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("d4190abc-3091-fe47-702d-ac61c3d87371"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("d6549de3-5669-3996-5cc0-e1681c6dd633"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("dd0448db-0d98-2af0-a71c-73b84a336028"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("dff5079f-fa49-f3a3-7db8-638c7fe5cad1"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("ece6af51-b298-7a2d-e334-558a38698c61"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("ed64002f-4aa0-d604-50b5-9ab6a8217cbe"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("efbe141b-881c-4a75-ae6e-b6b069319bf4"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("f7a127cd-a24f-e8f9-6f80-e34254649078"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("f88ba3d2-ca66-ac36-55de-7a1205e3990c"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("0094be30-827c-59ea-c48f-84c8d6038018"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("0fd29e6d-8b87-8eb8-6d65-4e77926469ab"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("110b17e0-2504-f336-c3b1-8d5f323902fc"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("1286d1ed-e7a3-5797-b7c3-0e0f29ef7645"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("1b14888a-2f42-1987-71ee-d7af5f459fc0"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("1cbd000c-0c88-94a5-0f93-db8dd5ffff40"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("1fd27bf4-a195-879b-3871-a52f91b1fc09"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("25315c70-b2f8-9b5c-9400-5d8aee898941"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("2b5c20ca-5074-db83-00d7-38924ac04736"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("2b658501-ee77-4df5-5e6b-fa6c28b4aa31"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("2e8c4ba9-ceca-3374-5767-cd8e1447828e"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("30222eb8-c7e1-bc6d-a408-b55d3bfc86f3"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("30560d3f-b356-5fd0-0495-ff666dcb9cb8"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("344b83ce-a3b5-9049-a1aa-6923259fc964"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("35a9e7a5-cac7-6280-319d-be40bea63651"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("393bcffa-106d-350f-3921-1b3724924c4e"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("439585ba-c62b-6ab5-f378-156fd40f7887"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("505abbc2-e8a7-f5c4-8867-870bb489a3ce"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("6a2e2195-ed0a-728f-955a-5b18326b36c0"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("7cbb1aef-8851-3403-a344-32d481541bce"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("7cda249b-fe40-ac45-6c63-99540319e290"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("83083419-477a-ee08-bc70-3e96585bf692"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("840efde4-fc74-1867-ba83-61eca97569ce"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("86e13703-29e0-5e9c-05d0-5ed2c3b77338"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("909b688f-9efb-2aba-604f-69e93d1809c0"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("92f72dae-7ae3-ba20-5f53-f633fee1902f"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("97fed7b7-d61d-8621-dbd6-8b293925f3f3"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("a3784902-f9cf-8fbe-4ac2-58cc55ac428f"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("a95b499f-f497-e21a-b4c5-46540e479f15"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("ba85a8d7-6130-0d3a-5b61-660e7b9c00a4"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("cbad7c0b-5bc6-1e76-19ce-cd2be58f423c"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("d4190abc-3091-fe47-702d-ac61c3d87371"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("d6549de3-5669-3996-5cc0-e1681c6dd633"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("dd0448db-0d98-2af0-a71c-73b84a336028"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("dff5079f-fa49-f3a3-7db8-638c7fe5cad1"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("ece6af51-b298-7a2d-e334-558a38698c61"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("ed64002f-4aa0-d604-50b5-9ab6a8217cbe"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("efbe141b-881c-4a75-ae6e-b6b069319bf4"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("f7a127cd-a24f-e8f9-6f80-e34254649078"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("f88ba3d2-ca66-ac36-55de-7a1205e3990c"));

            migrationBuilder.InsertData(
                table: "app_permissions",
                columns: new[] { "id", "code", "created_at_utc", "description", "name", "updated_at_utc" },
                values: new object[,]
                {
                    { new Guid("2f7527cd-497f-48b9-9188-399d18b42614"), "duzeltme-islemleri.mikro-evrak-duzenleme.detail", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Detay yetkisi.", "MikroEvrakDuzenleme Detay", null },
                    { new Guid("8af7c4b4-f27d-ccb4-88dc-3668b09b709a"), "entegrasyon-islemleri.trendyol-go.update", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "EntegrasyonIslemleri > TrendyolGo > Guncelle yetkisi.", "TrendyolGo Guncelle", null },
                    { new Guid("9d824ac7-7354-7184-c824-efd0122e5491"), "duzeltme-islemleri.mikro-evrak-duzenleme.update", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Guncelle yetkisi.", "MikroEvrakDuzenleme Guncelle", null },
                    { new Guid("9ffcf087-2f26-584c-4d92-e4abf2655bf5"), "entegrasyon-islemleri.trendyol-go.detail", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "EntegrasyonIslemleri > TrendyolGo > Detay yetkisi.", "TrendyolGo Detay", null },
                    { new Guid("d68e59be-25fa-4ca2-b223-bd5ee887d732"), "duzeltme-islemleri.mikro-evrak-duzenleme.delete", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Sil yetkisi.", "MikroEvrakDuzenleme Sil", null },
                    { new Guid("e5e3e8c2-9405-68ee-5ef6-2cb1fd77617f"), "duzeltme-islemleri.mikro-evrak-duzenleme.list", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "DuzeltmeIslemleri > MikroEvrakDuzenleme > Listele yetkisi.", "MikroEvrakDuzenleme Listele", null },
                    { new Guid("eff6075a-bfb4-5e21-a409-93bacf8eba9b"), "entegrasyon-islemleri.trendyol-go.list", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "EntegrasyonIslemleri > TrendyolGo > Listele yetkisi.", "TrendyolGo Listele", null }
                });

            migrationBuilder.InsertData(
                table: "app_role_permissions",
                columns: new[] { "permission_id", "role_id", "assigned_at_utc" },
                values: new object[,]
                {
                    { new Guid("2f7527cd-497f-48b9-9188-399d18b42614"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("8af7c4b4-f27d-ccb4-88dc-3668b09b709a"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("9d824ac7-7354-7184-c824-efd0122e5491"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("9ffcf087-2f26-584c-4d92-e4abf2655bf5"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("d68e59be-25fa-4ca2-b223-bd5ee887d732"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("e5e3e8c2-9405-68ee-5ef6-2cb1fd77617f"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("eff6075a-bfb4-5e21-a409-93bacf8eba9b"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) }
                });

            migrationBuilder.Sql("""
                DECLARE @AssignedAtUtc datetime2 = SYSUTCDATETIME();

                INSERT INTO dbo.app_role_permissions (role_id, permission_id, assigned_at_utc)
                SELECT DISTINCT granular.role_id, legacy.id, @AssignedAtUtc
                FROM #GranularPermissionAssignments granular
                INNER JOIN dbo.app_permissions legacy ON
                    (
                        granular.permission_code LIKE N'entegrasyon-islemleri.trendyol-go.%-view'
                        AND legacy.code IN
                        (
                            N'entegrasyon-islemleri.trendyol-go.list',
                            N'entegrasyon-islemleri.trendyol-go.detail'
                        )
                    )
                    OR
                    (
                        granular.permission_code LIKE N'entegrasyon-islemleri.trendyol-go.%-manage'
                        AND legacy.code = N'entegrasyon-islemleri.trendyol-go.update'
                    )
                    OR
                    (
                        granular.permission_code LIKE N'duzeltme-islemleri.mikro-evrak-duzenleme.%-view'
                        AND legacy.code IN
                        (
                            N'duzeltme-islemleri.mikro-evrak-duzenleme.list',
                            N'duzeltme-islemleri.mikro-evrak-duzenleme.detail'
                        )
                    )
                    OR
                    (
                        granular.permission_code LIKE N'duzeltme-islemleri.mikro-evrak-duzenleme.%-manage'
                        AND legacy.code = N'duzeltme-islemleri.mikro-evrak-duzenleme.update'
                    )
                    OR
                    (
                        granular.permission_code LIKE N'duzeltme-islemleri.mikro-evrak-duzenleme.%-delete'
                        AND legacy.code = N'duzeltme-islemleri.mikro-evrak-duzenleme.delete'
                    )
                WHERE NOT EXISTS
                (
                    SELECT 1 FROM dbo.app_role_permissions existing
                    WHERE existing.role_id = granular.role_id AND existing.permission_id = legacy.id
                );

                DROP TABLE #GranularPermissionAssignments;
                """);
        }
    }
}
