using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Licenses.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Cmp.Modules.Licenses.Infrastructure;

/// <summary>
/// DbContext del módulo Licenses (Doc 01 §5.5, Doc 02 §3.6). Esquema cmp_licenses.
/// Multi-tenant: License implementa ITenantEntity; la migración aplica
/// ENABLE + FORCE ROW LEVEL SECURITY por company_id.
/// </summary>
public sealed class LicensesDbContext(DbContextOptions<LicensesDbContext> options, ITenantContextAccessor tenantAccessor)
    : CmpDbContextBase(options, tenantAccessor)
{
    public DbSet<License> Licenses => Set<License>();

    protected override string SchemaName => "cmp_licenses";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // ==== licenses (Doc 02 §3.6, Doc 07 §2.2) ====
        modelBuilder.Entity<License>(entity =>
        {
            entity.ToTable("licenses");
            entity.HasKey(l => l.Id);
            entity.Property(l => l.Id)
                .HasConversion(id => id.Value, value => LicenseId.From(value))
                .HasColumnName("id");
            entity.Property(l => l.CompanyId).HasColumnName("company_id");
            entity.Property(l => l.SubscriptionId).HasColumnName("subscription_id");
            entity.Property(l => l.ProductId).HasColumnName("product_id");
            entity.Property(l => l.Status).HasColumnName("status")
                .HasConversion(new EnumToStringConverter<LicenseStatus>());
            entity.Property(l => l.IssuedAt).HasColumnName("issued_at");
            entity.Property(l => l.SuspendedAt).HasColumnName("suspended_at");
            entity.Property(l => l.RevokedAt).HasColumnName("revoked_at");
            entity.Property(l => l.SuspensionReason).HasColumnName("suspension_reason").HasMaxLength(1000);

            // Índice único parcial: una sola licencia activa por (empresa, producto).
            entity.HasIndex(l => new { l.CompanyId, l.ProductId })
                .IsUnique()
                .HasFilter("status = 'Active'")
                .HasDatabaseName("ux_licenses_active_per_company_product");
            entity.HasIndex(l => l.CompanyId).HasDatabaseName("ix_licenses_company_status");
            entity.HasIndex(l => l.SubscriptionId).HasDatabaseName("ix_licenses_subscription");
        });
    }
}
