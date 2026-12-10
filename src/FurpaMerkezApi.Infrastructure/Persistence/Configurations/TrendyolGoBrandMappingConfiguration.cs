using FurpaMerkezApi.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FurpaMerkezApi.Infrastructure.Persistence.Configurations;

public sealed class TrendyolGoBrandMappingConfiguration : IEntityTypeConfiguration<TrendyolGoBrandMapping>
{
    public void Configure(EntityTypeBuilder<TrendyolGoBrandMapping> builder)
    {
        builder.ToTable("trendyol_go_brand_mappings");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.MikroBrandCode).HasColumnName("mikro_brand_code").HasMaxLength(100);
        builder.Property(item => item.TrendyolBrandId).HasColumnName("trendyol_brand_id");
        builder.Property(item => item.TrendyolBrandName).HasColumnName("trendyol_brand_name").HasMaxLength(300);
        builder.Property(item => item.IsActive).HasColumnName("is_active");
        builder.Property(item => item.UpdatedBy).HasColumnName("updated_by").HasMaxLength(200);
        builder.Property(item => item.CreatedAtUtc).HasColumnName("created_at_utc");
        builder.Property(item => item.UpdatedAtUtc).HasColumnName("updated_at_utc");
        builder.HasIndex(item => item.MikroBrandCode).IsUnique();
        builder.HasIndex(item => new { item.IsActive, item.TrendyolBrandId });
    }
}
