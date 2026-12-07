using System.Reflection;
using NetArchTest.Rules;
using Xunit;

namespace Cmp.ArchitectureTests;

/// <summary>
/// Invariantes de base de datos y multi-tenancy (Doc 01 §5.5, Doc 02 §3.10):
/// todo DbContext de módulo hereda de CmpDbContextBase; toda entidad con propiedad
/// CompanyId implementa ITenantEntity.
/// </summary>
public class DatabaseInvariantsTests
{
    [Fact]
    public void AllModuleDbContextsInheritFromCmpDbContextBase()
    {
        var baseType = typeof(Cmp.BuildingBlocks.Infrastructure.CmpDbContextBase);

        foreach (var module in CmpModules.Names)
        {
            var assembly = Assembly.Load($"Cmp.Modules.{module}.Infrastructure");
            var dbContexts = assembly.GetTypes()
                .Where(t => t.IsClass && !t.IsAbstract && typeof(Microsoft.EntityFrameworkCore.DbContext).IsAssignableFrom(t))
                .ToList();

            foreach (var context in dbContexts)
            {
                Assert.True(
                    baseType.IsAssignableFrom(context),
                    $"[{module}.Infrastructure] El DbContext '{context.Name}' debe heredar de CmpDbContextBase (Doc 01 §5.5).");
            }
        }
    }

    [Fact]
    public void EntitiesWithCompanyIdPropertyImplementITenantEntity()
    {
        var tenantEntityInterface = typeof(Cmp.BuildingBlocks.Domain.ITenantEntity);

        foreach (var module in CmpModules.Names)
        {
            var assembly = Assembly.Load($"Cmp.Modules.{module}.Domain");
            var offenders = assembly.GetTypes()
                .Where(t => t.IsClass && !t.IsAbstract)
                // Los eventos de dominio llevan CompanyId como payload del evento
                // (Doc 10 §2.2), no como discriminador RLS: no son entidades persistentes.
                .Where(t => !typeof(Cmp.BuildingBlocks.Domain.IDomainEvent).IsAssignableFrom(t))
                .Where(t => t.GetProperty("CompanyId", BindingFlags.Public | BindingFlags.Instance) is not null)
                .Where(t => !tenantEntityInterface.IsAssignableFrom(t))
                .Select(t => t.Name)
                .ToList();

            Assert.True(
                offenders.Count == 0,
                $"[{module}.Domain] Entidades con CompanyId sin implementar ITenantEntity: {string.Join(", ", offenders)} (Doc 01 §5.1).");
        }
    }
}
