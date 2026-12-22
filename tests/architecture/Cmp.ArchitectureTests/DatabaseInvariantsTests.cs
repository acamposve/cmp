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
                // AuditEntry es tabla GLOBAL (Doc 11 §2.2): la escritura es global y
                // la lectura por empresa la aplica el RLS de PostgreSQL; CompanyId es
                // un atributo de la entrada, no un discriminador de tenant EF.
                .Where(t => t.Name != "AuditEntry")
                // OutboxMessage y WebhookDelivery son tablas GLOBALES del outbox
                // (Doc 02 §3.6, Doc 10 §4.1): el Worker las consume cross-tenant con
                // FOR UPDATE SKIP LOCKED y CompanyId (nullable) es solo contexto RLS
                // de la unidad de trabajo, no discriminador de tenant EF.
                .Where(t => t.Name is not ("OutboxMessage" or "WebhookDelivery"))
                // ConsentRecord, DataSubjectRequest y LegalHold (Doc 13 §2.2 y §4.2)
                // usan RLS DUAL: company_id es NULLABLE (registros de plataforma) y el
                // aislamiento es user_id = app.current_user_id O company_id =
                // app.current_company_id O bypass auditado; no es un discriminador
                // de tenant EF estricto.
                .Where(t => t.Name is not ("ConsentRecord" or "DataSubjectRequest" or "LegalHold"))
                // NotificationMessage (Doc 15 §5.1): las notificaciones operativas son
                // de plataforma (company_id NULL); el aislamiento es por destinatario
                // (recipient_user_id), igual que el outbox global.
                .Where(t => t.Name is not "NotificationMessage")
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
