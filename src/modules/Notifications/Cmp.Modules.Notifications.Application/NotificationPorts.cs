namespace Cmp.Modules.Notifications.Application;

/// <summary>
/// Puerto de resolución de destinatarios (Doc 15 §5.1 regla 1): para notificaciones
/// a nivel de empresa, el motor resuelve y envía a TODOS los Company Administrators
/// activos de la CompanyId. La implementación vive en el host (composición
/// Identity + Authorization); el módulo solo conoce este puerto (Doc 01 §4.5).
/// </summary>
public interface ICompanyAdministratorResolver
{
    /// <summary>Identificadores (UUID v7) de todos los Company Administrators activos
    /// de la empresa. Jamás expone correos: el canal de correo los resuelve el
    /// proveedor de entrega en el momento del envío.</summary>
    Task<IReadOnlyList<Guid>> GetActiveAdministratorUserIdsAsync(Guid companyId, CancellationToken ct = default);
}

/// <summary>
/// Puerto de entrega por correo (Doc 15 §5.1): el contenido se genera en el momento
/// del envío. La implementación por defecto registra la entrega en el log
/// estructurado (sin PII); el proveedor SMTP real se enchufa en despliegue.
/// </summary>
public interface IEmailDeliveryPort
{
    /// <summary>Entrega el correo al destinatario (referenciado por UUID v7).</summary>
    Task DeliverAsync(Guid recipientUserId, string subject, string body, CancellationToken ct = default);
}
