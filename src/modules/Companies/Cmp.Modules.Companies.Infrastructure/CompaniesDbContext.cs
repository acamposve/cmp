using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Companies.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.Companies.Infrastructure;

/// <summary>
/// DbContext del módulo Companies (Doc 03 §2.1, Doc 01 §5.5). Esquema cmp_companies;
/// hereda el filtro de tenant (capa 4) y el interceptor RLS (capa 3) del BuildingBlock.
/// </summary>
public sealed class CompaniesDbContext(DbContextOptions<CompaniesDbContext> options, ITenantContextAccessor tenantAccessor)
    : CmpDbContextBase(options, tenantAccessor)
{
    public DbSet<Company> Companies => Set<Company>();

    protected override string SchemaName => "cmp_companies";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Company>(builder =>
        {
            builder.ToTable("companies");
            builder.HasKey(c => c.Id);
            builder.Property(c => c.Id)
                .HasConversion(id => id.Value, value => new CompanyId(value))
                .HasColumnName("id");

            // OwnsOne (no ComplexProperty): permite índice único sobre la columna
            // tax_identification (Doc 02 §3.1, Doc 03 §2.1 invariante 1).
            builder.OwnsOne(c => c.TaxIdentification, tax =>
            {
                tax.Property(t => t.Value).HasColumnName("tax_identification").HasMaxLength(20);
                tax.HasIndex(t => t.Value)
                    .HasDatabaseName("ux_companies_tax_identification")
                    .IsUnique();
            });

            builder.Property(c => c.LegalName).HasColumnName("legal_name").HasMaxLength(200).IsRequired();
            builder.Property(c => c.TradeName).HasColumnName("trade_name").HasMaxLength(200).IsRequired();
            builder.Property(c => c.Country).HasConversion(c => c.Value, v => CountryCode.Create(v)!)
                .HasColumnName("country").HasMaxLength(2).IsRequired();

            builder.ComplexProperty(c => c.Address, addr =>
            {
                addr.Property(a => a.Value).HasColumnName("address").HasMaxLength(200);
            });

            builder.Property(c => c.Phone).HasConversion(p => p.Value, v => PhoneE164.Create(v)!)
                .HasColumnName("phone").HasMaxLength(16).IsRequired();

            builder.Property(c => c.ContactEmail).HasConversion(e => e.Value, v => EmailAddress.Create(v)!)
                .HasColumnName("contact_email").HasMaxLength(254).IsRequired();

            builder.Property(c => c.CompanyId).HasColumnName("company_id").IsRequired();
            builder.Property(c => c.Status).HasColumnName("status").IsRequired();
            builder.Property(c => c.RegisteredAt).HasColumnName("registered_at").IsRequired();
            builder.Property(c => c.SuspendedAt).HasColumnName("suspended_at");
            builder.Property(c => c.DeactivatedAt).HasColumnName("deactivated_at");

            // Unicidad global de TaxIdentification: índice definido dentro de OwnsOne.
            builder.HasIndex(c => c.CompanyId).HasDatabaseName("ix_companies_company_id");
        });

        base.OnModelCreating(modelBuilder);
    }
}
