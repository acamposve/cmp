using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Notifications.Domain;

/// <summary>
/// Preferencia de notificación operativa de un CMP Admin (Doc 15 §5.1): configurable
/// por tipo y canal. INVARIANTE (Sección 15.1 regla 1-2): las preferencias aplican
/// EXCLUSIVAMENTE a notificaciones operativas; jamás a las transaccionales críticas
/// de los Company Administrators, que son obligatorias y no desactivables.
/// </summary>
public sealed class NotificationPreference : Entity<NotificationPreferenceId>
{
    /// <summary>Usuario CMP Admin propietario de la preferencia.</summary>
    public Guid AdminUserId { get; private set; }

    public string NotificationType { get; private set; } = string.Empty;

    public NotificationChannel Channel { get; private set; }

    public bool Enabled { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Constructor sin parámetros para materialización de EF Core.</summary>
    private NotificationPreference() : base(default!) { }

    private NotificationPreference(NotificationPreferenceId id) : base(id) { }

    public static NotificationPreference Create(
        Guid adminUserId, string notificationType, NotificationChannel channel, bool enabled, DateTimeOffset occurredAtUtc)
    {
        if (adminUserId == Guid.Empty)
        {
            throw new ArgumentException("El usuario CMP Admin es obligatorio.", nameof(adminUserId));
        }

        // Solo tipos operativos son configurables (Doc 15 §5.1 regla 2).
        if (!NotificationTypes.IsOperational(notificationType))
        {
            throw new InvalidOperationException(Errors.OnlyOperationalConfigurable);
        }

        return new NotificationPreference(NotificationPreferenceId.New())
        {
            AdminUserId = adminUserId,
            NotificationType = notificationType,
            Channel = channel,
            Enabled = enabled,
            UpdatedAt = occurredAtUtc,
        };
    }

    /// <summary>Actualiza el estado de la preferencia (solo tipos operativos).</summary>
    public void SetEnabled(bool enabled, DateTimeOffset occurredAtUtc)
    {
        // Defensa en profundidad: el agregado jamás acepta mutarse si el tipo no es
        // operativo (la validación de categoría vive en el servicio de aplicación).
        if (!NotificationTypes.IsOperational(NotificationType))
        {
            throw new InvalidOperationException(Errors.OnlyOperationalConfigurable);
        }

        Enabled = enabled;
        UpdatedAt = occurredAtUtc;
    }
}

/// <summary>Identificador fuerte de preferencia (UUID v7).</summary>
public sealed record NotificationPreferenceId
{
    public Guid Value { get; }

    private NotificationPreferenceId(Guid value)
    {
        Value = value;
    }

    public static NotificationPreferenceId From(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("El identificador de preferencia no puede ser vacío.", nameof(value));
        }

        return new NotificationPreferenceId(value);
    }

    public static NotificationPreferenceId New() => From(Guid.CreateVersion7());

    public override string ToString() => Value.ToString();
}
