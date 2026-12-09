using Cmp.BuildingBlocks.Application;

namespace Cmp.Modules.Products.Application;

/// <summary>
/// Registra una capacidad en PendingApproval (Doc 06 §4.1, §4.3.1): registro
/// administrativo (CMP Admin) o propuesta M2M del producto satélite. La declaración
/// es una propuesta y no otorga derechos hasta su aprobación explícita.
/// </summary>
public sealed record RegisterCapabilityCommand(
    Guid ProductId,
    Guid? ModuleId,
    string? ModuleCode,
    string Action,
    string Name,
    string? Description,
    Guid? RequestedByProductId) : ICommand<Guid>;

/// <summary>
/// Aprobación explícita por CMP Admin (Doc 06 §4.1, §4.3.1): única transición que
/// habilita la capacidad como techo de permisos y alcance M2M. Auditable.
/// </summary>
public sealed record ApproveCapabilityCommand(
    Guid CapabilityId,
    Guid ReviewedByAdminId,
    string? Reason) : ICommand;

/// <summary>Rechazo por CMP Admin con motivo obligatorio (Doc 06 §4.1). Auditable.</summary>
public sealed record RejectCapabilityCommand(
    Guid CapabilityId,
    Guid ReviewedByAdminId,
    string Reason) : ICommand;

/// <summary>Lista las capacidades de un producto (Doc 06 §5.2).</summary>
public sealed record ListCapabilitiesQuery(Guid ProductId) : IQuery<IReadOnlyList<CapabilityResponse>>;

/// <summary>Respuesta de consulta de capacidad.</summary>
public sealed record CapabilityResponse(
    Guid Id,
    Guid ProductId,
    Guid? ModuleId,
    string CapabilityKey,
    string Name,
    string Description,
    string ApprovalStatus,
    Guid? RequestedByProductId,
    Guid? ReviewedByAdminId,
    DateTimeOffset? ReviewedAt,
    string? ReviewReason);
