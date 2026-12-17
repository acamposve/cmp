using System.Globalization;
using System.Text.Json;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;

namespace Cmp.Modules.BillingDocuments.Application;

/// <summary>
/// Sobres de los eventos de mora emitidos por el motor (Doc 08 §7.2). Todos se
/// encolan en el Outbox dentro de la evaluación; los payloads validan contra
/// contracts/events/v1/&lt;EventType&gt;.v1.json.
/// </summary>
public static class CommercialStatusEventEnvelope
{
    public const string Triggered = "CompanyDelinquencyTriggered";
    public const string Resolved = "CompanyDelinquencyResolved";
    public const string ThresholdExceeded = "CompanyDelinquencyThresholdExceeded";
    public const string Regularized = "CompanyDelinquencyRegularized";

    public static IntegrationEventEnvelope CompanyDelinquencyTriggered(
        Guid companyId, CommercialStatusResult result, DateTimeOffset occurredAtUtc, Guid? correlationId)
        => Build(
            Triggered, companyId, occurredAtUtc, correlationId, EventPriority.Normal,
            new
            {
                companyId,
                status = result.Status.ToString(),
                overdueUnpaidInvoices = result.OverdueUnpaidInvoices,
                pendingNotDueInvoices = result.PendingNotDueInvoices,
                triggeredAt = occurredAtUtc,
                evaluationDate = FormatDate(result.EvaluationDate),
            });

    public static IntegrationEventEnvelope CompanyDelinquencyResolved(
        Guid companyId, CommercialStatusResult result, DateTimeOffset occurredAtUtc, Guid? correlationId)
        => Build(
            Resolved, companyId, occurredAtUtc, correlationId, EventPriority.Normal,
            new
            {
                companyId,
                status = result.Status.ToString(),
                overdueUnpaidInvoices = result.OverdueUnpaidInvoices,
                pendingNotDueInvoices = result.PendingNotDueInvoices,
                resolvedAt = occurredAtUtc,
                evaluationDate = FormatDate(result.EvaluationDate),
            });

    public static IntegrationEventEnvelope CompanyDelinquencyThresholdExceeded(
        Guid companyId, CommercialStatusResult result, DateTimeOffset occurredAtUtc, Guid? correlationId)
        => Build(
            ThresholdExceeded, companyId, occurredAtUtc, correlationId, EventPriority.HighPriorityRevocation,
            new
            {
                companyId,
                overdueUnpaidInvoices = result.OverdueUnpaidInvoices,
                pendingNotDueInvoices = result.PendingNotDueInvoices,
                exceededAt = occurredAtUtc,
                evaluationDate = FormatDate(result.EvaluationDate),
            });

    public static IntegrationEventEnvelope CompanyDelinquencyRegularized(
        Guid companyId, CommercialStatusResult result, DateTimeOffset occurredAtUtc, Guid? correlationId)
        => Build(
            Regularized, companyId, occurredAtUtc, correlationId, EventPriority.Normal,
            new
            {
                companyId,
                overdueUnpaidInvoices = result.OverdueUnpaidInvoices,
                pendingNotDueInvoices = result.PendingNotDueInvoices,
                regularizedAt = occurredAtUtc,
                evaluationDate = FormatDate(result.EvaluationDate),
            });

    private static IntegrationEventEnvelope Build(
        string eventType,
        Guid companyId,
        DateTimeOffset occurredAtUtc,
        Guid? correlationId,
        EventPriority priority,
        object payload)
        => new(
            EventId: Guid.CreateVersion7(),
            EventType: eventType,
            OccurredAtUtc: occurredAtUtc,
            CompanyId: companyId,
            ProductId: null,
            SchemaVersion: IntegrationEventEnvelope.CurrentSchemaVersion,
            CorrelationId: correlationId,
            Priority: priority,
            Payload: JsonSerializer.SerializeToDocument(payload));

    private static string FormatDate(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
