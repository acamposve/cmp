using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.Modules.Licenses.Application;
using Cmp.Modules.Licenses.PublicApi;
using Cmp.Modules.Subscriptions.PublicApi;
using Microsoft.Extensions.Logging;

namespace Cmp.Worker;

/// <summary>
/// Consumidor de <c>InvoiceVoidedCoverageGap</c> (Doc 08 §4.3, §7.2): al anular
/// una factura Paid que descubre un hueco de cobertura, suspende únicamente las
/// licencias Active de las suscripciones afectadas (Push Revocation, constitution
/// §11.8). Idempotente: una licencia ya Suspended no se vuelve a suspender.
/// </summary>
public sealed partial class InvoiceVoidedCoverageGapConsumer(
    ISubscriptionsApi subscriptions,
    ILicensesApi licenses,
    ICommandHandler<SuspendLicenseCommand> suspendLicense,
    IUnitOfWork unitOfWork,
    ILogger<InvoiceVoidedCoverageGapConsumer> logger) : IEventHandler<IntegrationEventEnvelope>
{
    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Coverage-gap suspension failed for company {CompanyId}: {Error}")]
    private partial void LogSuspensionFailed(Guid companyId, string error);

    public async Task HandleAsync(
        IntegrationEventEnvelope integrationEvent, CancellationToken cancellationToken = default)
    {
        if (integrationEvent.EventType != "InvoiceVoidedCoverageGap"
            || integrationEvent.CompanyId is not { } companyId
            || !integrationEvent.Payload.RootElement.TryGetProperty("coverageGaps", out var gaps)
            || gaps.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var subscriptionIds = new HashSet<Guid>();
        foreach (var gap in gaps.EnumerateArray())
        {
            if (gap.TryGetProperty("subscriptionId", out var subscriptionId)
                && subscriptionId.TryGetGuid(out var id))
            {
                subscriptionIds.Add(id);
            }
        }

        var changed = false;
        foreach (var subscriptionId in subscriptionIds)
        {
            var subscription = await subscriptions.GetByIdAsync(subscriptionId, cancellationToken);
            if (subscription is null)
            {
                continue;
            }

            var license = await licenses.GetByCompanyAndProductAsync(
                companyId, subscription.ProductId, cancellationToken);
            if (license is null || !string.Equals(license.Status, "Active", StringComparison.Ordinal))
            {
                continue;
            }

            var result = await suspendLicense.Handle(
                new SuspendLicenseCommand(license.Id, "InvoiceVoidedCoverageGap"),
                cancellationToken);
            if (result.IsSuccess)
            {
                changed = true;
            }
            else
            {
                LogSuspensionFailed(companyId, result.Error.Code);
            }
        }

        if (changed)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
    }
}
