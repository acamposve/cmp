using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Licenses.Domain;
using Cmp.Modules.Licenses.PublicApi;
using Cmp.Modules.Products.PublicApi;
using Cmp.Modules.Subscriptions.PublicApi;

namespace Cmp.Modules.Licenses.Application;

/// <summary>
/// Actor de sistema determinista para operaciones sin usuario humano (Doc 11 §3.1).
/// </summary>
internal static class LicensesSystemActor
{
    public static readonly Guid Id = new("00000000-0000-0000-0000-000000000003");
}

/// <summary>
/// Emite una licencia Active (constitution §8.2): exige suscripción Active/GracePeriod
/// (pago confirmado; sin trials). Audita el alta y encola LicenseActivated en Outbox.
/// </summary>
public sealed class IssueLicenseCommandHandler(
    ILicenseRepository licenses,
    ISubscriptionsApi subscriptionsApi,
    IOutboxWriter outbox,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<IssueLicenseCommand, Guid>
{
    public async Task<Result<Guid>> Handle(IssueLicenseCommand command, CancellationToken cancellationToken)
    {
        // Invariante: la licencia deriva de una suscripción pagada (constitution §8.2).
        var subscription = await subscriptionsApi.GetActiveByCompanyAndProductAsync(
            command.CompanyId, command.ProductId, cancellationToken);
        if (subscription is null)
        {
            return Result.Failure<Guid>(Error.Conflict(
                "Licenses.SubscriptionNotActive",
                "No existe suscripción activa que sustente la licencia (constitution §8.2)."));
        }

        if (await licenses.ExistsActiveByCompanyAndProductAsync(command.CompanyId, command.ProductId, cancellationToken))
        {
            return Result.Failure<Guid>(Error.Conflict(
                "Licenses.Duplicate", "Ya existe una licencia activa para la empresa y producto."));
        }

        var license = Domain.License.Activate(
            command.CompanyId, command.SubscriptionId, command.ProductId, clock.UtcNow);

        await licenses.AddAsync(license, cancellationToken);

        // LicenseActivated en el Outbox, misma transacción (Doc 07 §6.2).
        await outbox.EnqueueAsync(
            LicenseEventEnvelope.LicenseActivated(license, clock.UtcNow), cancellationToken);
        await auditRecord(license, cancellationToken);

        return Result.Success(license.Id.Value);
    }

    private Task auditRecord(License license, CancellationToken ct) =>
        audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Commercial,
            AuditEventActorType.System,
            LicensesSystemActor.Id,
            license.CompanyId,
            "licenses.activate",
            "License",
            license.Id.Value,
            null,
            System.Text.Json.JsonSerializer.SerializeToDocument(new
            {
                subscriptionId = license.SubscriptionId,
                productId = license.ProductId,
            }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), ct);
}
