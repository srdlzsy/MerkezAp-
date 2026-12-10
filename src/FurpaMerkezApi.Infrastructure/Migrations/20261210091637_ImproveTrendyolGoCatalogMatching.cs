using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FurpaMerkezApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ImproveTrendyolGoCatalogMatching : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "trendyol_go_brand_mappings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    mikro_brand_code = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    trendyol_brand_id = table.Column<long>(type: "bigint", nullable: false),
                    trendyol_brand_name = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    is_active = table.Column<bool>(type: "bit", nullable: false),
                    updated_by = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_trendyol_go_brand_mappings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "trendyol_go_product_barcode_mappings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    store_id = table.Column<long>(type: "bigint", nullable: false),
                    stock_code = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    unit_pointer = table.Column<int>(type: "int", nullable: false),
                    mikro_barcode = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    trendyol_barcode = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    match_source = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    is_active = table.Column<bool>(type: "bit", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_trendyol_go_product_barcode_mappings", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_trendyol_go_brand_mappings_is_active_trendyol_brand_id",
                table: "trendyol_go_brand_mappings",
                columns: new[] { "is_active", "trendyol_brand_id" });

            migrationBuilder.CreateIndex(
                name: "IX_trendyol_go_brand_mappings_mikro_brand_code",
                table: "trendyol_go_brand_mappings",
                column: "mikro_brand_code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_trendyol_go_product_barcode_mappings_store_id_stock_code_unit_pointer",
                table: "trendyol_go_product_barcode_mappings",
                columns: new[] { "store_id", "stock_code", "unit_pointer" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_trendyol_go_product_barcode_mappings_store_id_trendyol_barcode",
                table: "trendyol_go_product_barcode_mappings",
                columns: new[] { "store_id", "trendyol_barcode" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "trendyol_go_brand_mappings");

            migrationBuilder.DropTable(
                name: "trendyol_go_product_barcode_mappings");
        }
    }
}
