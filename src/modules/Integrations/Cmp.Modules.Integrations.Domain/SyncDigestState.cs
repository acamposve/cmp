using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Integrations.Domain;

/// <summary>Identificador UUID v7 de la fotografía de estado del Sync Digest.</summary>
public sealed record SyncDigestStateId
{
    public Guid Value { get; }

    private SyncDigestStateId(Guid value) => Value = value;

    public static SyncDigestStateId New() => new(Guid.CreateVersion7());

    public static SyncDigestStateId From(Guid value) =>
        value == Guid.Empty
            ? throw new ArgumentException("El SyncDigestStateId no puede ser Guid.Empty.", nameof(value))
            : new SyncDigestStateId(value);

    public override string ToString() => Value.ToString();
}

/// <summary>
/// Estado persistido del digest por (empresa, producto) (Doc 09 §5.3): epochs
/// monótonos y huellas del último estado observado. Permite detectar transiciones
/// sin depender de hooks en cada módulo y conservar stateEpoch entre reinicios.
/// Es una tabla técnica de Integrations, aislada por company_id y sin PII.
/// </summary>
public sealed class SyncDigestState : AggregateRoot<SyncDigestStateId>, ITenantEntity
{
    public Guid CompanyId { get; private set; }
    public Guid ProductId { get; private set; }

    /// <summary>Contador monótono de cambios de estado autoritativo de la empresa para el producto.</summary>
    public long StateEpoch { get; private set; }

    /// <summary>Contador monótono de cambios en permisos/roles.</summary>
    public long PermissionsEpoch { get; private set; }

    public string StateFingerprint { get; private set; } = string.Empty;
    public string PermissionsFingerprint { get; private set; } = string.Empty;
    public string LastDigest { get; private set; } = string.Empty;
    public DateTimeOffset ComputedAtUtc { get; private set; }
    public DateTimeOffset UpdatedAtUtc { get; private set; }

    /// <summary>Implementación de ITenantEntity (Doc 01 §5.1).</summary>
    Guid ITenantEntity.CompanyId
    {
        get => CompanyId;
        set => CompanyId = value;
    }

    private SyncDigestState(SyncDigestStateId id) : base(id)
    {
    }

    /// <summary>Primera observación del estado de la empresa para el producto.</summary>
    public static SyncDigestState Create(
        Guid companyId,
        Guid productId,
        long stateEpoch,
        long permissionsEpoch,
        string stateFingerprint,
        string permissionsFingerprint,
        string lastDigest,
        DateTimeOffset nowUtc)
    {
        Validate(companyId, productId, stateEpoch, permissionsEpoch, stateFingerprint, permissionsFingerprint, lastDigest);

        return new SyncDigestState(SyncDigestStateId.New())
        {
            CompanyId = companyId,
            ProductId = productId,
            StateEpoch = stateEpoch,
            PermissionsEpoch = permissionsEpoch,
            StateFingerprint = stateFingerprint,
            PermissionsFingerprint = permissionsFingerprint,
            LastDigest = lastDigest,
            ComputedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
        };
    }

    /// <summary>Avanza la fotografía observada tras detectar un cambio (o inicializa épocas).</summary>
    public void Advance(
        long stateEpoch,
        long permissionsEpoch,
        string stateFingerprint,
        string permissionsFingerprint,
        string lastDigest,
        DateTimeOffset nowUtc)
    {
        Validate(CompanyId, ProductId, stateEpoch, permissionsEpoch, stateFingerprint, permissionsFingerprint, lastDigest);

        StateEpoch = stateEpoch;
        PermissionsEpoch = permissionsEpoch;
        StateFingerprint = stateFingerprint;
        PermissionsFingerprint = permissionsFingerprint;
        LastDigest = lastDigest;
        ComputedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
    }

    private static void Validate(
        Guid companyId,
        Guid productId,
        long stateEpoch,
        long permissionsEpoch,
        string stateFingerprint,
        string permissionsFingerprint,
        string lastDigest)
    {
        if (companyId == Guid.Empty)
        {
            throw new ArgumentException("La empresa es obligatoria.", nameof(companyId));
        }

        if (productId == Guid.Empty)
        {
            throw new ArgumentException("El producto es obligatorio.", nameof(productId));
        }

        if (stateEpoch < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(stateEpoch), "stateEpoch debe ser >= 1.");
        }

        if (permissionsEpoch < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(permissionsEpoch), "permissionsEpoch debe ser >= 1.");
        }

        if (string.IsNullOrWhiteSpace(stateFingerprint))
        {
            throw new ArgumentException("La huella de estado es obligatoria.", nameof(stateFingerprint));
        }

        if (string.IsNullOrWhiteSpace(permissionsFingerprint))
        {
            throw new ArgumentException("La huella de permisos es obligatoria.", nameof(permissionsFingerprint));
        }

        if (string.IsNullOrWhiteSpace(lastDigest))
        {
            throw new ArgumentException("El último digest es obligatorio.", nameof(lastDigest));
        }
    }
}
