using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Products.Domain;

namespace Cmp.Modules.Products.Application;

/// <summary>
/// Registra una capacidad en PendingApproval (Doc 06 §4.1, §4.3.1): registro
/// administrativo o propuesta M2M del producto satélite. Valida que el producto
/// exista y no esté Retired (Doc 06 §2.1 invariante 5) y la unicidad de la clave
/// canónica (índice ux_capabilities_key, Doc 02 §3.3). Audita la declaración.
/// </summary>
public sealed class RegisterCapabilityCommandHandler(
    IProductRepository products,
    IProductCapabilityRepository capabilities,
    IOutboxWriter outbox,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<RegisterCapabilityCommand, Guid>
{
    public async Task<Result<Guid>> Handle(RegisterCapabilityCommand command, CancellationToken cancellationToken)
    {
        var product = await products.GetByIdAsync(new ProductId(command.ProductId), cancellationToken);
        if (product is null)
        {
            return Result.Failure<Guid>(Error.NotFound("Products.NotFound", "Producto no encontrado."));
        }

        if (product.Status == CommercialStatus.Retired)
        {
            // Un producto Retired no admite cambios de capacidades (Doc 06 §2.1 invariante 5).
            return Result.Failure<Guid>(Error.Conflict(
                "Products.Retired", "Un producto Retired no admite nuevas capacidades (Doc 06 §2.1 invariante 5)."));
        }

        try
        {
            // Formato canónico de la clave (U3/U9): se valida construyendo la clave
            // antes de consultar unicidad (índice único ux_capabilities_key como respaldo).
            var canonicalKey = ProductCapability.BuildCanonicalKey(
                product.Code.Value, command.ModuleCode, command.Action);

            if (await capabilities.ExistsByKeyAsync(canonicalKey, cancellationToken))
            {
                return Result.Failure<Guid>(Error.Conflict(
                    "Products.Capability.Duplicate",
                    "Ya existe una capacidad con esa clave canónica (Doc 06 §2.1 invariante 4)."));
            }

            var capability = ProductCapability.Register(
                product.Id, product.Code.Value, command.ModuleId, command.ModuleCode,
                command.Action, command.Name, command.Description,
                command.RequestedByProductId, clock.UtcNow);

            await capabilities.AddAsync(capability, cancellationToken);

            // ProductModuleChanged (CapabilitiesChanged) en el Outbox (Doc 06 §3.3).
            await outbox.EnqueueAsync(ProductModuleChangedEnvelope.Create(
                "Product", product.Id.Value, command.ModuleId, "CapabilitiesChanged", clock.UtcNow),
                cancellationToken);
            await audit.RecordAsync(new AuditEntryDraft(
                AuditEventCategory.Commercial,
                AuditEventActorType.System,
                CatalogSystemActor.Id,
                null,
                "capabilities.register",
                "ProductCapability",
                capability.Id.Value,
                null,
                JsonSerializer.SerializeToDocument(new
                {
                    capabilityKey = capability.CapabilityKey,
                    approvalStatus = capability.ApprovalStatus.ToString(),
                }),
                new AuditEventOrigin(null, null, Environment.MachineName),
                null), cancellationToken);

            return Result.Success(capability.Id.Value);
        }
        catch (ArgumentException ex)
        {
            return Result.Failure<Guid>(Error.Validation("Products.Capability.InvalidKey", ex.Message));
        }
        // La persistencia la realiza IUnitOfWork (Doc 10 §4.1).
    }
}

/// <summary>
/// Aprobación explícita por CMP Admin (Doc 06 §4.1, §4.3.1): auditable; emite
/// ProductModuleChanged (CapabilitiesChanged) vía Outbox (Doc 06 §3.3).
/// </summary>
public sealed class ApproveCapabilityCommandHandler(
    IProductCapabilityRepository capabilities,
    IOutboxWriter outbox,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<ApproveCapabilityCommand>
{
    public async Task<Result> Handle(ApproveCapabilityCommand command, CancellationToken cancellationToken)
    {
        var capability = await capabilities.GetByIdAsync(new CapabilityId(command.CapabilityId), cancellationToken);
        if (capability is null)
        {
            return Result.Failure(Error.NotFound("Products.Capability.NotFound", "Capacidad no encontrada."));
        }

        try
        {
            capability.Approve(command.ReviewedByAdminId, command.Reason, clock.UtcNow);
        }
        catch (ArgumentException ex)
        {
            return Result.Failure(Error.Validation("Products.Capability.Invalid", ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(Error.Conflict("Products.Capability.InvalidStatus", ex.Message));
        }

        var now = clock.UtcNow;
        await outbox.EnqueueAsync(ProductModuleChangedEnvelope.Create(
            "Product", capability.ProductId.Value, capability.ModuleId, "CapabilitiesChanged", now), cancellationToken);
        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Commercial,
            AuditEventActorType.User,
            command.ReviewedByAdminId,
            null,
            "capabilities.approve",
            "ProductCapability",
            capability.Id.Value,
            JsonSerializer.SerializeToDocument(new { approvalStatus = "PendingApproval" }),
            JsonSerializer.SerializeToDocument(new { approvalStatus = "Approved", reason = command.Reason }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), cancellationToken);

        return Result.Success();
    }
}

/// <summary>Rechazo por CMP Admin con motivo obligatorio (Doc 06 §4.1). Auditable.</summary>
public sealed class RejectCapabilityCommandHandler(
    IProductCapabilityRepository capabilities,
    IOutboxWriter outbox,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<RejectCapabilityCommand>
{
    public async Task<Result> Handle(RejectCapabilityCommand command, CancellationToken cancellationToken)
    {
        var capability = await capabilities.GetByIdAsync(new CapabilityId(command.CapabilityId), cancellationToken);
        if (capability is null)
        {
            return Result.Failure(Error.NotFound("Products.Capability.NotFound", "Capacidad no encontrada."));
        }

        try
        {
            capability.Reject(command.ReviewedByAdminId, command.Reason, clock.UtcNow);
        }
        catch (ArgumentException ex)
        {
            return Result.Failure(Error.Validation("Products.Capability.ReasonRequired", ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(Error.Conflict("Products.Capability.InvalidStatus", ex.Message));
        }

        var now = clock.UtcNow;
        await outbox.EnqueueAsync(ProductModuleChangedEnvelope.Create(
            "Product", capability.ProductId.Value, capability.ModuleId, "CapabilitiesChanged", now), cancellationToken);
        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Commercial,
            AuditEventActorType.User,
            command.ReviewedByAdminId,
            null,
            "capabilities.reject",
            "ProductCapability",
            command.CapabilityId,
            JsonSerializer.SerializeToDocument(new { approvalStatus = "PendingApproval" }),
            JsonSerializer.SerializeToDocument(new { approvalStatus = "Rejected", reason = command.Reason }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), cancellationToken);

        return Result.Success();
    }
}
