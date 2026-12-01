using FurpaMerkezApi.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FurpaMerkezApi.Infrastructure.Persistence.Configurations;

public sealed class ApiRuntimeSettingConfiguration : IEntityTypeConfiguration<ApiRuntimeSetting>
{
    public void Configure(EntityTypeBuilder<ApiRuntimeSetting> builder)
    {
        builder.ToTable("api_runtime_settings");
        builder.HasKey(item => item.SectionName);
        builder.Property(item => item.SectionName).HasColumnName("section_name").HasMaxLength(150);
        builder.Property(item => item.ValueJson).HasColumnName("value_json").HasColumnType("nvarchar(max)");
        builder.Property(item => item.Version).HasColumnName("version").IsConcurrencyToken();
        builder.Property(item => item.IsActive).HasColumnName("is_active");
        builder.Property(item => item.UpdatedBy).HasColumnName("updated_by").HasMaxLength(200);
        builder.Property(item => item.UpdatedAtUtc).HasColumnName("updated_at_utc");
        builder.Property(item => item.ChangeReason).HasColumnName("change_reason").HasMaxLength(500);
        builder.HasIndex(item => new { item.IsActive, item.UpdatedAtUtc })
            .HasDatabaseName("IX_api_runtime_settings_active_updated");
    }
}
