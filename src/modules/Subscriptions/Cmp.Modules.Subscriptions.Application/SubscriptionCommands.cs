using Cmp.BuildingBlocks.Application;

namespace Cmp.Modules.Subscriptions.Application;

// ================================================================
// Comandos (Doc 07 §6.3). Toda escritura es exclusiva de CMP Admin
// (constitution §8.4) y se audita.
// ================================================================

/// <summary>Contratación directa de suscripción (CMP Admin, constitution §8.1).</summary>
public sealed record RegisterSubscriptionCommand(
    Guid CompanyId,
    Guid ProductId,
    string BillingCycle,
    int UserQuotaLimit,
    IReadOnlyList<Guid> ContractedModuleIds,
    IReadOnlyList<string> ContractedCapabilityKeys) : ICommand<Guid>;

/// <summary>Actualiza el alcance contratado (cupo, módulos, capacidades).</summary>
public sealed record UpdateSubscriptionScopeCommand(
    Guid SubscriptionId,
    int UserQuotaLimit,
    IReadOnlyList<Guid> ContractedModuleIds,
    IReadOnlyList<string> ContractedCapabilityKeys) : ICommand;

/// <summary>Renovación de período pagado (constitution §8.3).</summary>
public sealed record RenewSubscriptionCommand(Guid SubscriptionId, DateTimeOffset NewPeriodEnd) : ICommand;

/// <summary>Cancelación explícita (exclusiva de CMP Admin, constitution §8.4).</summary>
public sealed record CancelSubscriptionCommand(Guid SubscriptionId, string Reason) : ICommand;

/// <summary>Suspensión por mora confirmada desde BillingDocuments (constitution §10.2).</summary>
public sealed record SuspendSubscriptionForDelinquencyCommand(Guid CompanyId, string Reason) : ICommand;

/// <summary>Reactivación tras regularizar la mora (constitution §10.3).</summary>
public sealed record ReactivateSubscriptionsCommand(Guid CompanyId) : ICommand;

// ================================================================
// Consultas.
// ================================================================

public sealed record GetSubscriptionByIdQuery(Guid SubscriptionId) : IQuery<SubscriptionResponse?>;

public sealed record ListSubscriptionsQuery(Guid? CompanyId) : IQuery<IReadOnlyList<SubscriptionResponse>>;

public sealed record SubscriptionResponse(
    Guid Id,
    Guid CompanyId,
    Guid ProductId,
    string BillingCycle,
    DateTimeOffset StartDate,
    DateTimeOffset CurrentPeriodEnd,
    int UserQuotaLimit,
    IReadOnlyList<Guid> ContractedModuleIds,
    IReadOnlyList<string> ContractedCapabilityKeys,
    string Status,
    DateTimeOffset? GracePeriodEndsAt,
    DateTimeOffset? CancelledAt,
    DateTimeOffset CreatedAt);
