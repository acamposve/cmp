using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Subscriptions.Domain;

/// <summary>Identificador UUID v7 del agregado Subscription (Doc 07 §2.1).</summary>
public sealed record SubscriptionId
{
    public Guid Value { get; }

    private SubscriptionId(Guid value) => Value = value;

    public static SubscriptionId New() => new(Guid.CreateVersion7());

    public static SubscriptionId From(Guid value) =>
        value == Guid.Empty
            ? throw new ArgumentException("El SubscriptionId no puede ser Guid.Empty.", nameof(value))
            : new SubscriptionId(value);

    public override string ToString() => Value.ToString();
}

/// <summary>Ciclo de facturación de la suscripción (Doc 07 §2.1).</summary>
public enum BillingCycle
{
    Monthly = 1,
    Annual = 2,
}

/// <summary>
/// Estado comercial de la suscripción (Doc 07 §2.1). El período de gracia NO es una
/// suspensión: es una ventana temporal con <see cref="GracePeriodEndsAt"/> fijado;
/// la suspensión ocurre únicamente por mora confirmada o cancelación explícita
/// (invariante crítico, Doc 07 §2.2).
/// </summary>
public enum SubscriptionStatus
{
    Active = 1,
    GracePeriod = 2,
    Suspended = 3,
    Cancelled = 4,
    /// <summary>Corte por expiración: gracia vencida sin pago (Doc 07 §3.2 paso 3).</summary>
    Expired = 5,
}
