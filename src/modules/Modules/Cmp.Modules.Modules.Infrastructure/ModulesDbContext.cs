using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Modules.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Cmp.Modules.Modules.Infrastructure;

/// <summary>
/// DbContext del módulo Modules (Doc 01 §5.5, Doc 02 §3.3). Esquema cmp_modules.
/// Catálogo GLOBAL de plataforma: sin company_id ni RLS por tenant (Doc 06 §5.2 nota).
/// La referencia a products es lógica por UUID v7 (Doc 02 R8): sin FK física cruzada.
/// </summary>
public sealed class ModulesDbContext(DbContextOptions<ModulesDbContext> options, ITenantContextAccessor tenantAccessor)
    : CmpDbContextBase(options, tenantAccessor)
{
    public DbSet<ProductModule> Modules => Set<ProductModule>();

    protected override string SchemaName => "cmp_modules";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // ==== product_modules (Doc 02 §3.3, Doc 06 §2.2) ====
        modelBuilder.Entity<ProductModule>(entity =>
        {
            entity.ToTable("product_modules");
            entity.HasKey(m => m.Id);
            entity.Property(m => m.Id)
                .HasConversion(id => id.Value, value => new ModuleId(value))
                .HasColumnName("id");
            entity.Property(m => m.ProductId).HasColumnName("product_id");
            entity.Property(m => m.Code)
                .HasConversion(code => code.Value, value => ModuleCode.Create(value)!)
                .HasColumnName("code")
                .HasMaxLength(ModuleCode.MaxLength)
                .IsRequired();
            entity.Property(m => m.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
            entity.Property(m => m.Description).HasColumnName("description").HasMaxLength(1000);
            entity.Property(m => m.IsCore).HasColumnName("is_core");
            entity.Property(m => m.Status).HasColumnName("status")
                .HasConversion(new EnumToStringConverter<CommercialStatus>());
            entity.Property(m => m.CreatedAt).HasColumnName("created_at");

            entity.HasIndex(m => new { m.ProductId, m.Code }).IsUnique().HasDatabaseName("ux_modules_product_code");
            entity.HasIndex(m => m.ProductId).HasDatabaseName("ix_modules_product");
        });
    }
}
