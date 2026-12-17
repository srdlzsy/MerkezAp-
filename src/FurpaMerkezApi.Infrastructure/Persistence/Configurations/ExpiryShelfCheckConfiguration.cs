using FurpaMerkezApi.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FurpaMerkezApi.Infrastructure.Persistence.Configurations;

public sealed class ExpiryShelfCheckConfiguration : IEntityTypeConfiguration<ExpiryShelfCheck>
{
    public void Configure(EntityTypeBuilder<ExpiryShelfCheck> builder)
    {
        builder.ToTable("expiry_shelf_checks");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).HasColumnName("id");
        builder.Property(item => item.ClientRequestId).HasColumnName("client_request_id").HasMaxLength(100).IsRequired();
        builder.Property(item => item.WarehouseNo).HasColumnName("warehouse_no").IsRequired();
        builder.Property(item => item.StockCode).HasColumnName("stock_code").HasMaxLength(50).IsRequired();
        builder.Property(item => item.StockName).HasColumnName("stock_name").HasMaxLength(200).IsRequired();
        builder.Property(item => item.UnitName).HasColumnName("unit_name").HasMaxLength(20).IsRequired();
        builder.Property(item => item.RequiresIntegerQuantity).HasColumnName("requires_integer_quantity").IsRequired();
        builder.Property(item => item.Barcode).HasColumnName("barcode").HasMaxLength(50);
        builder.Property(item => item.Note).HasColumnName("note").HasMaxLength(500);
        builder.Property(item => item.CheckedByUserId).HasColumnName("checked_by_user_id").IsRequired();
        builder.Property(item => item.CheckedByName).HasColumnName("checked_by_name").HasMaxLength(160).IsRequired();
        builder.Property(item => item.CheckedAtUtc).HasColumnName("checked_at_utc").IsRequired();
        builder.Property(item => item.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();

        builder.HasMany(item => item.Batches).WithOne().HasForeignKey(item => item.ExpiryShelfCheckId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(item => item.Actions).WithOne().HasForeignKey(item => item.ExpiryShelfCheckId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(item => item.ClientRequestId).IsUnique().HasDatabaseName("ux_expiry_shelf_checks_client_request_id");
        builder.HasIndex(item => new { item.WarehouseNo, item.StockCode, item.CheckedAtUtc })
            .HasDatabaseName("ix_expiry_shelf_checks_warehouse_stock_checked");
    }
}

public sealed class ExpiryShelfBatchConfiguration : IEntityTypeConfiguration<ExpiryShelfBatch>
{
    public void Configure(EntityTypeBuilder<ExpiryShelfBatch> builder)
    {
        builder.ToTable("expiry_shelf_batches");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).HasColumnName("id");
        builder.Property(item => item.ExpiryShelfCheckId).HasColumnName("expiry_shelf_check_id").IsRequired();
        builder.Property(item => item.ExpiryDate).HasColumnName("expiry_date").HasColumnType("date").IsRequired();
        builder.Property(item => item.Quantity).HasColumnName("quantity").HasPrecision(18, 3).IsRequired();
        builder.HasIndex(item => new { item.ExpiryShelfCheckId, item.ExpiryDate })
            .IsUnique()
            .HasDatabaseName("ux_expiry_shelf_batches_check_date");
        builder.HasIndex(item => item.ExpiryDate).HasDatabaseName("ix_expiry_shelf_batches_expiry_date");
    }
}

public sealed class ExpiryShelfActionConfiguration : IEntityTypeConfiguration<ExpiryShelfAction>
{
    public void Configure(EntityTypeBuilder<ExpiryShelfAction> builder)
    {
        builder.ToTable("expiry_shelf_actions");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).HasColumnName("id");
        builder.Property(item => item.ExpiryShelfCheckId).HasColumnName("expiry_shelf_check_id").IsRequired();
        builder.Property(item => item.ExpiryShelfBatchId).HasColumnName("expiry_shelf_batch_id");
        builder.Property(item => item.Type).HasColumnName("type").HasMaxLength(40).HasConversion<string>().IsRequired();
        builder.Property(item => item.Quantity).HasColumnName("quantity").HasPrecision(18, 3);
        builder.Property(item => item.Note).HasColumnName("note").HasMaxLength(500);
        builder.Property(item => item.PerformedByUserId).HasColumnName("performed_by_user_id").IsRequired();
        builder.Property(item => item.PerformedByName).HasColumnName("performed_by_name").HasMaxLength(160).IsRequired();
        builder.Property(item => item.PerformedAtUtc).HasColumnName("performed_at_utc").IsRequired();
        builder.HasOne<ExpiryShelfBatch>().WithMany().HasForeignKey(item => item.ExpiryShelfBatchId).OnDelete(DeleteBehavior.NoAction);
        builder.HasIndex(item => new { item.ExpiryShelfCheckId, item.PerformedAtUtc })
            .HasDatabaseName("ix_expiry_shelf_actions_check_performed");
    }
}
