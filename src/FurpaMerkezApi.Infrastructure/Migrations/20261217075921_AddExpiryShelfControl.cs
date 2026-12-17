using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace FurpaMerkezApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddExpiryShelfControl : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "expiry_shelf_checks",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    client_request_id = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    warehouse_no = table.Column<int>(type: "int", nullable: false),
                    stock_code = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    stock_name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    unit_name = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    requires_integer_quantity = table.Column<bool>(type: "bit", nullable: false),
                    barcode = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    checked_by_user_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    checked_by_name = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    checked_at_utc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_expiry_shelf_checks", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "expiry_shelf_batches",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    expiry_shelf_check_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    expiry_date = table.Column<DateOnly>(type: "date", nullable: false),
                    quantity = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_expiry_shelf_batches", x => x.id);
                    table.ForeignKey(
                        name: "FK_expiry_shelf_batches_expiry_shelf_checks_expiry_shelf_check_id",
                        column: x => x.expiry_shelf_check_id,
                        principalTable: "expiry_shelf_checks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "expiry_shelf_actions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    expiry_shelf_check_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    expiry_shelf_batch_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    type = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    quantity = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: true),
                    note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    performed_by_user_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    performed_by_name = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    performed_at_utc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_expiry_shelf_actions", x => x.id);
                    table.ForeignKey(
                        name: "FK_expiry_shelf_actions_expiry_shelf_batches_expiry_shelf_batch_id",
                        column: x => x.expiry_shelf_batch_id,
                        principalTable: "expiry_shelf_batches",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_expiry_shelf_actions_expiry_shelf_checks_expiry_shelf_check_id",
                        column: x => x.expiry_shelf_check_id,
                        principalTable: "expiry_shelf_checks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "app_permissions",
                columns: new[] { "id", "code", "created_at_utc", "description", "name", "updated_at_utc" },
                values: new object[,]
                {
                    { new Guid("850ba1db-4b05-9c57-a708-2c029b764267"), "stok-islemleri.skt-raf-kontrolu.all-warehouses", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "StokIslemleri > SktRafKontrolu > Tum Depolar yetkisi.", "SktRafKontrolu Tum Depolar", null },
                    { new Guid("a61f28c1-06aa-0758-0422-9c08ef5358f5"), "stok-islemleri.skt-raf-kontrolu.detail", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "StokIslemleri > SktRafKontrolu > Detay yetkisi.", "SktRafKontrolu Detay", null },
                    { new Guid("b2bfb7fb-c291-a53f-1b98-03b168849211"), "stok-islemleri.skt-raf-kontrolu.create", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "StokIslemleri > SktRafKontrolu > Ekle yetkisi.", "SktRafKontrolu Ekle", null },
                    { new Guid("b7fe44e7-6817-4314-8649-b5454a10a050"), "stok-islemleri.skt-raf-kontrolu.update", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "StokIslemleri > SktRafKontrolu > Guncelle yetkisi.", "SktRafKontrolu Guncelle", null },
                    { new Guid("d3a67b66-aac4-cb7f-d3ae-f3630ef4b16a"), "stok-islemleri.skt-raf-kontrolu.list", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "StokIslemleri > SktRafKontrolu > Listele yetkisi.", "SktRafKontrolu Listele", null },
                    { new Guid("e84823e5-5ef8-b154-32f4-fcc8761fcd63"), "stok-islemleri.skt-raf-kontrolu.page", new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc), "StokIslemleri > SktRafKontrolu > Sayfa yetkisi.", "SktRafKontrolu Sayfa", null }
                });

            migrationBuilder.InsertData(
                table: "app_role_permissions",
                columns: new[] { "permission_id", "role_id", "assigned_at_utc" },
                values: new object[,]
                {
                    { new Guid("850ba1db-4b05-9c57-a708-2c029b764267"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("a61f28c1-06aa-0758-0422-9c08ef5358f5"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("b2bfb7fb-c291-a53f-1b98-03b168849211"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("b7fe44e7-6817-4314-8649-b5454a10a050"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("d3a67b66-aac4-cb7f-d3ae-f3630ef4b16a"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("e84823e5-5ef8-b154-32f4-fcc8761fcd63"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a"), new DateTime(2026, 4, 14, 0, 0, 0, 0, DateTimeKind.Utc) }
                });

            migrationBuilder.CreateIndex(
                name: "IX_expiry_shelf_actions_expiry_shelf_batch_id",
                table: "expiry_shelf_actions",
                column: "expiry_shelf_batch_id");

            migrationBuilder.CreateIndex(
                name: "ix_expiry_shelf_actions_check_performed",
                table: "expiry_shelf_actions",
                columns: new[] { "expiry_shelf_check_id", "performed_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_expiry_shelf_batches_expiry_date",
                table: "expiry_shelf_batches",
                column: "expiry_date");

            migrationBuilder.CreateIndex(
                name: "ux_expiry_shelf_batches_check_date",
                table: "expiry_shelf_batches",
                columns: new[] { "expiry_shelf_check_id", "expiry_date" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_expiry_shelf_checks_warehouse_stock_checked",
                table: "expiry_shelf_checks",
                columns: new[] { "warehouse_no", "stock_code", "checked_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ux_expiry_shelf_checks_client_request_id",
                table: "expiry_shelf_checks",
                column: "client_request_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "expiry_shelf_actions");

            migrationBuilder.DropTable(
                name: "expiry_shelf_batches");

            migrationBuilder.DropTable(
                name: "expiry_shelf_checks");

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("850ba1db-4b05-9c57-a708-2c029b764267"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("a61f28c1-06aa-0758-0422-9c08ef5358f5"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("b2bfb7fb-c291-a53f-1b98-03b168849211"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("b7fe44e7-6817-4314-8649-b5454a10a050"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("d3a67b66-aac4-cb7f-d3ae-f3630ef4b16a"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("e84823e5-5ef8-b154-32f4-fcc8761fcd63"), new Guid("2ffb4f7d-b63d-4b12-8d74-e2a0aee2798a") });

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("850ba1db-4b05-9c57-a708-2c029b764267"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("a61f28c1-06aa-0758-0422-9c08ef5358f5"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("b2bfb7fb-c291-a53f-1b98-03b168849211"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("b7fe44e7-6817-4314-8649-b5454a10a050"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("d3a67b66-aac4-cb7f-d3ae-f3630ef4b16a"));

            migrationBuilder.DeleteData(
                table: "app_permissions",
                keyColumn: "id",
                keyValue: new Guid("e84823e5-5ef8-b154-32f4-fcc8761fcd63"));
        }
    }
}
