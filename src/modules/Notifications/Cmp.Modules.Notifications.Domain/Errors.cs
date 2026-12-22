namespace Cmp.Modules.Notifications.Domain;

/// <summary>Textos de error canónicos del módulo Notifications (Doc 15 §5-6).</summary>
public static class Errors
{
    /// <summary>Intento de configurar una preferencia sobre un tipo transaccional (Sección 15.1).</summary>
    public const string OnlyOperationalConfigurable = "Notifications.OnlyOperationalConfigurable";

    /// <summary>Tipo de notificación desconocido.</summary>
    public const string UnknownNotificationType = "Notifications.UnknownType";

    /// <summary>Canal no válido para el tipo.</summary>
    public const string InvalidChannel = "Notifications.InvalidChannel";

    /// <summary>El payload contiene PII o secretos (fail-closed, constitution §14/§17.1).</summary>
    public const string PayloadRejected = "Notifications.PayloadRejected";
}
