using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.Modules.BillingDocuments.Domain;

namespace Cmp.Modules.BillingDocuments.Application;

/// <summary>
/// Consumidor de <c>SubscriptionRenewalRequested</c> (Doc 08 §8.3, constitution
/// §9.1): genera automáticamente la factura de renovación en estado Pending con
/// los períodos de cobertura de la suscripción solicitante. Idempotente por
/// referencia externa determinista <c>RENEWAL-{subscriptionId}-{periodEnd}</c>
/// (I-7): un re-entrega del evento no duplica la factura.
/// </summary>
public sealed class SubscriptionRenewalRequestedConsumer(
    IInvoiceRepository repository,
    IAuditRecorder audit,
    IClock clock) : IEventHandler<IntegrationEventEnvelope>
{
    public const string RenewalEventType = "SubscriptionRenewalRequested";

    public async Task HandleAsync(IntegrationEventEnvelope envelope, CancellationToken cancellationToken = default)
    {
        if (envelope.EventType != RenewalEventType)
        {
            return;
        }

        var payload = envelope.Payload.RootElement;
        var companyId = payload.GetProperty("companyId").GetGuid();
        var subscriptionId = payload.GetProperty("subscriptionId").GetGuid();
        var productId = payload.GetProperty("productId").GetGuid();
        var periodEnd = payload.GetProperty("periodEnd").GetDateTimeOffset();

        // Factura de renovación: cubre el período siguiente al que vence
        // (constitution §9.1: cada ítem con inicio y fin de cobertura explícitos).
        var externalRef = $"RENEWAL-{subscriptionId}-{periodEnd:yyyyMMdd}";
        if (await repository.GetByExternalRefAsync(companyId, externalRef, cancellationToken) is not null)
        {
            return; // Idempotente: la factura de renovación ya existe (I-7).
        }

        var invoice = Invoice.Register(
            companyId,
            externalRef,
            issuedAt: clock.UtcNow,
            dueAt: periodEnd,
            items: [new InvoiceItemData(subscriptionId, productId, periodEnd, periodEnd.AddMonths(1))],
            occurredAtUtc: clock.UtcNow);

        await repository.AddAsync(invoice, cancellationToken);
        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Billing,
            AuditEventActorType.Process,
            BillingDocumentsSystemActor.Id,
            companyId,
            "billing.invoices.auto-renewal",
            "Invoice",
            invoice.Id.Value,
            null,
            JsonSerializer.SerializeToDocument(new
            {
                externalDocumentRef = externalRef,
                subscriptionId,
                coverageStart = periodEnd,
                coverageEnd = periodEnd.AddMonths(1),
            }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            envelope.CorrelationId), cancellationToken);
    }
}
