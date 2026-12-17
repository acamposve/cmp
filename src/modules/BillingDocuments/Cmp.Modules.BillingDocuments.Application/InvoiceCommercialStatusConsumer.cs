using Cmp.BuildingBlocks.EventContracts;

namespace Cmp.Modules.BillingDocuments.Application;

/// <summary>
/// Consumidor interno de los eventos de factura (Doc 08 §5.3): ante
/// InvoiceRegistered, InvoicePaid o InvoiceVoided (incluida la variante con hueco)
/// re-evalúa bajo demanda el estado comercial de la empresa afectada. La
/// invocación es idempotente porque el job compara contra la última fotografía.
/// </summary>
public sealed class InvoiceCommercialStatusConsumer(
    CommercialStatusEvaluationJob job) : IEventHandler<IntegrationEventEnvelope>
{
    private static readonly HashSet<string> TriggerEventTypes = new(StringComparer.Ordinal)
    {
        "InvoiceRegistered",
        "InvoicePaid",
        "InvoiceVoided",
        "InvoiceVoidedCoverageGap",
    };

    public async Task HandleAsync(
        IntegrationEventEnvelope integrationEvent, CancellationToken cancellationToken = default)
    {
        if (!TriggerEventTypes.Contains(integrationEvent.EventType)
            || integrationEvent.CompanyId is not { } companyId)
        {
            return;
        }

        await job.EvaluateCompanyAsync(companyId, cancellationToken);
    }
}
