namespace Cmp.Modules.Audit.Domain;

/// <summary>
/// Categorías de auditoría (Doc 11 §2.1, constitution §14). Determinan la política
/// de retención (Doc 11 §6.2) y la criticidad de la escritura síncrona.
/// </summary>
public enum AuditCategory
{
    Identity,        // Identidad (Doc 04)
    Users,           // Usuarios (Doc 04)
    Authorization,   // Autorización (Doc 05)
    Commercial,      // Comercial (empresas, productos, suscripciones)
    Billing,         // Facturación (Docs 07 y 08)
    Licenses,        // Licencias (Doc 07)
    Security,        // Seguridad (Doc 14)
    System           // Sistema (operación, configuración)
}

/// <summary>Tipo de actor: usuario humano (referenciado por UserId UUID v7, nunca PII),
/// proceso M2M o proceso del sistema (Doc 11 §2.1).</summary>
public enum AuditActorType
{
    User,     // Principal de Identidad Global (UserId UUID v7)
    Process,  // Cliente M2M / job del Worker
    System    // Sistema (arranque, migraciones, verificación)
}
