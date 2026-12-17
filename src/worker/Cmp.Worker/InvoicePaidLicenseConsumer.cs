using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.Modules.BillingDocuments.PublicApi;
using Cmp.Modules.Companies.PublicApi;
using Cmp.Modules.Licenses.Application;
using Cmp.Modules.Subscriptions.PublicApi;
using Microsoft.Extensions.Logging;

namespace Cmp.Worker;

/// <summary>
/// Consumidor de <c>InvoicePaid</c> (Doc 07 §3.2 paso 4, Doc 08 §7.2): la
/// confirmación de pago es el único disparador de activación de licencias
/// (constitution §8.2, I-3). Emite <c>IssueLicenseCommand</c> por cada suscripción
/// cubierta por los ítems pagados, solo si la empresa está Active; una licencia ya
/// activa se ignora (idempotencia). No extiende coberturas vencidas.
/// </summary>
public sealed partial class InvoicePaidLicenseConsumer(
    IBillingDocumentsApi billingDocuments,
    ICompaniesApi companies,
    ISubscriptionsApi subscriptions,
    ICommandHandler<IssueLicenseCommand, Guid> issueLicense,
    IUnitOfWork unitOfWork,
    ILogger<InvoicePaidLicenseConsumer> logger) : IEventHandler<IntegrationEventEnvelope>
{
    [LoggerMessage(Level = LogLevel.Warning,
        Message = "License activation after InvoicePaid failed for company {CompanyId}: {Error}")]
    private partial void LogActivationFailed(Guid companyId, string error);

    public async Task HandleAsync(
        IntegrationEventEnvelope integrationEvent, CancellationToken cancellationToken = default)
    {
        if (integrationEvent.EventType != "InvoicePaid"
            || integrationEvent.CompanyId is not { } companyId
            || integrationEvent.Payload.RootElement.TryGetProperty("invoiceId", out var invoiceIdElement) is false)
        {
            return;
        }

        var company = await companies.GetByIdAsync(companyId, cancellationToken);
        if (company is null || !string.Equals(company.Status, "Active", StringComparison.Ordinal))
        {
            return;
        }

        var invoice = await billingDocuments.GetInvoiceAsync(
            invoiceIdElement.GetGuid(), cancellationToken);
        if (invoice is null || !string.Equals(invoice.Status, "Paid", StringComparison.Ordinal))
        {
            // La factura pudo anularse después del pago: nunca se activa una licencia
            // sobre una factura no vigente (I-3, Doc 08 §4.1).
            return;
        }

        var activated = false;
        foreach (var subscriptionId in invoice.Items.Select(i => i.SubscriptionId).Distinct())
        {
            var subscription = await subscriptions.GetByIdAsync(subscriptionId, cancellationToken);
            if (subscription is null
                || subscription.Status is not ("Active" or "GracePeriod"))
            {
                continue;
            }

            var result = await issueLicense.Handle(
                new IssueLicenseCommand(companyId, subscription.Id, subscription.ProductId),
                cancellationToken);
            if (result.IsSuccess)
            {
                activated = true;
            }
            else if (result.Error.Code != "Licenses.Duplicate"
                && result.Error.Code != "Licenses.SubscriptionNotActive")
            {
                LogActivationFailed(companyId, result.Error.Code);
            }
        }

        if (activated)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
    }
}
