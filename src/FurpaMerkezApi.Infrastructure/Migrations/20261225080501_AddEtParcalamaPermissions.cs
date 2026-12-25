using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace FurpaMerkezApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddEtParcalamaPermissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "app_permissions",
                columns: new[] { "id", "code", "created_at_utc", "description", "name", "updated_at_utc" },
                values: new object[,]
                {
                    { new Guid("22f82ccb-e75b-4a85-e160-86ec7bf3ae23"), "stok-islemleri.et-parcalama.detail", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "StokIslemleri > EtParcalama > Detay yetkisi.", "EtParcalama Detay", null },
                    { new Guid("3d092371-3ee5-3307-c739-04f657ddd398"), "stok-islemleri.et-parcalama.create", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "StokIslemleri > EtParcalama > Ekle yetkisi.", "EtParcalama Ekle", null },
                    { new Guid("3fb2f938-ec39-3b82-b673-4bb35c4471c9"), "stok-islemleri.et-parcalama.list", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "StokIslemleri > EtParcalama > Listele yetkisi.", "EtParcalama Listele", null },
                    { new Guid("53ad7108-db92-0dd5-d9c8-960602d97031"), "stok-islemleri.et-parcalama.all-warehouses", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "StokIslemleri > EtParcalama > Tum Depolar yetkisi.", "EtParcalama Tum Depolar", null },
                    { new Guid("69fcd82e-ae87-164b-c342-a7d384324ec6"), "stok-islemleri.et-parcalama.page", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "StokIslemleri > EtParcalama > Sayfa yetkisi.", "EtParcalama Sayfa", null },
                    { new Guid("e29cf3fd-87b6-01f2-0d15-388cd66c7ae4"), "stok-islemleri.et-parcalama.update", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "StokIslemleri > EtParcalama > Guncelle yetkisi.", "EtParcalama Guncelle", null }
                });

            migrationBuilder.InsertData(
                table: "app_role_permissions",
                columns: new[] { "permission_id", "role_id", "assigned_at_utc" },
                values: new object[,]
                {
                    { new Guid("22f82ccb-e75b-4a85-e160-86ec7bf3ae23"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("3d092371-3ee5-3307-c739-04f657ddd398"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("3fb2f938-ec39-3b82-b673-4bb35c4471c9"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("53ad7108-db92-0dd5-d9c8-960602d97031"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("69fcd82e-ae87-164b-c342-a7d384324ec6"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("e29cf3fd-87b6-01f2-0d15-388cd66c7ae4"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("22f82ccb-e75b-4a85-e160-86ec7bf3ae23"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("3d092371-3ee5-3307-c739-04f657ddd398"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("3fb2f938-ec39-3b82-b673-4bb35c4471c9"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("53ad7108-db92-0dd5-d9c8-960602d97031"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("69fcd82e-ae87-164b-c342-a7d384324ec6"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("e29cf3fd-87b6-01f2-0d15-388cd66c7ae4"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("22f82ccb-e75b-4a85-e160-86ec7bf3ae23"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("3d092371-3ee5-3307-c739-04f657ddd398"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("3fb2f938-ec39-3b82-b673-4bb35c4471c9"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("53ad7108-db92-0dd5-d9c8-960602d97031"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("69fcd82e-ae87-164b-c342-a7d384324ec6"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("e29cf3fd-87b6-01f2-0d15-388cd66c7ae4"));
        }
    }
}
