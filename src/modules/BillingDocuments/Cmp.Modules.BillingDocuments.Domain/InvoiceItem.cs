using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.BillingDocuments.Domain;

/// <summary>
/// Ítem de factura con período de cobertura (Doc 08 §2.2, constitution §9.1):
/// registra el intervalo semi-abierto <c>[CoverageStartAt, CoverageEndAt)</c> que la
/// factura sustenta para una suscripción/módulo. Sin datos monetarios
/// (constitution §2.2, ADR-0007). Multi-tenant con RLS propia por company_id
/// (Doc 02 §3.5: la RLS no se hereda por FK).
/// </summary>
public sealed class InvoiceItem : Entity<InvoiceItemId>, ITenantEntity
{
    public InvoiceId InvoiceId { get; private set; } = null!;
    public Guid CompanyId { get; private set; }

    /// <summary>Suscripción cuyo período de cobertura sustenta el ítem (lógica → cmp_subscriptions, Doc 02 R8).</summary>
    public Guid SubscriptionId { get; private set; }

    /// <summary>Módulo contratado cubierto por el ítem (lógica → cmp_modules, Doc 02 R8).</summary>
    public Guid ModuleId { get; private set; }

    /// <summary>Inicio de cobertura, inclusivo (constitution §9.1).</summary>
    public DateTimeOffset CoverageStartAt { get; private set; }

    /// <summary>Fin de cobertura, exclusivo: [start, end) (Doc 08 §2.2).</summary>
    public DateTimeOffset CoverageEndAt { get; private set; }

    /// <summary>Implementación de ITenantEntity (Doc 01 §5.1).</summary>
    Guid ITenantEntity.CompanyId
    {
        get => CompanyId;
        set => CompanyId = value;
    }

    internal InvoiceItem(InvoiceItemId id) : base(id)
    {
    }

    /// <summary>Crea el ítem validando la integridad de cobertura (I-5, Doc 08 §3).</summary>
    internal static InvoiceItem Create(
        InvoiceId invoiceId,
        Guid companyId,
        Guid subscriptionId,
        Guid moduleId,
        DateTimeOffset coverageStartAt,
        DateTimeOffset coverageEndAt)
    {
        if (companyId == Guid.Empty)
        {
            throw new ArgumentException("La empresa es obligatoria (Doc 03 §4.1).", nameof(companyId));
        }

        if (subscriptionId == Guid.Empty)
        {
            throw new ArgumentException(
                "Todo ítem se ancla a una suscripción (I-5, Doc 08 §3).", nameof(subscriptionId));
        }

        if (moduleId == Guid.Empty)
        {
            throw new ArgumentException(
                "Todo ítem se ancla a un módulo (I-5, Doc 08 §3).", nameof(moduleId));
        }

        if (coverageEndAt <= coverageStartAt)
        {
            throw new ArgumentException(
                "El fin de cobertura debe ser posterior al inicio (I-5, constitution §9.1).", nameof(coverageEndAt));
        }

        return new InvoiceItem(InvoiceItemId.New())
        {
            InvoiceId = invoiceId,
            CompanyId = companyId,
            SubscriptionId = subscriptionId,
            ModuleId = moduleId,
            CoverageStartAt = coverageStartAt,
            CoverageEndAt = coverageEndAt,
        };
    }
}
