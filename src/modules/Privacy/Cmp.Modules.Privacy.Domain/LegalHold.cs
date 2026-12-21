using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Privacy.Domain;

/// <summary>Identificador fuerte de bloqueo legal (UUID v7, Doc 13 §4.2).</summary>
public sealed record LegalHoldId
{
    public Guid Value { get; }

    private LegalHoldId(Guid value)
    {
        Value = value;
    }

    public static LegalHoldId From(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("El identificador de bloqueo legal no puede ser vacío.", nameof(value));
        }

        return new LegalHoldId(value);
    }

    public override string ToString() => Value.ToString();
}

/// <summary>Origen del bloqueo legal (Doc 13 §4.2, constitution §16.2 y §25.5).</summary>
public enum LegalHoldType
{
    /// <summary>Usuario único representante de una empresa (Doc 03): la solicitud
    /// queda pendiente hasta que la empresa designe otro representante o se disuelva.</summary>
    SoleRepresentative,

    /// <summary>Evidencias de incidentes de seguridad en curso (Doc 14, Doc 12).</summary>
    SecurityIncidentEvidence,

    /// <summary>Obligaciones de facturación con conservación legal (Docs 07 y 08).</summary>
    BillingRetention,

    /// <summary>Litigio o requerimiento de autoridad (registro de bloqueos legales).</summary>
    LitigationAuthority,
}

/// <summary>Estado del bloqueo legal: vigente o levantado (Doc 13 §4.2).</summary>
public enum LegalHoldStatus
{
    Active,

    Released,
}

/// <summary>
/// Bloqueo legal sobre los datos de un titular (Doc 13 §4.2): suspende la ejecución
/// del Crypto-Shredding hasta su liberación o vencimiento. El motivo se registra
/// SIN PII (constitution §14); la liberación es una operación nueva, jamás un borrado
/// (la evidencia histórica de la retención se conserva, constitution §16.2).
/// </summary>
public sealed class LegalHold : AggregateRoot<LegalHoldId>
{
    /// <summary>Titular cuyos datos quedan bloqueados (UUID v7, sin PII).</summary>
    public Guid UserId { get; private set; }

    /// <summary>Empresa vinculada al bloqueo; null para bloqueos de plataforma (RLS dual, Doc 13 §2.2 regla 3).</summary>
    public Guid? CompanyId { get; private set; }

    public LegalHoldType HoldType { get; private set; }

    /// <summary>Motivo del bloqueo sin PII (constitution §14, Doc 11 §3.1).</summary>
    public string Reason { get; private set; } = null!;

    public DateTimeOffset CreatedAtUtc { get; private set; }

    /// <summary>Vencimiento del bloqueo (p. ej. plazo fiscal); null = indefinido.</summary>
    public DateTimeOffset? ExpiresAtUtc { get; private set; }

    public LegalHoldStatus Status { get; private set; }

    public DateTimeOffset? ReleasedAtUtc { get; private set; }

    public Guid? ReleasedByUserId { get; private set; }

    private LegalHold(LegalHoldId id) : base(id)
    {
    }

    /// <summary>Coloca un bloqueo legal vigente (Doc 13 §4.2: registro de bloqueos).</summary>
    public static LegalHold Place(
        Guid userId,
        Guid? companyId,
        LegalHoldType holdType,
        string reason,
        DateTimeOffset createdAtUtc,
        DateTimeOffset? expiresAtUtc = null)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("El titular del bloqueo legal es obligatorio.", nameof(userId));
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("El motivo del bloqueo legal es obligatorio (sin PII).", nameof(reason));
        }

        if (expiresAtUtc is { } expiry && expiry <= createdAtUtc)
        {
            throw new ArgumentException("El vencimiento del bloqueo debe ser posterior a su colocación.", nameof(expiresAtUtc));
        }

        return new LegalHold(LegalHoldId.From(Guid.CreateVersion7()))
        {
            UserId = userId,
            CompanyId = companyId,
            HoldType = holdType,
            Reason = reason.Trim(),
            CreatedAtUtc = createdAtUtc,
            ExpiresAtUtc = expiresAtUtc,
            Status = LegalHoldStatus.Active,
        };
    }

    /// <summary>
    /// Indica si el bloqueo está vigente a una fecha dada: Active y sin vencer
    /// (Doc 13 §4.2: la ejecución se suspende hasta la liberación o el vencimiento).
    /// </summary>
    public bool IsActiveAsOf(DateTimeOffset nowUtc) =>
        Status == LegalHoldStatus.Active
        && (ExpiresAtUtc is null || ExpiresAtUtc > nowUtc);

    /// <summary>
    /// Libera el bloqueo (Doc 13 §4.2): la fila se conserva como evidencia de la
    /// retención (constitution §16.2); solo cambia el estado. Idempotente si ya
    /// está liberada en la misma operación de persistencia.
    /// </summary>
    public void Release(Guid releasedByUserId, DateTimeOffset occurredAtUtc)
    {
        if (Status == LegalHoldStatus.Released)
        {
            throw new InvalidOperationException(
                $"El bloqueo legal {Id.Value} ya fue liberado.");
        }

        if (releasedByUserId == Guid.Empty)
        {
            throw new ArgumentException("El actor que libera el bloqueo es obligatorio.", nameof(releasedByUserId));
        }

        Status = LegalHoldStatus.Released;
        ReleasedAtUtc = occurredAtUtc;
        ReleasedByUserId = releasedByUserId;
    }
}
