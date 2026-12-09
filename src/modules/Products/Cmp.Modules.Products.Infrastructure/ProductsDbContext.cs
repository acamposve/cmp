using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Products.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Cmp.Modules.Products.Infrastructure;

/// <summary>
/// DbContext del módulo Products (Doc 01 §5.5, Doc 02 §3.3). Esquema cmp_products.
/// Catálogo GLOBAL de plataforma: las entidades NO implementan ITenantEntity (sin
/// company_id, sin RLS por tenant, Doc 06 §5.2 nota). Lectura pública autenticada;
/// escritura exclusiva de CMP Admin.
/// </summary>
public sealed class ProductsDbContext(DbContextOptions<ProductsDbContext> options, ITenantContextAccessor tenantAccessor)
    : CmpDbContextBase(options, tenantAccessor)
{
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductCapability> Capabilities => Set<ProductCapability>();

    protected override string SchemaName => "cmp_products";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // ==== products (Doc 02 §3.3, Doc 06 §2.1) ====
        modelBuilder.Entity<Product>(entity =>
        {
            entity.ToTable("products");
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Id)
                .HasConversion(id => id.Value, value => new ProductId(value))
                .HasColumnName("id");
            entity.Property(p => p.Code)
                .HasConversion(code => code.Value, value => ProductCode.Create(value)!)
                .HasColumnName("code")
                .HasMaxLength(ProductCode.MaxLength)
                .IsRequired();
            entity.Property(p => p.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
            entity.Property(p => p.Description).HasColumnName("description").HasMaxLength(1000);
            entity.Property(p => p.RequiresMfaByDefault).HasColumnName("requires_mfa_by_default");
            entity.Property(p => p.Status).HasColumnName("status")
                .HasConversion(new EnumToStringConverter<CommercialStatus>());
            entity.Property(p => p.CreatedAt).HasColumnName("created_at");

            entity.HasIndex(p => p.Code).IsUnique().HasDatabaseName("ux_products_code");
        });

        // ==== product_capabilities (Doc 06 §4, Doc 02 §3.3) ====
        modelBuilder.Entity<ProductCapability>(entity =>
        {
            entity.ToTable("product_capabilities");
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Id)
                .HasConversion(id => id.Value, value => new CapabilityId(value))
                .HasColumnName("id");
            entity.Property(c => c.ProductId)
                .HasConversion(id => id.Value, value => new ProductId(value))
                .HasColumnName("product_id");
            entity.Property(c => c.ModuleId).HasColumnName("module_id");
            entity.Property(c => c.CapabilityKey).HasColumnName("capability_key").HasMaxLength(ProductCapability.MaxKeyLength).IsRequired();
            entity.Property(c => c.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
            entity.Property(c => c.Description).HasColumnName("description").HasMaxLength(1000);
            entity.Property(c => c.ApprovalStatus).HasColumnName("approval_status")
                .HasConversion(new EnumToStringConverter<CapabilityApprovalStatus>());
            entity.Property(c => c.RequestedByProductId).HasColumnName("requested_by_product_id");
            entity.Property(c => c.ReviewedByAdminId).HasColumnName("reviewed_by_admin_id");
            entity.Property(c => c.ReviewedAt).HasColumnName("reviewed_at");
            entity.Property(c => c.ReviewReason).HasColumnName("review_reason").HasMaxLength(1000);

            entity.HasIndex(c => c.CapabilityKey).IsUnique().HasDatabaseName("ux_capabilities_key");
            entity.HasIndex(c => c.ProductId).HasDatabaseName("ix_capabilities_product");
        });
    }
}
