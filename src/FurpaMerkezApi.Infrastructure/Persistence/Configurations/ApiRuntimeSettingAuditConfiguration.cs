using FurpaMerkezApi.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FurpaMerkezApi.Infrastructure.Persistence.Configurations;

public sealed class ApiRuntimeSettingAuditConfiguration : IEntityTypeConfiguration<ApiRuntimeSettingAudit>
{
    public void Configure(EntityTypeBuilder<ApiRuntimeSettingAudit> builder)
    {
        builder.ToTable("api_runtime_setting_audits");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.SectionName).HasColumnName("section_name").HasMaxLength(150);
        builder.Property(item => item.Action).HasColumnName("action").HasMaxLength(30);
        builder.Property(item => item.PreviousValueJson).HasColumnName("previous_value_json").HasColumnType("nvarchar(max)");
        builder.Property(item => item.NewValueJson).HasColumnName("new_value_json").HasColumnType("nvarchar(max)");
        builder.Property(item => item.PreviousVersion).HasColumnName("previous_version");
        builder.Property(item => item.NewVersion).HasColumnName("new_version");
        builder.Property(item => item.ChangedBy).HasColumnName("changed_by").HasMaxLength(200);
        builder.Property(item => item.ChangedAtUtc).HasColumnName("changed_at_utc");
        builder.Property(item => item.ChangeReason).HasColumnName("change_reason").HasMaxLength(500);
        builder.HasIndex(item => new { item.SectionName, item.ChangedAtUtc })
            .IsDescending(false, true)
            .HasDatabaseName("IX_api_runtime_setting_audits_section_changed");
    }
}
