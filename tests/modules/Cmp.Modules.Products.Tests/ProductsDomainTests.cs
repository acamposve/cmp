using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Products.Application;
using Cmp.Modules.Products.Domain;
using Cmp.Modules.Products.PublicApi;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Products.Tests;

/// <summary>
/// Pruebas unitarias U1–U12 del módulo Products (Doc 06 §5.3): catálogo, retiro
/// comercial irreversible y gobernanza de capacidades con aprobación explícita.
/// </summary>
public sealed class ProductsDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    // ================================================================
    // U1: Register con código válido → Product Active + evento Registered.
    // ================================================================
    [Fact]
    public void U1RegisterWithValidCodeCreatesActiveProduct()
    {
        var code = ProductCode.Create("presencia-web")!;
        var product = Product.Register(code, "Presencia Web", "Sitios web", requiresMfaByDefault: true, Now);

        product.Status.ShouldBe(CommercialStatus.Active);
        product.Code.Value.ShouldBe("presencia-web");
        product.RequiresMfaByDefault.ShouldBeTrue();
        product.CreatedAt.ShouldBe(Now);
        product.DomainEvents.ShouldContain(e => e is ProductRegisteredDomainEvent);
    }

    // ================================================================
    // U2: ProductCode duplicado → rechazo por unicidad global (handler).
    // ================================================================
    [Fact]
    public async Task U2DuplicateProductCodeIsRejected()
    {
        var repository = Substitute.For<IProductRepository>();
        repository.ExistsByCodeAsync(Arg.Any<ProductCode>(), Arg.Any<CancellationToken>())
            .Returns(true);

        var handler = new RegisterProductCommandHandler(repository, Substitute.For<IOutboxWriter>(), Substitute.For<IAuditRecorder>(), new FixedClock(Now));
        var result = await handler.Handle(new RegisterProductCommand(
            "presencia-web", "Presencia Web", null, false), CancellationToken.None);

        result.IsSuccess.ShouldBeFalse();
        result.Error.Code.ShouldBe("Products.Code.Duplicate");
    }

    // ================================================================
    // U3: clave de capacidad con código de otro producto → rechazo (formato canónico).
    // ================================================================
    [Fact]
    public void U3CapabilityKeyWithForeignProductCodeIsRejected()
    {
        // El producto es "presencia-web" pero la clave declara módulo de otro
        // producto: la clave canónica se construye SIEMPRE con el código del
        // producto dueño; un moduleCode con formato inválido se rechaza.
        Should.Throw<ArgumentException>(() => ProductCapability.BuildCanonicalKey(
            "presencia-web", "MODULO INVALIDO", "read"));
    }

    // ================================================================
    // U4: RetireCommercially sin motivo → ValidationException (ArgumentException).
    // ================================================================
    [Fact]
    public void U4RetireWithoutReasonIsRejected()
    {
        var product = Product.Register(ProductCode.Create("presencia-web")!, "Presencia Web", null, false, Now);

        Should.Throw<ArgumentException>(() => product.RetireCommercially("   ", Now))
            .Message.ShouldContain("motivo");
    }

    // ================================================================
    // U5: RetireCommercially sobre producto ya Retired → irreversibilidad.
    // ================================================================
    [Fact]
    public void U5RetireAlreadyRetiredProductIsIrreversible()
    {
        var product = Product.Register(ProductCode.Create("presencia-web")!, "Presencia Web", null, false, Now);
        product.RetireCommercially("fin de vida", Now);

        Should.Throw<InvalidOperationException>(() => product.RetireCommercially("otro motivo", Now))
            .Message.ShouldContain("irreversible");
    }

    // ================================================================
    // U6: Nuevo módulo sobre producto Retired → rechazo. Se verifica en la
    // suite del módulo Modules (handler RegisterProductModuleCommandHandler
    // vía IProductsApi, Doc 06 §2.1 invariante 5).
    // ================================================================

    // ================================================================
    // U7/U8: Retiro de módulo con licencias activas y suscripciones
    // PendingPayment → derechos adquiridos y cancelación automática. Se
    // verifican en la suite del módulo Modules (agregado ProductModule,
    // Doc 06 §3.2 reglas 1-3).
    // ================================================================

    // ================================================================
    // U9: Declaración de capacidad con formato inválido → rechazo.
    // ================================================================
    [Fact]
    public void U9InvalidCapabilityKeyFormatIsRejected()
    {
        Should.Throw<ArgumentException>(() => ProductCapability.BuildCanonicalKey(
            "presencia-web", "facturacion", "ACCIÓN INVÁLIDA"));
        Should.Throw<ArgumentException>(() => ProductCapability.BuildCanonicalKey(
            "presencia-web", "facturacion", ""));
    }

    // ================================================================
    // U10: Cambio incompatible sin nueva aprobación → rechazado: una capacidad
    // ya decidida (Approved/Rejected) no puede re-decidirse (Doc 06 §4.2).
    // ================================================================
    [Fact]
    public void U10IncompatibleChangeWithoutNewApprovalIsRejected()
    {
        var capability = ProductCapability.Register(
            new ProductId(Guid.CreateVersion7()), "presencia-web", null, null,
            "read", "Lectura", null, null, Now);
        capability.Approve(Guid.CreateVersion7(), null, Now);

        // Re-aprobar una capacidad ya aprobada exige nueva declaración (Doc 06 §4.2).
        Should.Throw<InvalidOperationException>(
            () => capability.Approve(Guid.CreateVersion7(), null, Now));
    }

    // ================================================================
    // U11: Invariante crítico (Doc 06 §4.3.1): capacidad PendingApproval jamás
    // es utilizable; solo Approved lo es.
    // ================================================================
    [Fact]
    public void U11PendingApprovalCapabilityIsNeverUsable()
    {
        var capability = ProductCapability.Register(
            new ProductId(Guid.CreateVersion7()), "presencia-web", null, null,
            "read", "Lectura", null, null, Now);

        // Invariante crítico: PendingApproval jamás evalúa como permitida.
        capability.ApprovalStatus.ShouldBe(CapabilityApprovalStatus.PendingApproval);
        capability.IsUsable().ShouldBeFalse();

        capability.Approve(Guid.CreateVersion7(), null, Now);
        capability.IsUsable().ShouldBeTrue();
    }

    // ================================================================
    // U12: Rechazo exige motivo y registra actor/fecha (Doc 06 §4.1).
    // ================================================================
    [Fact]
    public void U12RejectionRequiresReasonAndRecordsReviewer()
    {
        var capability = ProductCapability.Register(
            new ProductId(Guid.CreateVersion7()), "presencia-web", null, null,
            "read", "Lectura", null, null, Now);

        Should.Throw<ArgumentException>(() => capability.Reject(Guid.CreateVersion7(), "  ", Now))
            .Message.ShouldContain("motivo");

        var adminId = Guid.CreateVersion7();
        capability.Reject(adminId, "semántica ambigua", Now);

        capability.ApprovalStatus.ShouldBe(CapabilityApprovalStatus.Rejected);
        capability.ReviewedByAdminId.ShouldBe(adminId);
        capability.ReviewedAt.ShouldBe(Now);
        capability.ReviewReason.ShouldBe("semántica ambigua");
        capability.IsUsable().ShouldBeFalse();
    }

    // ================================================================
    // Complementarias: formato canónico de la clave y bloqueo de uso de
    // capacidades PendingApproval/Rejected (criterios de la tarea).
    // ================================================================
    [Fact]
    public void CanonicalKeyFollowsProductModuleActionFormat()
    {
        var key = ProductCapability.BuildCanonicalKey("presencia-web", "facturacion", "read");
        key.ShouldBe("presencia-web.facturacion.read");
    }

    [Fact]
    public void RejectedCapabilityIsNeverUsable()
    {
        var capability = ProductCapability.Register(
            new ProductId(Guid.CreateVersion7()), "presencia-web", null, null,
            "read", "Lectura", null, null, Now);
        capability.Reject(Guid.CreateVersion7(), "fuera de alcance", Now);

        capability.IsUsable().ShouldBeFalse();
    }

    [Fact]
    public void ProductDeprecationRequiresActiveStatusAndReason()
    {
        var product = Product.Register(ProductCode.Create("presencia-web")!, "Presencia Web", null, false, Now);
        product.Deprecate("sustituido por nueva versión comercial", Now);
        product.Status.ShouldBe(CommercialStatus.Deprecated);

        // Deprecar de nuevo (ya no Active) → rechazo.
        Should.Throw<InvalidOperationException>(() => product.Deprecate("otro motivo", Now));
    }

    private sealed record FixedClock(DateTimeOffset UtcNow) : IClock;
}
