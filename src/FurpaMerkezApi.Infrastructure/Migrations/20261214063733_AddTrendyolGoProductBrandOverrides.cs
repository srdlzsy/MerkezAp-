using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FurpaMerkezApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddTrendyolGoProductBrandOverrides : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "trendyol_go_product_brand_overrides",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    stock_code = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    trendyol_brand_id = table.Column<long>(type: "bigint", nullable: false),
                    trendyol_brand_name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    is_active = table.Column<bool>(type: "bit", nullable: false),
                    updated_by = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_trendyol_go_product_brand_overrides", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_trendyol_go_product_brand_overrides_is_active_trendyol_brand_id",
                table: "trendyol_go_product_brand_overrides",
                columns: new[] { "is_active", "trendyol_brand_id" });

            migrationBuilder.CreateIndex(
                name: "IX_trendyol_go_product_brand_overrides_stock_code",
                table: "trendyol_go_product_brand_overrides",
                column: "stock_code",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "trendyol_go_product_brand_overrides");
        }
    }
}
