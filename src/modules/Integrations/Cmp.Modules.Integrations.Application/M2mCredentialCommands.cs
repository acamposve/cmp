namespace Cmp.Modules.Integrations.Application;

/// <summary>Comando de creación de credencial M2M (Doc 09 §6.5, CMP Admin Full).</summary>
public sealed record CreateM2mCredentialCommand(
    Guid ProductId,
    DateTimeOffset? ExpiresAt,
    Guid PerformedByUserId);

/// <summary>Comando de rotación sin downtime (Doc 09 §3.3). graceHours opcional (por defecto 72).</summary>
public sealed record RotateM2mCredentialCommand(Guid CredentialId, int? GraceHours, Guid PerformedByUserId);

/// <summary>Comando de revocación inmediata (Doc 09 §3.3 regla 3). Motivo obligatorio.</summary>
public sealed record RevokeM2mCredentialCommand(Guid CredentialId, string Reason, Guid PerformedByUserId);

/// <summary>Comando de aprobación de capacidad para un producto (techo M2M, Doc 09 §2.2).</summary>
public sealed record ApproveProductCapabilityCommand(
    Guid ProductId, string CapabilityKey, Guid ApprovedByUserId);

/// <summary>Resultado de creación/rotación: única visualización del secreto (Doc 09 §3.1).</summary>
public sealed record M2mCredentialSecretReveal(
    Guid Id,
    Guid ProductId,
    string ClientId,
    string Secret,
    string VerificationHash,
    DateTimeOffset? GraceRotationEndsAt);

/// <summary>Metadatos de credencial para listado (jamás material derivado del secreto).</summary>
/// <remarks>El DTO canónico vive en Cmp.Modules.Integrations.PublicApi (Doc 01 §4.2).</remarks>
