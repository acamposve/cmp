using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Integrations.Domain;

/// <summary>Identificador UUID v7 del agregado M2mCredential (Doc 09 §2.1, ADR-0009).</summary>
public sealed record CredentialId
{
    public Guid Value { get; }

    private CredentialId(Guid value) => Value = value;

    public static CredentialId New() => new(Guid.CreateVersion7());

    public static CredentialId From(Guid value) =>
        value == Guid.Empty
            ? throw new ArgumentException("El CredentialId no puede ser Guid.Empty.", nameof(value))
            : new CredentialId(value);

    public override string ToString() => Value.ToString();
}

/// <summary>Identificador UUID v7 de la entidad ProductCapabilityApproval (Doc 09 §2.2).</summary>
public sealed record ProductCapabilityApprovalId
{
    public Guid Value { get; }

    private ProductCapabilityApprovalId(Guid value) => Value = value;

    public static ProductCapabilityApprovalId New() => new(Guid.CreateVersion7());

    public static ProductCapabilityApprovalId From(Guid value) =>
        value == Guid.Empty
            ? throw new ArgumentException("El ProductCapabilityApprovalId no puede ser Guid.Empty.", nameof(value))
            : new ProductCapabilityApprovalId(value);

    public override string ToString() => Value.ToString();
}

/// <summary>
/// Estado de la credencial M2M (Doc 09 §2.1, §2.3): Active (vigente), Rotated
/// (reemplazada; el secreto anterior autentica solo hasta GraceRotationEndsAt),
/// Revoked (revocación administrativa irreversible, invalida ambos secretos) y
/// Expired (vencida por expires_at o por fin de la ventana de gracia).
/// </summary>
public enum M2mCredentialStatus
{
    Active = 1,
    Rotated = 2,
    Revoked = 3,
    Expired = 4,
}
