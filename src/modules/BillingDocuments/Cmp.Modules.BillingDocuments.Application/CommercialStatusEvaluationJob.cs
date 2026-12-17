using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.BillingDocuments.Domain;
using Cmp.Modules.Companies.PublicApi;
using Cmp.Modules.Licenses.PublicApi;
using Cmp.Modules.Subscriptions.PublicApi;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Cmp.Modules.BillingDocuments.Application;

/// <summary>Resultado de evaluar una empresa (Doc 08 §5.3).</summary>
public sealed record CommercialStatusEvaluationOutcome(
    Guid CompanyId,
    CommercialStatusResult Result,
    IReadOnlyList<string> EmittedEventTypes);

/// <summary>Resumen de una pasada del job sobre todas las empresas evaluables.</summary>
public sealed record CommercialStatusRunSummary(IReadOnlyList<CommercialStatusEvaluationOutcome> Evaluations)
{
    public int CompaniesEvaluated => Evaluations.Count;
    public int EventsEmitted => Evaluations.Sum(e => e.EmittedEventTypes.Count);
}

/// <summary>
/// Job de evaluación comercial (Doc 08 §5.3, constitution §10): evalúa las empresas
/// Active/Suspended, detecta transiciones de umbral (1 vs. 2+ facturas vencidas) y
/// encola los eventos de mora en el Outbox. Idempotente por
/// <c>evaluation_date + company_id</c>: la fotografía diaria evita duplicar
/// eventos ante re-ejecuciones; las transiciones se comparan contra la última
/// fotografía persistida.
/// </summary>
public sealed partial class CommercialStatusEvaluationJob(
    ICompaniesApi companies,
    IInvoiceRepository invoices,
    ICommercialStatusEvaluationRepository evaluations,
    ISubscriptionsApi subscriptions,
    ILicensesApi licenses,
    IOutboxWriter outbox,
    IUnitOfWork unitOfWork,
    ITenantContextAccessor tenantAccessor,
    IOptions<CommercialStatusOptions> options,
    TimeProvider clock,
    ILogger<CommercialStatusEvaluationJob> logger)
{
    [LoggerMessage(Level = LogLevel.Information,
        Message = "Commercial status run: {Companies} companies evaluated, {Events} events emitted.")]
    private partial void LogRunCompleted(int companies, int events);

    /// <summary>
    /// Evaluación programada (horaria): todas las empresas Active o Suspended.
    /// Deactivated no se evalúa (Doc 08 §5.2).
    /// </summary>
    public async Task<CommercialStatusRunSummary> RunHourlyAsync(CancellationToken ct = default)
        => await RunAsPlatformAsync(async () =>
        {
            var outcomes = new List<CommercialStatusEvaluationOutcome>();
            foreach (var company in await companies.ListActiveOrSuspendedAsync(ct))
            {
                outcomes.Add(await EvaluateCoreAsync(company, ct));
            }

            var summary = new CommercialStatusRunSummary(outcomes);
            LogRunCompleted(summary.CompaniesEvaluated, summary.EventsEmitted);
            return summary;
        });

    /// <summary>
    /// Evaluación bajo demanda ante InvoiceRegistered/InvoicePaid/InvoiceVoided
    /// (Doc 08 §5.3): recalcula una sola empresa en contexto de plataforma.
    /// </summary>
    public async Task<CommercialStatusEvaluationOutcome?> EvaluateCompanyAsync(
        Guid companyId, CancellationToken ct = default)
        => await RunAsPlatformAsync(async () =>
        {
            var company = await companies.GetByIdAsync(companyId, ct);
            if (company is null || !IsEvaluable(company.Status))
            {
                return (CommercialStatusEvaluationOutcome?)null;
            }

            return await EvaluateCoreAsync(company, ct);
        });

    private async Task<CommercialStatusEvaluationOutcome> EvaluateCoreAsync(
        CompanySummaryDto company, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById(options.Value.CommercialTimeZoneId);
        var companyInvoices = await invoices.ListByCompanyAsync(company.Id, ct);

        // Actividad comercial vigente (Doc 08 §5.1): suscripción Active/GracePeriod
        // o licencia Active. Solo se consulta licencias si no hay suscripción activa.
        var hasActiveActivity = await subscriptions.HasActiveCommercialActivityAsync(company.Id, ct)
            || await licenses.HasActiveCommercialActivityAsync(company.Id, ct);

        var result = CommercialStatusEngine.Evaluate(
            hasActiveActivity, companyInvoices, now, timeZone);
        var latest = await evaluations.GetLatestByCompanyAsync(company.Id, ct);

        var thresholdExceeded = result.OverdueUnpaidInvoices >= 2;
        var wasSuspended = string.Equals(company.Status, "Suspended", StringComparison.Ordinal);
        var wasThresholdExceeded = latest?.ThresholdExceeded ?? wasSuspended;
        var wasInMora = latest?.Status == CommercialStatus.EnMora
            || (latest is null && wasSuspended);

        var emitted = new List<string>();
        var correlationId = CurrentCorrelationId();

        // Empresa entra en EnMora (transición desde otro estado o sin estado previo).
        if (result.Status == CommercialStatus.EnMora && !wasInMora)
        {
            await EnqueueAsync(
                CommercialStatusEventEnvelope.CompanyDelinquencyTriggered(
                    company.Id, result, now, correlationId), ct);
            emitted.Add(CommercialStatusEventEnvelope.Triggered);
        }

        // Umbral agravado (2+ vencidas): solo al superarlo estando Active. Si la
        // empresa ya estaba Suspended no se re-emite (idempotencia del Worker).
        if (thresholdExceeded && !wasThresholdExceeded && !wasSuspended)
        {
            await EnqueueAsync(
                CommercialStatusEventEnvelope.CompanyDelinquencyThresholdExceeded(
                    company.Id, result, now, correlationId), ct);
            emitted.Add(CommercialStatusEventEnvelope.ThresholdExceeded);
        }

        // Regularización (< 2 vencidas tras haber superado el umbral) y salida de
        // EnMora. Se emiten una vez por transición y alimentan la reactivación
        // automática del Worker sin extensión de cobertura (constitution §10.3).
        if (!thresholdExceeded && wasThresholdExceeded && (latest is not null || wasSuspended))
        {
            await EnqueueAsync(
                CommercialStatusEventEnvelope.CompanyDelinquencyRegularized(
                    company.Id, result, now, correlationId), ct);
            emitted.Add(CommercialStatusEventEnvelope.Regularized);
        }

        if (wasInMora && (result.Status != CommercialStatus.EnMora || (wasThresholdExceeded && !thresholdExceeded)))
        {
            await EnqueueAsync(
                CommercialStatusEventEnvelope.CompanyDelinquencyResolved(
                    company.Id, result, now, correlationId), ct);
            emitted.Add(CommercialStatusEventEnvelope.Resolved);
        }

        await PersistEvaluationAsync(latest, company.Id, result, hasActiveActivity, thresholdExceeded, now, ct);

        // Persistencia explícita: el job no pasa por el pipeline de MediatR
        // (UnitOfWorkBehavior); el commit incluye la fotografía (Doc 10 §4.1).
        await unitOfWork.SaveChangesAsync(ct);

        return new CommercialStatusEvaluationOutcome(company.Id, result, emitted);
    }

    private async Task PersistEvaluationAsync(
        CommercialStatusEvaluation? latest,
        Guid companyId,
        CommercialStatusResult result,
        bool hasActiveActivity,
        bool thresholdExceeded,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (latest is not null && latest.EvaluationDate >= result.EvaluationDate)
        {
            latest.Update(
                result.Status,
                result.OverdueUnpaidInvoices,
                result.PendingNotDueInvoices,
                hasActiveActivity,
                thresholdExceeded,
                now);
            return;
        }

        var evaluation = CommercialStatusEvaluation.Create(
            companyId,
            result.EvaluationDate,
            result.Status,
            result.OverdueUnpaidInvoices,
            result.PendingNotDueInvoices,
            hasActiveActivity,
            thresholdExceeded,
            now);
        await evaluations.AddAsync(evaluation, ct);
    }

    private async Task EnqueueAsync(Cmp.BuildingBlocks.EventContracts.IntegrationEventEnvelope envelope, CancellationToken ct)
        => await outbox.EnqueueAsync(envelope, ct);

    private Guid? CurrentCorrelationId()
    {
        var correlationId = tenantAccessor.Current.CorrelationId;
        return correlationId == Guid.Empty ? null : correlationId;
    }

    private async Task<T> RunAsPlatformAsync<T>(Func<Task<T>> body)
    {
        var previous = tenantAccessor.Current;
        tenantAccessor.SetContext(new TenantContext(
            null, null, null, IsPlatformAdmin: true, Guid.CreateVersion7()));
        try
        {
            return await body();
        }
        finally
        {
            // Restaura el contexto anterior: si el job corre dentro del dispatcher
            // del Outbox, el resto del ciclo conserva su contexto de plataforma.
            tenantAccessor.SetContext(previous);
        }
    }

    private static bool IsEvaluable(string status)
        => string.Equals(status, "Active", StringComparison.Ordinal)
           || string.Equals(status, "Suspended", StringComparison.Ordinal);
}
