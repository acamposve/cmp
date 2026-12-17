using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.BillingDocuments.Domain;

/// <summary>
/// Fotografía diaria de la evaluación comercial de una empresa (Doc 08 §5.3):
/// clave de idempotencia <c>(evaluation_date, company_id)</c> y estado previo
/// necesario para detectar transiciones de mora sin duplicar eventos. Multi-tenant
/// con RLS por company_id. Es un registro derivado: nunca se edita manualmente.
/// </summary>
public sealed class CommercialStatusEvaluation : AggregateRoot<CommercialStatusEvaluationId>, ITenantEntity
{
    public Guid CompanyId { get; private set; }

    /// <summary>Día comercial en la Zona Horaria Comercial Oficial (constitution §23.5).</summary>
    public DateOnly EvaluationDate { get; private set; }

    public CommercialStatus Status { get; private set; }
    public int OverdueUnpaidInvoices { get; private set; }
    public int PendingNotDueInvoices { get; private set; }
    public bool HasActiveCommercialActivity { get; private set; }

    /// <summary>El cálculo alcanzó el umbral de 2+ facturas vencidas e impagas.</summary>
    public bool ThresholdExceeded { get; private set; }

    public DateTimeOffset LastEvaluatedAtUtc { get; private set; }

    /// <summary>Implementación de ITenantEntity (Doc 01 §5.1).</summary>
    Guid ITenantEntity.CompanyId
    {
        get => CompanyId;
        set => CompanyId = value;
    }

    private CommercialStatusEvaluation(CommercialStatusEvaluationId id) : base(id)
    {
    }

    /// <summary>Crea la fotografía del día comercial con los conteos de la evaluación.</summary>
    public static CommercialStatusEvaluation Create(
        Guid companyId,
        DateOnly evaluationDate,
        CommercialStatus status,
        int overdueUnpaidInvoices,
        int pendingNotDueInvoices,
        bool hasActiveCommercialActivity,
        bool thresholdExceeded,
        DateTimeOffset evaluatedAtUtc)
    {
        if (companyId == Guid.Empty)
        {
            throw new ArgumentException("La empresa es obligatoria (Doc 03 §4.1).", nameof(companyId));
        }

        if (evaluationDate == default)
        {
            throw new ArgumentException("La fecha de evaluación es obligatoria.", nameof(evaluationDate));
        }

        ValidateCounts(overdueUnpaidInvoices, pendingNotDueInvoices);

        var evaluation = new CommercialStatusEvaluation(CommercialStatusEvaluationId.New())
        {
            CompanyId = companyId,
            EvaluationDate = evaluationDate,
            Status = status,
            OverdueUnpaidInvoices = overdueUnpaidInvoices,
            PendingNotDueInvoices = pendingNotDueInvoices,
            HasActiveCommercialActivity = hasActiveCommercialActivity,
            ThresholdExceeded = thresholdExceeded,
            LastEvaluatedAtUtc = evaluatedAtUtc,
        };

        return evaluation;
    }

    /// <summary>
    /// Actualiza la fotografía del día con una nueva evaluación (re-ejecución bajo
    /// demanda). La identidad (empresa, fecha) es inmutable: la clave de
    /// idempotencia no cambia.
    /// </summary>
    public void Update(
        CommercialStatus status,
        int overdueUnpaidInvoices,
        int pendingNotDueInvoices,
        bool hasActiveCommercialActivity,
        bool thresholdExceeded,
        DateTimeOffset evaluatedAtUtc)
    {
        ValidateCounts(overdueUnpaidInvoices, pendingNotDueInvoices);

        Status = status;
        OverdueUnpaidInvoices = overdueUnpaidInvoices;
        PendingNotDueInvoices = pendingNotDueInvoices;
        HasActiveCommercialActivity = hasActiveCommercialActivity;
        ThresholdExceeded = thresholdExceeded;
        LastEvaluatedAtUtc = evaluatedAtUtc;
    }

    private static void ValidateCounts(int overdueUnpaidInvoices, int pendingNotDueInvoices)
    {
        if (overdueUnpaidInvoices < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(overdueUnpaidInvoices), "El conteo de facturas vencidas no puede ser negativo.");
        }

        if (pendingNotDueInvoices < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pendingNotDueInvoices), "El conteo de facturas pendientes no puede ser negativo.");
        }
    }
}
