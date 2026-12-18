using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Integrations.Domain;

/// <summary>
/// Entidad ProductCapabilityApproval (Doc 09 §2.2): registro de la aprobación de
/// una capacidad para un producto satélite. Constituye el TECHO de alcance M2M:
/// una credencial nunca puede invocar una capacidad que no esté aprobada para su
/// producto (Doc 09 §4.3.1). La aprobación es exclusiva de CMP Admin Full.
/// </summary>
public sealed class ProductCapabilityApproval : Entity<ProductCapabilityApprovalId>
{
    /// <summary>Producto dueño de la capacidad (referencia lógica, Doc 02 R8).</summary>
    public Guid ProductId { get; private set; }

    /// <summary>Clave canónica <c>&lt;product_code&gt;.&lt;module_code&gt;.&lt;action&gt;</c> (Doc 06 §4).</summary>
    public string CapabilityKey { get; private set; } = string.Empty;

    /// <summary>CMP Admin Full que aprobó (Doc 06 §4).</summary>
    public Guid ApprovedByUserId { get; private set; }

    public DateTimeOffset ApprovedAt { get; private set; }

    public DateTimeOffset? RevokedAt { get; private set; }

    private ProductCapabilityApproval(ProductCapabilityApprovalId id) : base(id)
    {
    }

    /// <summary>Registra la aprobación de una capacidad para el producto.</summary>
    public static ProductCapabilityApproval Create(
        Guid productId,
        string capabilityKey,
        Guid approvedByUserId,
        DateTimeOffset approvedAtUtc)
    {
        if (productId == Guid.Empty)
        {
            throw new ArgumentException("El producto es obligatorio (Doc 02 R8).", nameof(productId));
        }

        if (string.IsNullOrWhiteSpace(capabilityKey))
        {
            throw new ArgumentException("La clave de capacidad es obligatoria.", nameof(capabilityKey));
        }

        if (approvedByUserId == Guid.Empty)
        {
            throw new ArgumentException("El CMP Admin que aprueba es obligatorio.", nameof(approvedByUserId));
        }

        return new ProductCapabilityApproval(ProductCapabilityApprovalId.New())
        {
            ProductId = productId,
            CapabilityKey = capabilityKey.Trim(),
            ApprovedByUserId = approvedByUserId,
            ApprovedAt = approvedAtUtc,
        };
    }

    /// <summary>Revoca la aprobación (CMP Admin Full): el enforcement la deniega en la siguiente request (U9).</summary>
    public void Revoke(DateTimeOffset revokedAtUtc)
    {
        if (RevokedAt is not null)
        {
            throw new InvalidOperationException("La aprobación ya está revocada (Doc 09 §2.2).");
        }

        RevokedAt = revokedAtUtc;
    }

    /// <summary>Aprobada y no revocada (Doc 09 §2.2).</summary>
    public bool IsActive(DateTimeOffset now) => RevokedAt is null && ApprovedAt <= now;
}
