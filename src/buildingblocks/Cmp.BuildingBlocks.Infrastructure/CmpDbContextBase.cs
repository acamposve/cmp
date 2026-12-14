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

    /// <summary>
    /// Empresa del contexto de tenant actual, leída por EF en cada ejecución de
    /// consulta (los filtros globales que referencian propiedades del contexto se
    /// evalúan por ejecución; los que capturan servicios como constantes quedan
    /// inlinados en el SQL cacheado — bug de contexto obsoleto multi-request).
    /// </summary>
    public Guid? TenantCompanyId => _tenantAccessor.Current.CompanyId;

    /// <summary>Indica si el contexto actual es de administrador de plataforma.</summary>
    public bool TenantIsPlatformAdmin => _tenantAccessor.Current.IsPlatformAdmin;

    /// <summary>Esquema PostgreSQL del módulo, p. ej. "cmp_licenses" (Doc 01 §5.5).</summary>
    protected abstract string SchemaName { get; }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        // El TenantSessionInterceptor lo registra el host vía AddDbContext
        // (singleton compartido con ITenantContextAccessor del scope). Registrarlo
        // aquí también duplicaría los hooks de transacción/SaveChanges.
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
                var contextConstant = Expression.Constant(this);

                // e.CompanyId == TenantCompanyId
                // (ambos lados elevados a Guid?: cuando el contexto no tiene empresa
                // —login/registro— la comparación es simplemente false, nunca lanza).
                // La propiedad del contexto se evalúa en CADA ejecución: los filtros
                // que capturan el accessor como constante quedan inlinados en el SQL
                // cacheado de EF y reutilizan el CompanyId del primer request.
                var companyMatches = Expression.Equal(
                    Expression.Convert(companyIdProperty, typeof(Guid?)),
                    Expression.Property(contextConstant, nameof(TenantCompanyId)));

                // || TenantIsPlatformAdmin
                var isPlatformAdmin = Expression.Property(contextConstant, nameof(TenantIsPlatformAdmin));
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
