using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Products.PublicApi;
using Cmp.Modules.Subscriptions.Domain;

namespace Cmp.Modules.Subscriptions.Application;

/// <summary>
/// Actor de sistema determinista para operaciones sin usuario humano (Doc 11 §3.1:
/// el actor se referencia por UUID v7; Guid.Empty es rechazado por AuditEntry).
/// </summary>
internal static class SubscriptionsSystemActor
{
    public static readonly Guid Id = new("00000000-0000-0000-0000-000000000002");
}

/// <summary>
/// Contratación directa de suscripción (CMP Admin, constitution §8.1): valida el
/// producto activo en catálogo (Doc 06), la unicidad de la suscripción activa por
/// (empresa, producto) y que todas las capacidades contratadas estén Approved
/// (Doc 06 §4.3.1). Audita el alta.
/// </summary>
public sealed class RegisterSubscriptionCommandHandler(
    ISubscriptionRepository repository,
    IProductsApi productsApi,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<RegisterSubscriptionCommand, Guid>
{
    public async Task<Result<Guid>> Handle(RegisterSubscriptionCommand command, CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<BillingCycle>(command.BillingCycle, ignoreCase: true, out var cycle))
        {
            return Result.Failure<Guid>(Error.Validation(
                "Subscriptions.Cycle.Invalid", "El ciclo debe ser Monthly o Annual (constitution §8.1)."));
        }

        var product = await productsApi.GetProductByIdAsync(command.ProductId, cancellationToken);
        if (product is null)
        {
            return Result.Failure<Guid>(Error.NotFound("Subscriptions.ProductNotFound", "Producto no encontrado."));
        }

        if (product.Status != "Active")
        {
            return Result.Failure<Guid>(Error.Conflict(
                "Subscriptions.ProductRetired",
                "Un producto Deprecated/Retired no admite nuevas contrataciones (Doc 06 §3.2)."));
        }

        if (await repository.ExistsActiveByCompanyAndProductAsync(command.CompanyId, command.ProductId, cancellationToken))
        {
            return Result.Failure<Guid>(Error.Conflict(
                "Subscriptions.Duplicate",
                "Ya existe una suscripción activa para la empresa y producto (Doc 07 §2.1)."));
        }

        // Invariante crítico (Doc 06 §4.3.1): toda capacidad contratada debe estar
        // Approved; PendingApproval/Rejected jamás es contratable.
        foreach (var capabilityKey in command.ContractedCapabilityKeys)
        {
            if (!await productsApi.IsCapabilityApprovedAsync(capabilityKey, cancellationToken))
            {
                return Result.Failure<Guid>(Error.Validation(
                    "Subscriptions.Capability.NotApproved",
                    $"La capacidad '{capabilityKey}' no está aprobada por CMP Admin (Doc 06 §4.3.1)."));
            }
        }

        var now = clock.UtcNow;
        var periodEnd = cycle == BillingCycle.Annual
            ? now.AddYears(1)
            : now.AddMonths(1);

        var subscription = Subscription.Register(
            command.CompanyId, command.ProductId, cycle, now, periodEnd,
            command.UserQuotaLimit, command.ContractedModuleIds, command.ContractedCapabilityKeys, now);

        await repository.AddAsync(subscription, cancellationToken);
        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Commercial,
            AuditEventActorType.User,
            SubscriptionsSystemActor.Id,
            command.CompanyId,
            "subscriptions.register",
            "Subscription",
            subscription.Id.Value,
            null,
            JsonSerializer.SerializeToDocument(new
            {
                productId = command.ProductId,
                billingCycle = command.BillingCycle,
                userQuotaLimit = command.UserQuotaLimit,
            }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), cancellationToken);

        return Result.Success(subscription.Id.Value);
        // La persistencia la realiza IUnitOfWork (Doc 10 §4.1).
    }
}

/// <summary>Actualiza el alcance contratado validando capacidades Approved (Doc 06 §4.3.1).</summary>
public sealed class UpdateSubscriptionScopeCommandHandler(
    ISubscriptionRepository repository,
    IProductsApi productsApi,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<UpdateSubscriptionScopeCommand>
{
    public async Task<Result> Handle(UpdateSubscriptionScopeCommand command, CancellationToken cancellationToken)
    {
        var subscription = await repository.GetByIdAsync(SubscriptionId.From(command.SubscriptionId), cancellationToken);
        if (subscription is null)
        {
            return Result.Failure(Error.NotFound("Subscriptions.NotFound", "Suscripción no encontrada."));
        }

        // Rechazo de capacidades no aprobadas (Doc 06 §4.3.1, criterio de la tarea).
        foreach (var capabilityKey in command.ContractedCapabilityKeys)
        {
            if (!await productsApi.IsCapabilityApprovedAsync(capabilityKey, cancellationToken))
            {
                return Result.Failure(Error.Validation(
                    "Subscriptions.Capability.NotApproved",
                    $"La capacidad '{capabilityKey}' no está aprobada por CMP Admin (Doc 06 §4.3.1)."));
            }
        }

        try
        {
            subscription.UpdateContractedScope(
                command.UserQuotaLimit, command.ContractedModuleIds, command.ContractedCapabilityKeys, clock.UtcNow);
        }
        catch (ArgumentException ex)
        {
            return Result.Failure(Error.Validation("Subscriptions.Scope.Invalid", ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(Error.Conflict("Subscriptions.InvalidStatus", ex.Message));
        }

        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Commercial,
            AuditEventActorType.User,
            SubscriptionsSystemActor.Id,
            subscription.CompanyId,
            "subscriptions.update_scope",
            "Subscription",
            subscription.Id.Value,
            null,
            JsonSerializer.SerializeToDocument(new
            {
                userQuotaLimit = command.UserQuotaLimit,
                moduleCount = command.ContractedModuleIds.Count,
                capabilityCount = command.ContractedCapabilityKeys.Count,
            }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), cancellationToken);

        return Result.Success();
    }
}

/// <summary>Renovación de período pagado (constitution §8.3). Auditada.</summary>
public sealed class RenewSubscriptionCommandHandler(
    ISubscriptionRepository repository,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<RenewSubscriptionCommand>
{
    public async Task<Result> Handle(RenewSubscriptionCommand command, CancellationToken cancellationToken)
    {
        var subscription = await repository.GetByIdAsync(SubscriptionId.From(command.SubscriptionId), cancellationToken);
        if (subscription is null)
        {
            return Result.Failure(Error.NotFound("Subscriptions.NotFound", "Suscripción no encontrada."));
        }

        try
        {
            subscription.RenewPeriod(command.NewPeriodEnd, clock.UtcNow);
        }
        catch (ArgumentException ex)
        {
            return Result.Failure(Error.Validation("Subscriptions.Renewal.Invalid", ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(Error.Conflict("Subscriptions.InvalidStatus", ex.Message));
        }

        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Commercial,
            AuditEventActorType.User,
            SubscriptionsSystemActor.Id,
            subscription.CompanyId,
            "subscriptions.renew",
            "Subscription",
            subscription.Id.Value,
            null,
            JsonSerializer.SerializeToDocument(new { newPeriodEnd = command.NewPeriodEnd }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), cancellationToken);

        return Result.Success();
    }
}

/// <summary>Cancelación explícita (exclusiva de CMP Admin, constitution §8.4). Auditada.</summary>
public sealed class CancelSubscriptionCommandHandler(
    ISubscriptionRepository repository,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<CancelSubscriptionCommand>
{
    public async Task<Result> Handle(CancelSubscriptionCommand command, CancellationToken cancellationToken)
    {
        var subscription = await repository.GetByIdAsync(SubscriptionId.From(command.SubscriptionId), cancellationToken);
        if (subscription is null)
        {
            return Result.Failure(Error.NotFound("Subscriptions.NotFound", "Suscripción no encontrada."));
        }

        try
        {
            subscription.Cancel(command.Reason, clock.UtcNow);
        }
        catch (ArgumentException ex)
        {
            return Result.Failure(Error.Validation("Subscriptions.Reason.Required", ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(Error.Conflict("Subscriptions.InvalidStatus", ex.Message));
        }

        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Commercial,
            AuditEventActorType.User,
            SubscriptionsSystemActor.Id,
            subscription.CompanyId,
            "subscriptions.cancel",
            "Subscription",
            subscription.Id.Value,
            JsonSerializer.SerializeToDocument(new { status = subscription.Status.ToString() }),
            JsonSerializer.SerializeToDocument(new { status = "Cancelled", reason = command.Reason }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), cancellationToken);

        return Result.Success();
    }
}

/// <summary>Suspensión por mora confirmada (constitution §10.2). Auditada.</summary>
public sealed class SuspendSubscriptionForDelinquencyCommandHandler(
    ISubscriptionRepository repository,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<SuspendSubscriptionForDelinquencyCommand>
{
    public async Task<Result> Handle(SuspendSubscriptionForDelinquencyCommand command, CancellationToken cancellationToken)
    {
        var active = await repository.ListByCompanyAsync(command.CompanyId, cancellationToken);
        var targets = active.Where(s => s.Status is SubscriptionStatus.Active or SubscriptionStatus.GracePeriod).ToList();

        if (targets.Count == 0)
        {
            return Result.Failure(Error.NotFound(
                "Subscriptions.NoneActive", "No hay suscripciones activas que suspender para la empresa."));
        }

        foreach (var subscription in targets)
        {
            try
            {
                subscription.SuspendForDelinquency(command.Reason, clock.UtcNow);
            }
            catch (InvalidOperationException ex)
            {
                return Result.Failure(Error.Conflict("Subscriptions.InvalidStatus", ex.Message));
            }
        }

        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Commercial,
            AuditEventActorType.System,
            SubscriptionsSystemActor.Id,
            command.CompanyId,
            "subscriptions.suspend_delinquency",
            "Subscription",
            targets[0].Id.Value,
            null,
            JsonSerializer.SerializeToDocument(new { affected = targets.Count, reason = command.Reason }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), cancellationToken);

        return Result.Success();
    }
}

/// <summary>Reactivación tras regularizar la mora (constitution §10.3). Auditada.</summary>
public sealed class ReactivateSubscriptionsCommandHandler(
    ISubscriptionRepository repository,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<ReactivateSubscriptionsCommand>
{
    public async Task<Result> Handle(ReactivateSubscriptionsCommand command, CancellationToken cancellationToken)
    {
        var suspended = await repository.ListSuspendedByCompanyAsync(command.CompanyId, cancellationToken);
        if (suspended.Count == 0)
        {
            return Result.Failure(Error.NotFound(
                "Subscriptions.NoneSuspended", "No hay suscripciones suspendidas para la empresa."));
        }

        foreach (var subscription in suspended)
        {
            try
            {
                subscription.ReactivateFromDelinquency(clock.UtcNow);
            }
            catch (InvalidOperationException ex)
            {
                return Result.Failure(Error.Conflict("Subscriptions.InvalidStatus", ex.Message));
            }
        }

        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Commercial,
            AuditEventActorType.System,
            SubscriptionsSystemActor.Id,
            command.CompanyId,
            "subscriptions.reactivate",
            "Subscription",
            suspended[0].Id.Value,
            null,
            JsonSerializer.SerializeToDocument(new { reactivated = suspended.Count }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), cancellationToken);

        return Result.Success();
    }
}
