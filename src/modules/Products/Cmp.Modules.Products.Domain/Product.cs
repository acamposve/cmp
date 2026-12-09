using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Products.Domain;

/// <summary>
/// Agregado raíz Product del catálogo comercial global (Doc 06 §2.1). CMP administra
/// exclusivamente lo comercial: sin versiones técnicas, infraestructura ni matrices
/// de compatibilidad (Doc 06 §2.3, constitution §24.4). Cero campos monetarios
/// (constitution §2.2). Catálogo global: NO es multi-tenant (Doc 02 §3.3).
/// </summary>
public sealed class Product : AggregateRoot<ProductId>
{
    /// <summary>Código único en plataforma, inmutable (Doc 06 §2.1 invariante 2).</summary>
    public ProductCode Code { get; private set; } = null!;

    /// <summary>Nombre comercial visible en el catálogo.</summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>Descripción comercial opcional.</summary>
    public string Description { get; private set; } = string.Empty;

    /// <summary>El producto exige MFA por defecto para sus usuarios (constitution §6.2).</summary>
    public bool RequiresMfaByDefault { get; private set; }

    /// <summary>Estado comercial: Active | Deprecated | Retired (Doc 06 §3.1).</summary>
    public CommercialStatus Status { get; private set; }

    /// <summary>Creación de la entrada de catálogo (UTC estricto, constitution §23.5).</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    private Product(ProductId id) : base(id)
    {
    }

    /// <summary>
    /// Única vía de creación: registra el producto en estado Active (Doc 06 §3.1).
    /// </summary>
    public static Product Register(ProductCode code, string name, string? description, bool requiresMfaByDefault, DateTimeOffset occurredAtUtc)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("El nombre del producto es obligatorio.", nameof(name));
        }

        var product = new Product(ProductId.New())
        {
            Code = code,
            Name = name.Trim(),
            Description = description?.Trim() ?? string.Empty,
            RequiresMfaByDefault = requiresMfaByDefault,
            Status = CommercialStatus.Active,
            CreatedAt = occurredAtUtc,
        };

        product.AddDomainEvent(new ProductRegisteredDomainEvent(
            Guid.CreateVersion7(), occurredAtUtc, product.Id.Value, code.Value));

        return product;
    }

    /// <summary>Actualiza los datos comerciales visibles (nombre, descripción, MFA por defecto).
    /// El código es inmutable (Doc 06 §2.1). Un producto Retired no admite cambios (invariante 5).</summary>
    public void Update(string name, string? description, bool requiresMfaByDefault, DateTimeOffset occurredAtUtc)
    {
        EnsureNotRetired();
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("El nombre del producto es obligatorio.", nameof(name));
        }

        Name = name.Trim();
        Description = description?.Trim() ?? string.Empty;
        RequiresMfaByDefault = requiresMfaByDefault;
    }

    /// <summary>
    /// Deprecación comercial (Doc 06 §3.1 extendido): deja de ofrecerse para nuevas
    /// contrataciones sin retirar los derechos adquiridos. Motivo obligatorio y auditado.
    /// </summary>
    public void Deprecate(string reason, DateTimeOffset occurredAtUtc)
    {
        if (Status != CommercialStatus.Active)
        {
            throw new InvalidOperationException(
                $"Solo un producto Active puede deprecarse. Estado actual: {Status}.");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("El motivo de la deprecación es obligatorio (Doc 06 §3.2).", nameof(reason));
        }

        Status = CommercialStatus.Deprecated;
        AddDomainEvent(new ProductDeprecatedDomainEvent(
            Guid.CreateVersion7(), occurredAtUtc, Id.Value, reason.Trim()));
    }

    /// <summary>
    /// Retiro comercial irreversible (Doc 06 §3.2): bloquea nuevas contrataciones y
    /// renovaciones futuras; respeta los derechos adquiridos (las licencias pagadas
    /// permanecen Active hasta su coverage_end_at natural). Exige motivo y es auditado.
    /// No apaga infraestructura externa (constitution §24.4).
    /// </summary>
    public void RetireCommercially(string reason, DateTimeOffset occurredAtUtc)
    {
        if (Status == CommercialStatus.Retired)
        {
            // Irreversibilidad (Doc 06 §3.1): no existe transición de regreso a Active.
            throw new InvalidOperationException(
                "El producto ya fue retirado comercialmente; la transición es irreversible (Doc 06 §3.1).");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("El motivo del retiro comercial es obligatorio (Doc 06 §3.2).", nameof(reason));
        }

        Status = CommercialStatus.Retired;
        AddDomainEvent(new ProductRetiredDomainEvent(
            Guid.CreateVersion7(), occurredAtUtc, Id.Value, reason.Trim()));
    }

    /// <summary>Un producto Retired no admite nuevos módulos ni cambios de capacidades (Doc 06 §2.1 invariante 5).</summary>
    private void EnsureNotRetired()
    {
        if (Status == CommercialStatus.Retired)
        {
            throw new InvalidOperationException(
                "Un producto Retired no admite cambios de catálogo (Doc 06 §2.1 invariante 5).");
        }
    }
}
