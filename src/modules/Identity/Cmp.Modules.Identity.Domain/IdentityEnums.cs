namespace Cmp.Modules.Identity.Domain;

/// <summary>Estado del Principal Global (Doc 04 §2.1). La baja es siempre lógica.</summary>
public enum UserStatus
{
    /// <summary>Cuenta activa y habilitada para autenticar.</summary>
    Active = 1,

    /// <summary>Cuenta desactivada (lógica); puede incluir Crypto-Shredding ejecutado.</summary>
    Deactivated = 2
}

/// <summary>Estado de inscripción MFA del usuario (Doc 04 §2.1, §3.1).</summary>
public enum MfaEnrollmentState
{
    /// <summary>Sin factores enrolados.</summary>
    None = 0,

    /// <summary>Al menos un factor enrolado, sin completar la inscripción exigida.</summary>
    Partial = 1,

    /// <summary>Inscripción MFA completa (TOTP o WebAuthn enrolado y verificado).</summary>
    Complete = 2
}

/// <summary>Tipo de factor MFA (Doc 04 §2.3, §6.4).</summary>
public enum MfaFactorType
{
    /// <summary>TOTP (aplicación autenticadora). Exigible a CMP Admin.</summary>
    Totp = 1,

    /// <summary>WebAuthn / llave de plataforma. Exigible a CMP Admin.</summary>
    WebAuthn = 2,

    /// <summary>Código por email; solo empresas cliente con política habilitada (Doc 04 §6.4).</summary>
    EmailCode = 3
}

/// <summary>Estado de la membresía de un usuario en una empresa (Doc 04 §2.1).</summary>
public enum MembershipStatus
{
    /// <summary>Membresía vigente: permite emitir Access Token contextual.</summary>
    Active = 1,

    /// <summary>Suspendida temporalmente (mora, incidente, decisión administrativa).</summary>
    Suspended = 2,

    /// <summary>Revocada definitivamente (baja del usuario o de la empresa).</summary>
    Revoked = 3
}

/// <summary>Estado del ciclo de vida de una invitación (Doc 04 §5.1).</summary>
public enum InvitationStatus
{
    /// <summary>Pendiente de aceptación; única invitación permitida por email y empresa.</summary>
    Pending = 1,

    /// <summary>Aceptada: creó (o reutilizó) el GlobalUser y la CompanyMembership.</summary>
    Accepted = 2,

    /// <summary>Expirada: marcada por el Worker al superar ExpiresAt (Doc 04 §5.1).</summary>
    Expired = 3,

    /// <summary>Cancelada por el Company Administrator; no es utilizable.</summary>
    Cancelled = 4
}
