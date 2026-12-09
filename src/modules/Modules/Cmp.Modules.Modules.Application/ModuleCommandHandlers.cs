using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Modules.Domain;
using Cmp.Modules.Products.PublicApi;

namespace Cmp.Modules.Modules.Application;

/// <summary>
/// Actor de sistema determinista para operaciones de catálogo sin usuario humano
/// (Doc 11 §3.1: el actor se referencia por UUID v7; Guid.Empty es rechazado por
/// el agregado AuditEntry). No representa a ninguna persona.
/// </summary>
internal static class CatalogSystemActor
{
    public static readonly Guid Id = new("00000000-0000-0000-0000-000000000001");
}

/// <summary>
/// Encola el evento de integración ProductModuleChanged (Doc 06 §3.3) conforme al
/// JSON Schema contracts/events/v1/ProductModuleChanged.v1.json, dentro de la
/// transacción de negocio (Doc 10 §4.1). Duplicado intencional del helper del
/// módulo Products para evitar dependencia entre módulos (Doc 02 R8).
/// </summary>
internal static class ProductModuleChangedEnvelope
{
    public static IntegrationEventEnvelope Create(
        string entityType, Guid productId, Guid? moduleId, string changeType,
        DateTimeOffset occurredAtUtc, Guid? correlationId = null) =>
        new(
            EventId: Guid.CreateVersion7(),
            EventType: "ProductModuleChanged",
            OccurredAtUtc: occurredAtUtc,
            CompanyId: null, // Evento global de catálogo (Doc 10 §2.2: nulo para catálogo).
            ProductId: productId,
            SchemaVersion: IntegrationEventEnvelope.CurrentSchemaVersion,
            CorrelationId: correlationId,
            Priority: EventPriority.Normal,
            Payload: JsonSerializer.SerializeToDocument(new
            {
                entityType,
                productId,
                moduleId,
                changeType,
                occurredAt = occurredAtUtc,
            }));
}

/// <summary>
/// Registra un módulo (Doc 06 §2.2 regla R8): valida la coherencia referencial
/// lógica vía IProductsApi (el producto debe existir y no estar Retired — invariante 5)
/// y la unicidad (product_code, module_code) con el índice ux_modules_product_code
/// (Doc 02 §3.3). Emite ProductModuleChanged (Registered) vía Outbox (Doc 06 §3.3)
/// y audita el alta.
/// </summary>
public sealed class RegisterProductModuleCommandHandler(
    IModuleRepository modules,
    IProductsApi productsApi,
    IOutboxWriter outbox,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<RegisterProductModuleCommand, Guid>
{
    public async Task<Result<Guid>> Handle(RegisterProductModuleCommand command, CancellationToken cancellationToken)
    {
        var product = await productsApi.GetProductByIdAsync(command.ProductId, cancellationToken);
        if (product is null)
        {
            return Result.Failure<Guid>(Error.NotFound("Modules.ProductNotFound", "Producto no encontrado."));
        }

        if (product.Status == "Retired")
        {
            // Un producto Retired no admite nuevos módulos (Doc 06 §2.1 invariante 5, U6).
            return Result.Failure<Guid>(Error.Conflict(
                "Modules.ProductRetired", "Un producto Retired no admite nuevos módulos (Doc 06 §2.1 invariante 5)."));
        }

        var code = ModuleCode.Create(command.Code);
        if (code is null)
        {
            return Result.Failure<Guid>(Error.Validation(
                "Modules.Code.Invalid", "El código de módulo no cumple el formato canónico."));
        }

        if (await modules.ExistsByProductAndCodeAsync(command.ProductId, code, cancellationToken))
        {
            return Result.Failure<Guid>(Error.Conflict(
                "Modules.Code.Duplicate",
                "Ya existe un módulo con ese código para el producto (Doc 06 §2.1 invariante 2)."));
        }

        var now = clock.UtcNow;
        var module = ProductModule.Register(
            command.ProductId, code, command.Name, command.Description, command.IsCore, now);

        await modules.AddAsync(module, cancellationToken);

        // ProductModuleChanged (Registered) en el Outbox, misma transacción (Doc 06 §3.3).
        await outbox.EnqueueAsync(ProductModuleChangedEnvelope.Create(
            "Module", command.ProductId, module.Id.Value, "Registered", now), cancellationToken);
        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Commercial,
            AuditEventActorType.System,
            CatalogSystemActor.Id,
            null,
            "modules.register",
            "ProductModule",
            module.Id.Value,
            null,
            JsonSerializer.SerializeToDocument(new
            {
                productId = command.ProductId,
                code = command.Code,
                isCore = command.IsCore,
            }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), cancellationToken);

        return Result.Success(module.Id.Value);
        // La persistencia la realiza IUnitOfWork (Doc 10 §4.1).
    }
}

/// <summary>Actualiza los datos comerciales de un módulo (Doc 06 §5.2). Auditado.</summary>
public sealed class UpdateProductModuleCommandHandler(
    IModuleRepository modules,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<UpdateProductModuleCommand>
{
    public async Task<Result> Handle(UpdateProductModuleCommand command, CancellationToken cancellationToken)
    {
        var module = await modules.GetByIdAsync(new ModuleId(command.ModuleId), cancellationToken);
        if (module is null)
        {
            return Result.Failure(Error.NotFound("Modules.NotFound", "Módulo no encontrado."));
        }

        var before = module.Name;
        try
        {
            module.Update(command.Name, command.Description, command.IsCore, clock.UtcNow);
        }
        catch (ArgumentException ex)
        {
            return Result.Failure(Error.Validation("Modules.Name.Invalid", ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(Error.Conflict("Modules.Retired", ex.Message));
        }

        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Commercial,
            AuditEventActorType.User,
            CatalogSystemActor.Id,
            null,
            "modules.update",
            "ProductModule",
            command.ModuleId,
            JsonSerializer.SerializeToDocument(new { moduleName = before }),
            JsonSerializer.SerializeToDocument(new { moduleName = module.Name }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), cancellationToken);

        return Result.Success();
    }
}

/// <summary>Deprecación comercial del módulo (Doc 06 §3.2). Auditada.</summary>
public sealed class DeprecateProductModuleCommandHandler(
    IModuleRepository modules,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<DeprecateProductModuleCommand>
{
    public async Task<Result> Handle(DeprecateProductModuleCommand command, CancellationToken cancellationToken)
    {
        var module = await modules.GetByIdAsync(new ModuleId(command.ModuleId), cancellationToken);
        if (module is null)
        {
            return Result.Failure(Error.NotFound("Modules.NotFound", "Módulo no encontrado."));
        }

        var before = module.Status.ToString();
        try
        {
            module.Deprecate(command.Reason, clock.UtcNow);
        }
        catch (ArgumentException ex)
        {
            return Result.Failure(Error.Validation("Modules.Reason.Required", ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(Error.Conflict("Modules.InvalidStatus", ex.Message));
        }

        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Commercial,
            AuditEventActorType.User,
            CatalogSystemActor.Id,
            null,
            "modules.deprecate",
            "ProductModule",
            command.ModuleId,
            JsonSerializer.SerializeToDocument(new { status = before }),
            JsonSerializer.SerializeToDocument(new { status = module.Status.ToString(), reason = command.Reason }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), cancellationToken);

        return Result.Success();
    }
}

/// <summary>
/// Retiro comercial irreversible del módulo (Doc 06 §3.2): respeta derechos
/// adquiridos; el agregado rechaza el retiro de un módulo core activo sin retirar
/// el producto completo (invariante Doc 06 §3.2). Emite ProductModuleChanged
/// (Retired) vía Outbox (Doc 06 §3.3) y audita el retiro.
/// </summary>
public sealed class RetireProductModuleCommandHandler(
    IModuleRepository modules,
    IOutboxWriter outbox,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<RetireProductModuleCommand>
{
    public async Task<Result> Handle(RetireProductModuleCommand command, CancellationToken cancellationToken)
    {
        var module = await modules.GetByIdAsync(new ModuleId(command.ModuleId), cancellationToken);
        if (module is null)
        {
            return Result.Failure(Error.NotFound("Modules.NotFound", "Módulo no encontrado."));
        }

        var before = module.Status.ToString();
        try
        {
            module.RetireCommercially(command.Reason, clock.UtcNow);
        }
        catch (ArgumentException ex)
        {
            return Result.Failure(Error.Validation("Modules.Reason.Required", ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(Error.Conflict("Modules.InvalidRetirement", ex.Message));
        }

        var now = clock.UtcNow;
        await outbox.EnqueueAsync(ProductModuleChangedEnvelope.Create(
            "Module", module.ProductId, module.Id.Value, "Retired", now), cancellationToken);
        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Commercial,
            AuditEventActorType.User,
            CatalogSystemActor.Id,
            null,
            "modules.retire",
            "ProductModule",
            command.ModuleId,
            JsonSerializer.SerializeToDocument(new { status = before }),
            JsonSerializer.SerializeToDocument(new { status = module.Status.ToString(), reason = command.Reason }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), cancellationToken);

        return Result.Success();
    }
}
