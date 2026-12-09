using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Modules.Domain;

/// <summary>
/// Agregado raíz ProductModule del catálogo de módulos (Doc 06 §2.2). Pertenece a un
/// Product mediante referencia lógica por UUID v7 (Doc 02 R8): sin FK física cruzada
/// entre esquemas; la coherencia referencial se valida en la aplicación vía IProductsApi.
/// Cero campos monetarios (constitution §2.2). Catálogo global: NO es multi-tenant.
/// </summary>
public sealed class ProductModule : AggregateRoot<ModuleId>
{
    /// <summary>Producto dueño del módulo (referencia lógica por UUID v7, Doc 06 §2.2 regla R8).</summary>
    public Guid ProductId { get; private set; }

    /// <summary>Código único dentro del producto, inmutable (Doc 06 §2.1 invariante 2).</summary>
    public ModuleCode Code { get; private set; } = null!;

    /// <summary>Nombre comercial visible en el catálogo.</summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>Descripción comercial opcional.</summary>
    public string Description { get; private set; } = string.Empty;

    /// <summary>
    /// Módulo base incluido sin activación separada (Doc 06 §2.2): todo producto
    /// contratado incluye su módulo core sin suscripción separada.
    /// </summary>
    public bool IsCore { get; private set; }

    /// <summary>Estado comercial: Active | Deprecated | Retired (Doc 06 §3.1).</summary>
    public CommercialStatus Status { get; private set; }

    /// <summary>Creación de la entrada de catálogo (UTC estricto, constitution §23.5).</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    private ProductModule(ModuleId id) : base(id)
    {
    }

    /// <summary>Única vía de creación: registra el módulo en estado Active (Doc 06 §3.1).</summary>
    public static ProductModule Register(
        Guid productId, ModuleCode code, string name, string? description, bool isCore, DateTimeOffset occurredAtUtc)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("El nombre del módulo es obligatorio.", nameof(name));
        }

        var module = new ProductModule(ModuleId.New())
        {
            ProductId = productId,
            Code = code,
            Name = name.Trim(),
            Description = description?.Trim() ?? string.Empty,
            IsCore = isCore,
            Status = CommercialStatus.Active,
            CreatedAt = occurredAtUtc,
        };

        module.AddDomainEvent(new ModuleRegisteredDomainEvent(
            Guid.CreateVersion7(), occurredAtUtc, productId, module.Id.Value, code.Value));

        return module;
    }

    /// <summary>Actualiza los datos comerciales visibles. El código es inmutable (Doc 06 §2.1).</summary>
    public void Update(string name, string? description, bool isCore, DateTimeOffset occurredAtUtc)
    {
        EnsureNotRetired();
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("El nombre del módulo es obligatorio.", nameof(name));
        }

        Name = name.Trim();
        Description = description?.Trim() ?? string.Empty;
        IsCore = isCore;
    }

    /// <summary>
    /// Deprecación comercial: deja de ofrecerse para nuevas contrataciones sin retirar
    /// los derechos adquiridos. Motivo obligatorio y auditado (Doc 06 §3.2).
    /// </summary>
    public void Deprecate(string reason, DateTimeOffset occurredAtUtc)
    {
        if (Status != CommercialStatus.Active)
        {
            throw new InvalidOperationException(
                $"Solo un módulo Active puede deprecarse. Estado actual: {Status}.");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("El motivo de la deprecación es obligatorio (Doc 06 §3.2).", nameof(reason));
        }

        Status = CommercialStatus.Deprecated;
        AddDomainEvent(new ModuleDeprecatedDomainEvent(
            Guid.CreateVersion7(), occurredAtUtc, ProductId, Id.Value, reason.Trim()));
    }

    /// <summary>
    /// Retiro comercial irreversible (Doc 06 §3.2): bloquea nuevas contrataciones y
    /// renovaciones futuras; respeta los derechos adquiridos (U7/I1: las licencias
    /// pagadas permanecen Active hasta su coverage_end_at natural). Exige motivo.
    /// </summary>
    public void RetireCommercially(string reason, DateTimeOffset occurredAtUtc)
    {
        if (Status == CommercialStatus.Retired)
        {
            // Irreversibilidad (Doc 06 §3.1).
            throw new InvalidOperationException(
                "El módulo ya fue retirado comercialmente; la transición es irreversible (Doc 06 §3.1).");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("El motivo del retiro comercial es obligatorio (Doc 06 §3.2).", nameof(reason));
        }

        if (IsCore)
        {
            // Un módulo core activo no se retira sin retirar el producto completo:
            // el retiro del producto retira lógicamente todo su catálogo (Doc 06 §3.2).
            throw new InvalidOperationException(
                "Un módulo core activo no puede retirarse sin retirar el producto (Doc 06 §3.2).");
        }

        Status = CommercialStatus.Retired;
        AddDomainEvent(new ModuleRetiredDomainEvent(
            Guid.CreateVersion7(), occurredAtUtc, ProductId, Id.Value, reason.Trim()));
    }

    /// <summary>Un producto Retired no admite cambios de catálogo (Doc 06 §2.1 invariante 5).</summary>
    private void EnsureNotRetired()
    {
        if (Status == CommercialStatus.Retired)
        {
            throw new InvalidOperationException(
                "Un módulo Retired no admite cambios de catálogo (Doc 06 §2.1 invariante 5).");
        }
    }
}
