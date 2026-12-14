using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Licenses.Domain;
using Microsoft.Extensions.Logging;

namespace Cmp.Modules.Licenses.Application;

/// <summary>
/// Corte de licencias por expiración (Doc 07 §3.2 paso 3, constitution §8.3):
/// invocado por el host con los ids de suscripciones expiradas que produce
/// <c>SubscriptionLifecycleJob</c>. Expira las licencias Active/Suspended de la
/// suscripción y encola <c>LicenseSuspended</c> (Push Revocation, §11.8) para que
/// el producto corte el acceso. Sin extensión gratuita de cobertura (§8.3).
/// </summary>
public sealed partial class LicenseExpirationJob(
    ILicenseRepository licenses,
    IOutboxWriter outbox,
    IAuditRecorder audit,
    IUnitOfWork unitOfWork,
    ITenantContextAccessor tenantAccessor,
    TimeProvider clock,
    ILogger<LicenseExpirationJob> logger)
{
    [LoggerMessage(Level = LogLevel.Information,
        Message = "License expiration for subscription {SubscriptionId}: {Expired} licenses expired.")]
    private partial void LogLicensesExpired(Guid subscriptionId, int expired);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "License expiration failed for license {LicenseId}: {Error}")]
    private partial void LogExpirationFailed(string licenseId, string error);

    /// <summary>
    /// Expira las licencias Active/Suspended de la suscripción indicada y encola
    /// <c>LicenseSuspended</c> (Push Revocation) por cada una. Idempotente: las
    /// licencias ya Expired/Revoked se ignoran (Doc 07 §3.1).
    /// </summary>
    public async Task<int> ExpireForSubscriptionAsync(Guid subscriptionId, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();

        // Job de plataforma (Doc 03 §4.3): sin filtro multi-tenant; fail-closed al salir.
        tenantAccessor.SetContext(new TenantContext(null, null, null, IsPlatformAdmin: true, Guid.CreateVersion7()));
        try
        {
            return await ExpireCoreAsync(subscriptionId, now, ct);
        }
        finally
        {
            tenantAccessor.SetContext(TenantContext.Empty);
        }
    }

    private async Task<int> ExpireCoreAsync(Guid subscriptionId, DateTimeOffset now, CancellationToken ct)
    {
        var candidates = await licenses.ListExpirableBySubscriptionAsync(subscriptionId, ct);
        var expiredCount = 0;

        foreach (var license in candidates)
        {
            try
            {
                license.Expire(now);
                await outbox.EnqueueAsync(
                    LicenseEventEnvelope.LicenseSuspended(license, "grace_period_expired", now), ct);
                await AuditExpirationAsync(license, ct);
                expiredCount++;
            }
            catch (InvalidOperationException ex)
            {
                LogExpirationFailed(license.Id.Value.ToString(), ex.Message);
            }
        }

        LogLicensesExpired(subscriptionId, expiredCount);

        // Persistencia explícita: el job no pasa por el pipeline de MediatR
        // (UnitOfWorkBehavior); el commit incluye los eventos del Outbox (Doc 10 §4.1).
        await unitOfWork.SaveChangesAsync(ct);
        return expiredCount;
    }

    private async Task AuditExpirationAsync(License license, CancellationToken ct)
        => await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Commercial,
            AuditEventActorType.System,
            LicensesSystemActor.Id,
            license.CompanyId,
            "licenses.expire",
            "License",
            license.Id.Value,
            JsonSerializer.SerializeToDocument(new { status = license.Status.ToString() }),
            JsonSerializer.SerializeToDocument(new { status = "Expired", reason = "grace_period_expired" }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), ct);
}
