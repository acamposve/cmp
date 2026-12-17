using Cmp.Modules.BillingDocuments.Domain;

namespace Cmp.Modules.BillingDocuments.Application;

/// <summary>Cálculo determinista del estado comercial (Doc 08 §5.1-§5.3).</summary>
public sealed record CommercialStatusResult(
    CommercialStatus Status,
    int OverdueUnpaidInvoices,
    int PendingNotDueInvoices,
    DateOnly EvaluationDate);

/// <summary>
/// Motor de estado comercial (Doc 08 §5.1): jerarquía estricta
/// EnMora &gt; Pendiente &gt; AlDia &gt; SinActividad. Los vencimientos se comparan
/// con timestamps UTC; el día de evaluación se determina en la Zona Horaria
/// Comercial Oficial (constitution §23.5).
/// </summary>
public static class CommercialStatusEngine
{
    /// <summary>Calcula el día comercial en la zona horaria oficial (persistencia UTC).</summary>
    public static DateOnly ResolveEvaluationDate(DateTimeOffset nowUtc, TimeZoneInfo commercialTimeZone)
        => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(nowUtc, commercialTimeZone).DateTime);

    /// <summary>
    /// Evalúa las facturas de la empresa. Una factura vencida e impaga es
    /// <c>Pending</c> con <c>DueAt &lt; nowUtc</c>; una deuda vigente no vencida es
    /// <c>Pending</c> con <c>DueAt &gt;= nowUtc</c>. Las anuladas y pagadas no
    /// participan del cálculo de mora.
    /// </summary>
    public static CommercialStatusResult Evaluate(
        bool hasActiveSubscriptionsOrLicenses,
        IReadOnlyCollection<Invoice> invoices,
        DateTimeOffset nowUtc,
        TimeZoneInfo commercialTimeZone)
    {
        var overdue = invoices.Count(i => i.Status == InvoiceStatus.Pending && i.DueAt < nowUtc);
        var pendingNotDue = invoices.Count(i => i.Status == InvoiceStatus.Pending && i.DueAt >= nowUtc);

        var status = overdue >= 1
            ? CommercialStatus.EnMora
            : pendingNotDue >= 1
                ? CommercialStatus.Pendiente
                : hasActiveSubscriptionsOrLicenses
                    ? CommercialStatus.AlDia
                    : CommercialStatus.SinActividad;

        return new CommercialStatusResult(
            status, overdue, pendingNotDue, ResolveEvaluationDate(nowUtc, commercialTimeZone));
    }
}
