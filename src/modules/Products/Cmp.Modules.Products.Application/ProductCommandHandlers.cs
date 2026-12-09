using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Products.Domain;

namespace Cmp.Modules.Products.Application;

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
/// transacción de negocio (Doc 10 §4.1).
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
/// Registra un producto en el catálogo global (Doc 06 §5.2). Valida unicidad global
/// del código (consulta previa; el índice único ux_products_code es la última línea
/// de defensa ante carreras, Doc 02 §3.3), audita el alta y emite ProductModuleChanged
/// (Registered) vía Outbox en la misma transacción (Doc 06 §3.3, Doc 10 §4.1).
/// </summary>
public sealed class RegisterProductCommandHandler(
    IProductRepository products,
    IOutboxWriter outbox,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<RegisterProductCommand, Guid>
{
    public async Task<Result<Guid>> Handle(RegisterProductCommand command, CancellationToken cancellationToken)
    {
        var code = ProductCode.Create(command.Code);
        if (code is null)
        {
            return Result.Failure<Guid>(Error.Validation(
                "Products.Code.Invalid",
                "El código de producto debe ser alfanumérico en minúsculas (p. ej. presencia-web)."));
        }

        // Unicidad global del código (Doc 06 §2.1 invariante 2, U2).
        if (await products.ExistsByCodeAsync(code, cancellationToken))
        {
            return Result.Failure<Guid>(Error.Conflict(
                "Products.Code.Duplicate",
                "Ya existe un producto con ese código; los códigos son únicos e inmutables (Doc 06 §2.1)."));
        }

        var now = clock.UtcNow;
        var product = Product.Register(
            code, command.Name, command.Description, command.RequiresMfaByDefault, now);

        await products.AddAsync(product, cancellationToken);

        // ProductModuleChanged (Registered) en el Outbox, misma transacción (Doc 06 §3.3).
        await outbox.EnqueueAsync(ProductModuleChangedEnvelope.Create(
            "Product", product.Id.Value, moduleId: null, "Registered", now), cancellationToken);
        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Commercial,
            AuditEventActorType.System,
            CatalogSystemActor.Id,
            null,
            "products.register",
            "Product",
            product.Id.Value,
            null,
            JsonSerializer.SerializeToDocument(new { code = command.Code, productName = command.Name }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), cancellationToken);

        return Result.Success(product.Id.Value);
        // La persistencia la realiza IUnitOfWork (Doc 10 §4.1).
    }
}

/// <summary>Actualiza los datos comerciales de un producto (Doc 06 §5.2). Auditado.</summary>
public sealed class UpdateProductCommandHandler(
    IProductRepository products,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<UpdateProductCommand>
{
    public async Task<Result> Handle(UpdateProductCommand command, CancellationToken cancellationToken)
    {
        var product = await products.GetByIdAsync(new ProductId(command.ProductId), cancellationToken);
        if (product is null)
        {
            return Result.Failure(Error.NotFound("Products.NotFound", "Producto no encontrado."));
        }

        var before = product.Name;
        try
        {
            product.Update(command.Name, command.Description, command.RequiresMfaByDefault, clock.UtcNow);
        }
        catch (ArgumentException ex)
        {
            return Result.Failure(Error.Validation("Products.Name.Invalid", ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(Error.Conflict("Products.Retired", ex.Message));
        }

        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Commercial,
            AuditEventActorType.User,
            CatalogSystemActor.Id,
            null,
            "products.update",
            "Product",
            command.ProductId,
            JsonSerializer.SerializeToDocument(new { productName = before }),
            JsonSerializer.SerializeToDocument(new { productName = product.Name }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), cancellationToken);

        return Result.Success();
    }
}

/// <summary>Deprecación comercial del producto (Doc 06 §3.2). Auditada.</summary>
public sealed class DeprecateProductCommandHandler(
    IProductRepository products,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<DeprecateProductCommand>
{
    public async Task<Result> Handle(DeprecateProductCommand command, CancellationToken cancellationToken)
    {
        var product = await products.GetByIdAsync(new ProductId(command.ProductId), cancellationToken);
        if (product is null)
        {
            return Result.Failure(Error.NotFound("Products.NotFound", "Producto no encontrado."));
        }

        var before = product.Status.ToString();
        try
        {
            product.Deprecate(command.Reason, clock.UtcNow);
        }
        catch (ArgumentException ex)
        {
            return Result.Failure(Error.Validation("Products.Reason.Required", ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(Error.Conflict("Products.InvalidStatus", ex.Message));
        }

        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Commercial,
            AuditEventActorType.User,
            CatalogSystemActor.Id,
            null,
            "products.deprecate",
            "Product",
            product.Id.Value,
            JsonSerializer.SerializeToDocument(new { status = before }),
            JsonSerializer.SerializeToDocument(new { status = product.Status.ToString(), reason = command.Reason }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), cancellationToken);

        return Result.Success();
    }
}

/// <summary>
/// Retiro comercial irreversible (Doc 06 §3.2): respeta derechos adquiridos; emite
/// ProductModuleChanged (Retired) vía Outbox (Doc 06 §3.3) y audita el retiro.
/// </summary>
public sealed class RetireProductCommandHandler(
    IProductRepository products,
    IOutboxWriter outbox,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<RetireProductCommand>
{
    public async Task<Result> Handle(RetireProductCommand command, CancellationToken cancellationToken)
    {
        var product = await products.GetByIdAsync(new ProductId(command.ProductId), cancellationToken);
        if (product is null)
        {
            return Result.Failure(Error.NotFound("Products.NotFound", "Producto no encontrado."));
        }

        var before = product.Status.ToString();
        try
        {
            product.RetireCommercially(command.Reason, clock.UtcNow);
        }
        catch (ArgumentException ex)
        {
            return Result.Failure(Error.Validation("Products.Reason.Required", ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(Error.Conflict("Products.AlreadyRetired", ex.Message));
        }

        var now = clock.UtcNow;
        await outbox.EnqueueAsync(ProductModuleChangedEnvelope.Create(
            "Product", product.Id.Value, moduleId: null, "Retired", now), cancellationToken);
        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Commercial,
            AuditEventActorType.User,
            CatalogSystemActor.Id,
            null,
            "products.retire",
            "Product",
            command.ProductId,
            JsonSerializer.SerializeToDocument(new { status = before }),
            JsonSerializer.SerializeToDocument(new { status = product.Status.ToString(), reason = command.Reason }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), cancellationToken);

        return Result.Success();
    }
}
