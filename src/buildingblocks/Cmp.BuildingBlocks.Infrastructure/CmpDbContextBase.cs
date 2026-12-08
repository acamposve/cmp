using System.Linq.Expressions;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Cmp.BuildingBlocks.Infrastructure;

/// <summary>
/// Base de todos los DbContext de los módulos (Doc 01 §5.5). Registra el
/// TenantSessionInterceptor (capa 3), aplica el global query filter por CompanyId
/// (capa 4) y asigna CompanyId en entidades nuevas. RLS de PostgreSQL es la capa 5.
/// </summary>
public abstract class CmpDbContextBase(DbContextOptions options, ITenantContextAccessor tenantAccessor)
    : DbContext(options)
{
    private readonly ITenantContextAccessor _tenantAccessor = tenantAccessor;

    /// <summary>Esquema PostgreSQL del módulo, p. ej. "cmp_licenses" (Doc 01 §5.5).</summary>
    protected abstract string SchemaName { get; }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        optionsBuilder.AddInterceptors(new TenantSessionInterceptor(_tenantAccessor));
        base.OnConfiguring(optionsBuilder);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(SchemaName);

        // Capa 4: global query filter para toda entidad multi-tenant. Complementa
        // (no sustituye) el RLS de PostgreSQL: defensa en profundidad (Doc 03 §4.4).
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            if (typeof(ITenantEntity).IsAssignableFrom(entityType.ClrType))
            {
                var parameter = Expression.Parameter(entityType.ClrType, "e");
                var companyIdProperty = Expression.Property(parameter, nameof(ITenantEntity.CompanyId));
                var tenantCompany = Expression.Property(
                    Expression.Constant(_tenantAccessor),
                    nameof(ITenantContextAccessor.Current));
                var tenantCompanyId = Expression.Property(tenantCompany, nameof(TenantContext.CompanyId));

                // e.CompanyId == tenantAccessor.Current.CompanyId
                // (conversión al tipo de la propiedad: Guid para entidades multi-tenant,
                // Guid? para agregados con empresa opcional como Role, Doc 05 §2.1).
                var companyMatches = Expression.Equal(
                    companyIdProperty,
                    Expression.Convert(tenantCompanyId, companyIdProperty.Type));

                // || tenantAccessor.Current.IsPlatformAdmin
                var isPlatformAdmin = Expression.Property(tenantCompany, nameof(TenantContext.IsPlatformAdmin));
                var predicate = Expression.OrElse(companyMatches, isPlatformAdmin);

                var filterLambda = Expression.Lambda(predicate, parameter);
                modelBuilder.Entity(entityType.ClrType).HasQueryFilter(filterLambda);
            }
        }

        base.OnModelCreating(modelBuilder);
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        AssignCompanyIdToNewEntities();
        return base.SaveChangesAsync(cancellationToken);
    }

    public override int SaveChanges()
    {
        AssignCompanyIdToNewEntities();
        return base.SaveChanges();
    }

    /// <summary>
    /// Asigna CompanyId desde el contexto a entidades ITenantEntity nuevas. El valor
    /// proviene del JWT contextual, nunca del frontend (constitution §4.2).
    /// </summary>
    private void AssignCompanyIdToNewEntities()
    {
        var tenantCompanyId = _tenantAccessor.Current.CompanyId;

        foreach (var entry in ChangeTracker.Entries<ITenantEntity>())
        {
            if (entry.State == EntityState.Added && entry.Entity.CompanyId == default && tenantCompanyId is { } companyId)
            {
                entry.Entity.CompanyId = companyId;
            }
        }
    }
}
