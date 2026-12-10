using FurpaMerkezApi.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FurpaMerkezApi.Infrastructure.Persistence.Configurations;

public sealed class TrendyolGoProductBarcodeMappingConfiguration : IEntityTypeConfiguration<TrendyolGoProductBarcodeMapping>
{
    public void Configure(EntityTypeBuilder<TrendyolGoProductBarcodeMapping> builder)
    {
        builder.ToTable("trendyol_go_product_barcode_mappings");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.StoreId).HasColumnName("store_id");
        builder.Property(item => item.StockCode).HasColumnName("stock_code").HasMaxLength(100);
        builder.Property(item => item.UnitPointer).HasColumnName("unit_pointer");
        builder.Property(item => item.MikroBarcode).HasColumnName("mikro_barcode").HasMaxLength(100);
        builder.Property(item => item.TrendyolBarcode).HasColumnName("trendyol_barcode").HasMaxLength(100);
        builder.Property(item => item.MatchSource).HasColumnName("match_source").HasMaxLength(50);
        builder.Property(item => item.IsActive).HasColumnName("is_active");
        builder.Property(item => item.CreatedAtUtc).HasColumnName("created_at_utc");
        builder.Property(item => item.UpdatedAtUtc).HasColumnName("updated_at_utc");
        builder.HasIndex(item => new { item.StoreId, item.StockCode, item.UnitPointer }).IsUnique();
        builder.HasIndex(item => new { item.StoreId, item.TrendyolBarcode }).IsUnique();
    }
}
