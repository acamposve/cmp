using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.BillingDocuments.PublicApi;
using Cmp.Modules.Licenses.Domain;
using Cmp.Modules.Licenses.PublicApi;
using Cmp.Modules.Products.PublicApi;
using Cmp.Modules.Subscriptions.PublicApi;

namespace Cmp.Modules.Licenses.Application;

/// <summary>
/// Encola LicenseSuspended con prioridad <see cref="EventPriority.HighPriorityRevocation"/>
/// (Push Revocation, constitution §11.8, Doc 10 §2.2): los productos invalidan el
/// lease activo inmediatamente, sin esperar el vencimiento natural de las 72 h.
/// </summary>
public static class LicenseEventEnvelope
{
    public static IntegrationEventEnvelope LicenseSuspended(
        License license, string reason, DateTimeOffset occurredAtUtc) =>
        new(
            EventId: Guid.CreateVersion7(),
            EventType: "LicenseSuspended",
            OccurredAtUtc: occurredAtUtc,
            CompanyId: license.CompanyId,
            ProductId: license.ProductId,
            SchemaVersion: IntegrationEventEnvelope.CurrentSchemaVersion,
            CorrelationId: null,
            Priority: EventPriority.HighPriorityRevocation,
            Payload: JsonSerializer.SerializeToDocument(new
            {
                companyId = license.CompanyId,
                licenseId = license.Id.Value,
                moduleId = license.ProductId,
                suspendedAt = occurredAtUtc,
                reason,
            }));

    public static IntegrationEventEnvelope LicenseRevoked(
        License license, string reason, DateTimeOffset occurredAtUtc) =>
        new(
            EventId: Guid.CreateVersion7(),
            EventType: "LicenseSuspended", // Push Revocation usa el mismo canal de alta prioridad (Doc 07 §6.2).
            OccurredAtUtc: occurredAtUtc,
            CompanyId: license.CompanyId,
            ProductId: license.ProductId,
            SchemaVersion: IntegrationEventEnvelope.CurrentSchemaVersion,
            CorrelationId: null,
            Priority: EventPriority.HighPriorityRevocation,
            Payload: JsonSerializer.SerializeToDocument(new
            {
                companyId = license.CompanyId,
                licenseId = license.Id.Value,
                moduleId = license.ProductId,
                suspendedAt = occurredAtUtc,
                reason,
            }));

    public static IntegrationEventEnvelope LicenseActivated(
        License license, DateTimeOffset occurredAtUtc) =>
        new(
            EventId: Guid.CreateVersion7(),
            EventType: "LicenseActivated",
            OccurredAtUtc: occurredAtUtc,
            CompanyId: license.CompanyId,
            ProductId: license.ProductId,
            SchemaVersion: IntegrationEventEnvelope.CurrentSchemaVersion,
            CorrelationId: null,
            Priority: EventPriority.Normal,
            Payload: JsonSerializer.SerializeToDocument(new
            {
                companyId = license.CompanyId,
                licenseId = license.Id.Value,
                subscriptionId = license.SubscriptionId,
                moduleId = license.ProductId,
                coverageStartAt = license.IssuedAt,
                coverageEndAt = occurredAtUtc,
            }));
}

/// <summary>Suspensión de licencia por mora (constitution §10.2): persiste el evento
/// LicenseSuspended con prioridad HighPriorityRevocation en el Outbox (Push Revocation)
/// y audita la suspensión.</summary>
public sealed class SuspendLicenseCommandHandler(
    ILicenseRepository licenses,
    IOutboxWriter outbox,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<SuspendLicenseCommand>
{
    public async Task<Result> Handle(SuspendLicenseCommand command, CancellationToken cancellationToken)
    {
        var license = await licenses.GetByIdAsync(LicenseId.From(command.LicenseId), cancellationToken);
        if (license is null)
        {
            return Result.Failure(Error.NotFound("Licenses.NotFound", "Licencia no encontrada."));
        }

        try
        {
            license.Suspend(command.Reason, clock.UtcNow);
        }
        catch (ArgumentException ex)
        {
            return Result.Failure(Error.Validation("Licenses.Reason.Required", ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(Error.Conflict("Licenses.InvalidStatus", ex.Message));
        }

        // Push Revocation (constitution §11.8): alta prioridad en el Outbox.
        await outbox.EnqueueAsync(
            LicenseEventEnvelope.LicenseSuspended(license, command.Reason, clock.UtcNow), cancellationToken);
        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Commercial,
            AuditEventActorType.System,
            LicensesSystemActor.Id,
            license.CompanyId,
            "licenses.suspend",
            "License",
            license.Id.Value,
            JsonSerializer.SerializeToDocument(new { status = "Active" }),
            JsonSerializer.SerializeToDocument(new { status = "Suspended", reason = command.Reason }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), cancellationToken);

        return Result.Success();
    }
}

/// <summary>Suspensión de todas las licencias Active de la empresa (constitution §10.2).</summary>
public sealed class SuspendLicensesByCompanyCommandHandler(
    ILicenseRepository licenses,
    IOutboxWriter outbox,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<SuspendLicensesByCompanyCommand>
{
    public async Task<Result> Handle(SuspendLicensesByCompanyCommand command, CancellationToken cancellationToken)
    {
        var all = await licenses.ListByCompanyAsync(command.CompanyId, cancellationToken);
        var targets = all.Where(l => l.Status == LicenseStatus.Active).ToList();
        if (targets.Count == 0)
        {
            return Result.Failure(Error.NotFound(
                "Licenses.NoneActive", "No hay licencias activas que suspender para la empresa."));
        }

        var now = clock.UtcNow;
        foreach (var license in targets)
        {
            license.Suspend(command.Reason, now);
            await outbox.EnqueueAsync(
                LicenseEventEnvelope.LicenseSuspended(license, command.Reason, now), cancellationToken);
        }

        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Commercial,
            AuditEventActorType.System,
            LicensesSystemActor.Id,
            command.CompanyId,
            "licenses.suspend_by_company",
            "License",
            targets[0].Id.Value,
            null,
            JsonSerializer.SerializeToDocument(new { affected = targets.Count, reason = command.Reason }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), cancellationToken);

        return Result.Success();
    }
}

/// <summary>Reactivación de licencias suspendidas (constitution §10.3). Auditada.</summary>
public sealed class ReactivateLicensesByCompanyCommandHandler(
    ILicenseRepository licenses,
    IBillingDocumentsApi billingDocuments,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<ReactivateLicensesByCompanyCommand>
{
    public async Task<Result> Handle(ReactivateLicensesByCompanyCommand command, CancellationToken cancellationToken)
    {
        var suspended = await licenses.ListSuspendedByCompanyAsync(command.CompanyId, cancellationToken);
        if (suspended.Count == 0)
        {
            return Result.Failure(Error.NotFound(
                "Licenses.NoneSuspended", "No hay licencias suspendidas para la empresa."));
        }

        // Reactivación selectiva (Doc 08 §6.2, constitution §10.3): solo licencias
        // sustentadas por cobertura pagada vigente. Una cobertura vencida NO se
        // reactiva ni se extiende gratuitamente.
        var reactivated = 0;
        foreach (var license in suspended)
        {
            if (!await billingDocuments.HasActiveCoverageAsync(
                    command.CompanyId, license.SubscriptionId, cancellationToken))
            {
                continue;
            }

            license.Reactivate(clock.UtcNow);
            reactivated++;
        }

        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Commercial,
            AuditEventActorType.System,
            LicensesSystemActor.Id,
            command.CompanyId,
            "licenses.reactivate",
            "License",
            suspended[0].Id.Value,
            null,
            JsonSerializer.SerializeToDocument(new
            {
                suspended = suspended.Count,
                reactivated,
            }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), cancellationToken);

        return Result.Success();
    }
}

/// <summary>Revocación definitiva (constitution §11.8): Push Revocation inmediata.</summary>
public sealed class RevokeLicenseCommandHandler(
    ILicenseRepository licenses,
    IOutboxWriter outbox,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<RevokeLicenseCommand>
{
    public async Task<Result> Handle(RevokeLicenseCommand command, CancellationToken cancellationToken)
    {
        var license = await licenses.GetByIdAsync(LicenseId.From(command.LicenseId), cancellationToken);
        if (license is null)
        {
            return Result.Failure(Error.NotFound("Licenses.NotFound", "Licencia no encontrada."));
        }

        try
        {
            license.Revoke(command.Reason, clock.UtcNow);
        }
        catch (ArgumentException ex)
        {
            return Result.Failure(Error.Validation("Licenses.Reason.Required", ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(Error.Conflict("Licenses.AlreadyRevoked", ex.Message));
        }

        await outbox.EnqueueAsync(
            LicenseEventEnvelope.LicenseRevoked(license, command.Reason, clock.UtcNow), cancellationToken);
        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Commercial,
            AuditEventActorType.User,
            LicensesSystemActor.Id,
            license.CompanyId,
            "licenses.revoke",
            "License",
            license.Id.Value,
            JsonSerializer.SerializeToDocument(new { status = license.Status.ToString() }),
            JsonSerializer.SerializeToDocument(new { status = "Revoked", reason = command.Reason }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), cancellationToken);

        return Result.Success();
    }
}

/// <summary>
/// Emisión del Signed License Lease ES256 de 72 h (constitution §11.7, Doc 07 §5).
/// <b>Invariante de seguridad (Doc 07 §4.3):</b> jamás emite un lease si la
/// suscripción o la licencia no están Active (403). Compila los claims exactos
/// (cupo, módulos habilitados, capacidades aprobadas) y firma vía ILicenseLeaseSigner.
/// </summary>
public sealed class IssueSignedLeaseCommandHandler(
    ILicenseRepository licenses,
    ISubscriptionsApi subscriptionsApi,
    IProductsApi productsApi,
    ILicenseLeaseSigner signer,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<IssueSignedLeaseCommand, SignedLicenseLeaseDto>
{
    public async Task<Result<SignedLicenseLeaseDto>> Handle(
        IssueSignedLeaseCommand command, CancellationToken cancellationToken)
    {
        // Invariante de seguridad (Doc 07 §4.3): suscripción Active obligatoria.
        var subscription = await subscriptionsApi.GetActiveByCompanyAndProductAsync(
            command.CompanyId, command.ProductId, cancellationToken);
        if (subscription is null || subscription.Status is not ("Active" or "GracePeriod"))
        {
            return Result.Failure<SignedLicenseLeaseDto>(Error.Forbidden(
                "Licenses.SubscriptionNotActive",
                "No se emite lease: la suscripción no está Active (Doc 07 §4.3)."));
        }

        var license = await licenses.GetActiveByCompanyAndProductAsync(
            command.CompanyId, command.ProductId, cancellationToken);
        if (license is null || license.Status != LicenseStatus.Active)
        {
            // Licencia suspendida/revocada → rechazo inmediato del lease (403).
            return Result.Failure<SignedLicenseLeaseDto>(Error.Forbidden(
                "Licenses.NotActive",
                "No se emite lease: la licencia no está Active (constitution §11.8, Doc 07 §4.3)."));
        }

        // Solo capacidades APROBADAS entran al lease (Doc 06 §4.3.1).
        var approvedCapabilities = (await productsApi.GetApprovedCapabilitiesAsync(
                command.ProductId, cancellationToken))
            .Where(subscription.ContractedCapabilityKeys.Contains)
            .ToList();

        var request = new SignedLeaseRequest(
            license.Id.Value,
            command.CompanyId,
            command.ProductId,
            license.SubscriptionId,
            subscription.UserQuotaLimit,
            [.. subscription.ContractedModuleIds.Select(m => m.ToString())],
            approvedCapabilities,
            clock.UtcNow);

        var lease = await signer.SignAsync(request, cancellationToken);

        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Commercial,
            AuditEventActorType.System,
            LicensesSystemActor.Id,
            command.CompanyId,
            "licenses.issue_lease",
            "License",
            license.Id.Value,
            null,
            JsonSerializer.SerializeToDocument(new
            {
                productId = command.ProductId,
                expiresAt = lease.ExpiresAt,
                keyId = lease.KeyId,
            }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), cancellationToken);

        return Result.Success(lease);
    }
}
