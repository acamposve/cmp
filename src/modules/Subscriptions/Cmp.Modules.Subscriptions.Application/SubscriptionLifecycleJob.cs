using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Subscriptions.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Cmp.Modules.Subscriptions.Application;

/// <summary>
/// Opciones del job de ciclo de vida (constitution §8.1, §23.5): gracia
/// configurable a nivel de plataforma y Zona Horaria Comercial Oficial para los
/// cortes administrativos. Persistencia siempre en UTC <c>timestamptz</c>.
/// </summary>
public sealed class SubscriptionLifecycleOptions
{
    public const string SectionName = "SubscriptionLifecycle";

    /// <summary>Duración del período de gracia en días (constitution §8.1, configurable).</summary>
    public int GracePeriodDays { get; set; } = 5;

    /// <summary>Zona Horaria Comercial Oficial (constitution §23.5): regula los
    /// cortes administrativos; la persistencia permanece en UTC.</summary>
    public string CommercialTimeZoneId { get; set; } = "America/Montevideo";
}

/// <summary>
/// Job diario de ciclo de vida de suscripciones (Doc 07 §3, constitution §8.1–8.4):
/// (1) generación anticipada de renovaciones con 15 días de antelación, (2) transición
/// a período de gracia, (3) corte por expiración de la suscripción, (4) la activación
/// por pago llega desde BillingDocuments (W3-T4). La expiración de las licencias la
/// ejecuta el host con <c>LicenseExpirationJob</c> (límite de módulos, Doc 01 §4.2).
/// Idempotente por <c>job_date + subscription_id</c> (Doc 07 §3.1); fechas evaluadas
/// en la Zona Horaria Comercial Oficial y persistidas en UTC (§23.5).
/// </summary>
public sealed partial class SubscriptionLifecycleJob(
    ISubscriptionRepository subscriptions,
    IOutboxWriter outbox,
    IUnitOfWork unitOfWork,
    ITenantContextAccessor tenantAccessor,
    IOptions<SubscriptionLifecycleOptions> options,
    TimeProvider clock,
    ILogger<SubscriptionLifecycleJob> logger)
{
    [LoggerMessage(Level = LogLevel.Information,
        Message = "Subscription lifecycle run: {Renewals} renewals requested, {Grace} grace periods opened, {Expirations} expirations.")]
    private partial void LogRunCompleted(int renewals, int grace, int expirations);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Subscription lifecycle step {Step} failed for {EntityId}: {Error}")]
    private partial void LogStepFailed(string step, string entityId, string error);

    /// <summary>Ejecuta el ciclo diario completo y devuelve los efectos por paso,
    /// incluidos los ids de suscripciones expiradas para la reacción del módulo
    /// Licenses (Push Revocation, Doc 07 §3.2 paso 3).</summary>
    public async Task<SubscriptionLifecycleRunSummary> RunDailyCycleAsync(CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();

        // Job de plataforma (Doc 03 §4.3): opera sobre todas las empresas, sin
        // filtro multi-tenant. El contexto se restaura al salir (fail-closed).
        tenantAccessor.SetContext(new TenantContext(null, null, null, IsPlatformAdmin: true, Guid.CreateVersion7()));
        try
        {
            return await RunDailyCycleCoreAsync(now, ct);
        }
        finally
        {
            tenantAccessor.SetContext(TenantContext.Empty);
        }
    }

    private async Task<SubscriptionLifecycleRunSummary> RunDailyCycleCoreAsync(DateTimeOffset now, CancellationToken ct)
    {
        var renewalRequestedIds = new List<Guid>();
        var graceTransitionIds = new List<Guid>();
        var expiredSubscriptionIds = new List<Guid>();

        // Paso 1: generación anticipada de renovaciones (constitution §8.3).
        foreach (var subscription in await subscriptions.ListDueForRenewalAsync(now, ct))
        {
            try
            {
                subscription.RequestRenewal(now);
                await EnqueueRenewalRequestedAsync(subscription, ct);
                renewalRequestedIds.Add(subscription.Id.Value);
            }
            catch (InvalidOperationException ex)
            {
                LogStepFailed("RenewalRequested", subscription.Id.Value.ToString(), ex.Message);
            }
        }

        // Paso 2: transición a período de gracia (la suscripción permanece Active).
        foreach (var subscription in await subscriptions.ListPendingGraceTransitionAsync(now, ct))
        {
            try
            {
                var graceEndsAt = now.AddDays(options.Value.GracePeriodDays);
                subscription.EnterGracePeriod(graceEndsAt, now);
                graceTransitionIds.Add(subscription.Id.Value);
            }
            catch (InvalidOperationException ex)
            {
                LogStepFailed("GraceTransition", subscription.Id.Value.ToString(), ex.Message);
            }
        }

        // Paso 3: corte por expiración — sin extensión gratuita de cobertura (§8.3).
        foreach (var subscription in await subscriptions.ListGraceExpiredAsync(now, ct))
        {
            try
            {
                subscription.Expire(now);
                await EnqueueSubscriptionExpiredAsync(subscription, ct);
                expiredSubscriptionIds.Add(subscription.Id.Value);
            }
            catch (InvalidOperationException ex)
            {
                LogStepFailed("Expiration", subscription.Id.Value.ToString(), ex.Message);
            }
        }

        var run = new SubscriptionLifecycleRunSummary(
            renewalRequestedIds, graceTransitionIds, expiredSubscriptionIds);
        LogRunCompleted(run.RenewalsRequested, run.GraceTransitions, run.Expirations);

        // Persistencia explícita: el job no pasa por el pipeline de MediatR
        // (UnitOfWorkBehavior); el commit incluye los eventos del Outbox (Doc 10 §4.1).
        await unitOfWork.SaveChangesAsync(ct);
        return run;
    }

    private async Task EnqueueSubscriptionExpiredAsync(Subscription subscription, CancellationToken ct)
        => await outbox.EnqueueAsync(new IntegrationEventEnvelope(
            EventId: Guid.CreateVersion7(),
            EventType: "SubscriptionExpired",
            OccurredAtUtc: clock.GetUtcNow(),
            CompanyId: subscription.CompanyId,
            ProductId: subscription.ProductId,
            SchemaVersion: IntegrationEventEnvelope.CurrentSchemaVersion,
            CorrelationId: null,
            Priority: EventPriority.HighPriorityRevocation,
            Payload: JsonSerializer.SerializeToDocument(new
            {
                companyId = subscription.CompanyId,
                subscriptionId = subscription.Id.Value,
                productId = subscription.ProductId,
                coverageEndedAt = subscription.CurrentPeriodEnd,
            })), ct);

    private async Task EnqueueRenewalRequestedAsync(Subscription subscription, CancellationToken ct)
        => await outbox.EnqueueAsync(new IntegrationEventEnvelope(
            EventId: Guid.CreateVersion7(),
            EventType: "SubscriptionRenewalRequested",
            OccurredAtUtc: clock.GetUtcNow(),
            CompanyId: subscription.CompanyId,
            ProductId: subscription.ProductId,
            SchemaVersion: IntegrationEventEnvelope.CurrentSchemaVersion,
            CorrelationId: null,
            Priority: EventPriority.Normal,
            Payload: JsonSerializer.SerializeToDocument(new
            {
                companyId = subscription.CompanyId,
                subscriptionId = subscription.Id.Value,
                productId = subscription.ProductId,
                periodEnd = subscription.CurrentPeriodEnd,
            })), ct);
}

/// <summary>Resumen de un ciclo del job diario (Doc 07 §3.2). Los ids de
/// suscripciones expiradas alimentan el corte de licencias del módulo Licenses.</summary>
public sealed class SubscriptionLifecycleRunSummary(
    IReadOnlyList<Guid> renewalRequestedIds,
    IReadOnlyList<Guid> graceTransitionIds,
    IReadOnlyList<Guid> expiredSubscriptionIds)
{
    /// <summary>Suscripciones con renovación anticipada solicitada (paso 1).</summary>
    public IReadOnlyList<Guid> RenewalRequestedIds { get; } = renewalRequestedIds;

    /// <summary>Suscripciones que entraron en período de gracia (paso 2).</summary>
    public IReadOnlyList<Guid> GraceTransitionIds { get; } = graceTransitionIds;

    /// <summary>Suscripciones expiradas (paso 3); alimenta el corte de licencias.</summary>
    public IReadOnlyList<Guid> ExpiredSubscriptionIds { get; } = expiredSubscriptionIds;

    public int RenewalsRequested => RenewalRequestedIds.Count;
    public int GraceTransitions => GraceTransitionIds.Count;
    public int Expirations => ExpiredSubscriptionIds.Count;
}
