using System.Text.RegularExpressions;
using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Products.Domain;

/// <summary>
/// Estado de gobernanza de una capacidad declarada (Doc 06 §4.1, §4.3.1):
/// toda capacidad nace PendingApproval y jamás puede asignarse a planes, roles
/// ni evaluarse como permitida hasta que un CMP Admin la apruebe explícitamente.
/// </summary>
public enum CapabilityApprovalStatus
{
    PendingApproval,
    Approved,
    Rejected,
}

/// <summary>
/// Agregado ProductCapability (Doc 06 §4): una capacidad declarada por un producto
/// con formato canónico <c>&lt;product_code&gt;.&lt;module_code&gt;.&lt;action&gt;</c>
/// (Doc 05 §2.1 invariante 5). La declaración es una propuesta: no otorga derechos
/// hasta su aprobación explícita por CMP Admin Full (Doc 06 §4.1, §4.3.1).
/// </summary>
public sealed partial class ProductCapability : AggregateRoot<CapabilityId>
{
    public const int MaxKeyLength = 200;

    /// <summary>Producto dueño de la capacidad (referencia lógica por UUID v7, Doc 02 R8).</summary>
    public ProductId ProductId { get; private set; } = null!;

    /// <summary>
    /// Módulo al que pertenece la capacidad; nulo para capacidades de producto.
    /// Referencia lógica por UUID v7 (Doc 02 R8): sin FK física ni dependencia entre
    /// dominios de módulos distintos (playbook regla 4).
    /// </summary>
    public Guid? ModuleId { get; private set; }

    /// <summary>Clave canónica <c>&lt;product_code&gt;.&lt;module_code&gt;.&lt;action&gt;</c> (Doc 05 §2.1 invariante 5).</summary>
    public string CapabilityKey { get; private set; } = string.Empty;

    /// <summary>Nombre comercial de la capacidad.</summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>Descripción de la semántica de la capacidad.</summary>
    public string Description { get; private set; } = string.Empty;

    /// <summary>Estado de gobernanza: jamás otorga derechos hasta Approved (Doc 06 §4.3.1).</summary>
    public CapabilityApprovalStatus ApprovalStatus { get; private set; }

    /// <summary>Producto que propuso la capacidad (propuesta M2M del producto satélite); nulo si fue registro administrativo.</summary>
    public Guid? RequestedByProductId { get; private set; }

    /// <summary>CMP Admin que decidió (aprobó o rechazó); nulo mientras esté pendiente.</summary>
    public Guid? ReviewedByAdminId { get; private set; }

    /// <summary>Fecha de la decisión (UTC estricto, constitution §23.5).</summary>
    public DateTimeOffset? ReviewedAt { get; private set; }

    /// <summary>Motivo obligatorio del rechazo (Doc 06 §4.1); opcional en la aprobación.</summary>
    public string? ReviewReason { get; private set; }

    private ProductCapability(CapabilityId id) : base(id)
    {
    }

    /// <summary>
    /// Registra una capacidad en estado PendingApproval (Doc 06 §4.3.1 invariante crítico):
    /// la declaración es una propuesta y no otorga derechos hasta su aprobación.
    /// </summary>
    /// <param name="productCode">Código del producto dueño de la capacidad.</param>
    /// <param name="moduleId">Id del módulo (referencia lógica UUID v7) o nulo.</param>
    /// <param name="requestedByProductId">Producto satélite que propone (M2M) o nulo si es administrativo.</param>
    public static ProductCapability Register(
        ProductId productId,
        string productCode,
        Guid? moduleId,
        string? moduleCode,
        string action,
        string name,
        string? description,
        Guid? requestedByProductId,
        DateTimeOffset occurredAtUtc)
    {
        if (string.IsNullOrWhiteSpace(action))
        {
            throw new ArgumentException("La acción de la capacidad es obligatoria.", nameof(action));
        }

        if (moduleId is not null && string.IsNullOrWhiteSpace(moduleCode))
        {
            throw new ArgumentException(
                "Una capacidad asociada a un módulo exige el código del módulo en la clave canónica (Doc 06 §2.1 invariante 4).",
                nameof(moduleCode));
        }

        // Formato canónico <product_code>.<module_code>.<action> (Doc 05 §2.1 invariante 5).
        // El código de módulo se incluye cuando se declara, con o sin ModuleId.
        var key = string.IsNullOrWhiteSpace(moduleCode)
            ? $"{productCode}.{SanitizeSegment(action)}"
            : $"{productCode}.{SanitizeModuleCode(moduleCode!)}.{SanitizeAction(action)}";

        if (key.Length > MaxKeyLength)
        {
            throw new ArgumentException(
                $"La clave de capacidad excede {MaxKeyLength} caracteres.", nameof(action));
        }

        var capability = new ProductCapability(CapabilityId.New())
        {
            ProductId = productId,
            ModuleId = moduleId,
            CapabilityKey = key,
            Name = name.Trim(),
            Description = description?.Trim() ?? string.Empty,
            ApprovalStatus = CapabilityApprovalStatus.PendingApproval,
            RequestedByProductId = requestedByProductId,
        };

        capability.AddDomainEvent(new CapabilityRegisteredDomainEvent(
            Guid.CreateVersion7(), occurredAtUtc, productId.Value, capability.Id.Value, key));

        return capability;
    }

    /// <summary>
    /// Aprobación explícita por CMP Admin (Doc 06 §4.1): única transición que habilita
    /// la capacidad como techo de permisos (Doc 05 §2.2) y alcance M2M (Doc 02 §3.9ter).
    /// La decisión se audita con el actor y la fecha (UTC).
    /// </summary>
    public void Approve(Guid reviewedByAdminId, string? reason, DateTimeOffset occurredAtUtc)
    {
        if (reviewedByAdminId == Guid.Empty)
        {
            throw new ArgumentException("El CMP Admin que aprueba es obligatorio.", nameof(reviewedByAdminId));
        }

        if (ApprovalStatus != CapabilityApprovalStatus.PendingApproval)
        {
            throw new InvalidOperationException(
                $"Solo una capacidad PendingApproval puede aprobarse. Estado actual: {ApprovalStatus} (Doc 06 §4.3.1).");
        }

        ApprovalStatus = CapabilityApprovalStatus.Approved;
        ReviewedByAdminId = reviewedByAdminId;
        ReviewedAt = occurredAtUtc;
        ReviewReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();

        AddDomainEvent(new CapabilityApprovedDomainEvent(
            Guid.CreateVersion7(), occurredAtUtc, ProductId.Value, Id.Value, reviewedByAdminId));
    }

    /// <summary>
    /// Rechazo por CMP Admin con motivo obligatorio (Doc 06 §4.1): la capacidad no
    /// activa ningún derecho y el motivo queda registrado para el producto satélite.
    /// </summary>
    public void Reject(Guid reviewedByAdminId, string reason, DateTimeOffset occurredAtUtc)
    {
        if (reviewedByAdminId == Guid.Empty)
        {
            throw new ArgumentException("El CMP Admin que rechaza es obligatorio.", nameof(reviewedByAdminId));
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("El motivo del rechazo es obligatorio (Doc 06 §4.1).", nameof(reason));
        }

        if (ApprovalStatus != CapabilityApprovalStatus.PendingApproval)
        {
            throw new InvalidOperationException(
                $"Solo una capacidad PendingApproval puede rechazarse. Estado actual: {ApprovalStatus} (Doc 06 §4.3.1).");
        }

        ApprovalStatus = CapabilityApprovalStatus.Rejected;
        ReviewedByAdminId = reviewedByAdminId;
        ReviewedAt = occurredAtUtc;
        ReviewReason = reason.Trim();

        AddDomainEvent(new CapabilityRejectedDomainEvent(
            Guid.CreateVersion7(), occurredAtUtc, ProductId.Value, Id.Value, reviewedByAdminId, reason.Trim()));
    }

    /// <summary>
    /// Invariante crítico (Doc 06 §4.3.1): una capacidad jamás puede evaluarse como
    /// permitida si no está Approved. Consumido por Authorization (techo de permisos)
    /// e Integrations (alcance M2M).
    /// </summary>
    public bool IsUsable() =>
        ApprovalStatus == CapabilityApprovalStatus.Approved;

    /// <summary>
    /// Construye y valida la clave canónica <c>&lt;product_code&gt;.&lt;module_code&gt;.&lt;action&gt;</c>
    /// (Doc 05 §2.1 invariante 5) sin instanciar el agregado: usada por el handler para
    /// validar formato (U3/U9) y unicidad antes de registrar.
    /// </summary>
    public static string BuildCanonicalKey(string productCode, string? moduleCode, string action)
    {
        if (string.IsNullOrWhiteSpace(productCode))
        {
            throw new ArgumentException("El código de producto es obligatorio.", nameof(productCode));
        }

        return moduleCode is null
            ? $"{productCode}.{SanitizeAction(action)}"
            : $"{productCode}.{SanitizeModuleCode(moduleCode)}.{SanitizeAction(action)}";
    }

    /// <summary>Segmento de producto: se normaliza a minúsculas y se valida contra el patrón canónico.</summary>
    private static string SanitizeModuleCode(string moduleCode)
    {
        var normalized = moduleCode.Trim().ToLowerInvariant();
        return KeySegment().IsMatch(normalized)
            ? normalized
            : throw new ArgumentException(
                $"El código de módulo '{moduleCode}' no cumple el formato canónico (Doc 06 §2.1 invariante 4).",
                nameof(moduleCode));
    }

    /// <summary>Acción: se normaliza a minúsculas con puntos como separadores de sub-acción.</summary>
    private static string SanitizeAction(string action)
    {
        var normalized = action.Trim().ToLowerInvariant();
        return KeySegment().IsMatch(normalized)
            ? normalized
            : throw new ArgumentException(
                $"La acción '{action}' no cumple el formato canónico (Doc 05 §2.1 invariante 5).",
                nameof(action));
    }

    /// <summary>Acción de capacidad de producto (sin módulo): mismo patrón canónico.</summary>
    private static string SanitizeSegment(string action) => SanitizeAction(action);

    [GeneratedRegex(@"^[a-z0-9]+(\.[a-z0-9]+)*$")]
    private static partial Regex KeySegment();
}
