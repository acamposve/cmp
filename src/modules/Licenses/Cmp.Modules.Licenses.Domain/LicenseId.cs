using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Licenses.Domain;

/// <summary>Identificador UUID v7 del agregado License (Doc 07 §2.2).</summary>
public sealed record LicenseId
{
    public Guid Value { get; }

    private LicenseId(Guid value) => Value = value;

    public static LicenseId New() => new(Guid.CreateVersion7());

    public static LicenseId From(Guid value) =>
        value == Guid.Empty
            ? throw new ArgumentException("El LicenseId no puede ser Guid.Empty.", nameof(value))
            : new LicenseId(value);

    public override string ToString() => Value.ToString();
}

/// <summary>Estado de la licencia (Doc 07 §2.2): sin trials gratuitos (constitution §8.2).</summary>
public enum LicenseStatus
{
    Active = 1,
    Suspended = 2,
    Revoked = 3,
    /// <summary>Corte por expiración: gracia de la suscripción vencida sin pago (Doc 07 §3.2 paso 3).</summary>
    Expired = 4,
}
