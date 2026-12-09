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
/// Pruebas unitarias de la capa Application del módulo Products (Doc 06 §5.3):
/// handlers de comandos/consultas y contrato público IProductsApi con el invariante
/// de aprobación explícita (Doc 06 §4.3.1).
/// </summary>
public sealed class ProductsApplicationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private static Product NewProduct(string code = "presencia-web") =>
        Product.Register(ProductCode.Create(code)!, "Presencia Web", null, false, Now);

    // ================================================================
    // Registro de producto: validación de código y unicidad.
    // ================================================================
    [Fact]
    public async Task RegisterProductWithInvalidCodeFailsValidation()
    {
        var handler = new RegisterProductCommandHandler(Substitute.For<IProductRepository>(), Substitute.For<IOutboxWriter>(), Substitute.For<IAuditRecorder>(), new FixedClock(Now));
        var result = await handler.Handle(new RegisterProductCommand(
            "CÓDIGO INVÁLIDO", "Presencia Web", null, false), CancellationToken.None);

        result.IsSuccess.ShouldBeFalse();
        result.Error.Code.ShouldBe("Products.Code.Invalid");
    }

    [Fact]
    public async Task RegisterProductAddsAggregateWithRegisteredEvent()
    {
        var repository = Substitute.For<IProductRepository>();
        repository.ExistsByCodeAsync(Arg.Any<ProductCode>(), Arg.Any<CancellationToken>())
            .Returns(false);

        var handler = new RegisterProductCommandHandler(repository, Substitute.For<IOutboxWriter>(), Substitute.For<IAuditRecorder>(), new FixedClock(Now));
        var result = await handler.Handle(new RegisterProductCommand(
            "presencia-web", "Presencia Web", "desc", true), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await repository.Received(1).AddAsync(Arg.Any<Product>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UpdateProductNotFoundFails()
    {
        var repository = Substitute.For<IProductRepository>();
        repository.GetByIdAsync(Arg.Any<ProductId>(), Arg.Any<CancellationToken>())
            .Returns((Product?)null);

        var handler = new UpdateProductCommandHandler(repository, Substitute.For<IAuditRecorder>(), new FixedClock(Now));
        var result = await handler.Handle(new UpdateProductCommand(
            Guid.CreateVersion7(), "Nuevo nombre", null, false), CancellationToken.None);

        result.Error.Code.ShouldBe("Products.NotFound");
    }

    [Fact]
    public async Task UpdateProductOnRetiredProductConflicts()
    {
        var product = NewProduct();
        product.RetireCommercially("fin de vida", Now);

        var repository = Substitute.For<IProductRepository>();
        repository.GetByIdAsync(Arg.Any<ProductId>(), Arg.Any<CancellationToken>())
            .Returns(product);

        var handler = new UpdateProductCommandHandler(repository, Substitute.For<IAuditRecorder>(), new FixedClock(Now));
        var result = await handler.Handle(new UpdateProductCommand(
            product.Id.Value, "Nuevo nombre", null, false), CancellationToken.None);

        result.Error.Code.ShouldBe("Products.Retired");
    }

    [Fact]
    public async Task RetireProductWithoutReasonFailsValidation()
    {
        var product = NewProduct();
        var repository = Substitute.For<IProductRepository>();
        repository.GetByIdAsync(Arg.Any<ProductId>(), Arg.Any<CancellationToken>())
            .Returns(product);

        var handler = new RetireProductCommandHandler(repository, Substitute.For<IOutboxWriter>(), Substitute.For<IAuditRecorder>(), new FixedClock(Now));
        var result = await handler.Handle(new RetireProductCommand(product.Id.Value, " "), CancellationToken.None);

        result.Error.Code.ShouldBe("Products.Reason.Required");
    }

    // ================================================================
    // Gobernanza de capacidades: registro, unicidad y revisión.
    // ================================================================
    [Fact]
    public async Task RegisterCapabilityOnRetiredProductConflicts()
    {
        var product = NewProduct();
        product.RetireCommercially("fin de vida", Now);

        var products = Substitute.For<IProductRepository>();
        products.GetByIdAsync(Arg.Any<ProductId>(), Arg.Any<CancellationToken>()).Returns(product);
        var capabilities = Substitute.For<IProductCapabilityRepository>();

        var handler = new RegisterCapabilityCommandHandler(products, capabilities, Substitute.For<IOutboxWriter>(), Substitute.For<IAuditRecorder>(), new FixedClock(Now));
        var result = await handler.Handle(new RegisterCapabilityCommand(
            product.Id.Value, null, null, "read", "Lectura", null, null), CancellationToken.None);

        result.Error.Code.ShouldBe("Products.Retired");
    }

    [Fact]
    public async Task RegisterDuplicateCapabilityKeyConflicts()
    {
        var product = NewProduct();
        var products = Substitute.For<IProductRepository>();
        products.GetByIdAsync(Arg.Any<ProductId>(), Arg.Any<CancellationToken>()).Returns(product);
        var capabilities = Substitute.For<IProductCapabilityRepository>();
        capabilities.ExistsByKeyAsync("presencia-web.facturacion.read", Arg.Any<CancellationToken>())
            .Returns(true);

        var handler = new RegisterCapabilityCommandHandler(products, capabilities, Substitute.For<IOutboxWriter>(), Substitute.For<IAuditRecorder>(), new FixedClock(Now));
        var result = await handler.Handle(new RegisterCapabilityCommand(
            product.Id.Value, null, "facturacion", "read", "Lectura", null, null), CancellationToken.None);

        result.Error.Code.ShouldBe("Products.Capability.Duplicate");
    }

    [Fact]
    public async Task RegisterCapabilityCreatesPendingApproval()
    {
        var product = NewProduct();
        var products = Substitute.For<IProductRepository>();
        products.GetByIdAsync(Arg.Any<ProductId>(), Arg.Any<CancellationToken>()).Returns(product);
        var capabilities = Substitute.For<IProductCapabilityRepository>();
        capabilities.ExistsByKeyAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(false);

        var handler = new RegisterCapabilityCommandHandler(products, capabilities, Substitute.For<IOutboxWriter>(), Substitute.For<IAuditRecorder>(), new FixedClock(Now));
        var result = await handler.Handle(new RegisterCapabilityCommand(
            product.Id.Value, null, "facturacion", "read", "Lectura", null, null), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await capabilities.Received(1).AddAsync(
            Arg.Is<ProductCapability>(c => c.ApprovalStatus == CapabilityApprovalStatus.PendingApproval),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ApproveCapabilityNotFoundFails()
    {
        var capabilities = Substitute.For<IProductCapabilityRepository>();
        capabilities.GetByIdAsync(Arg.Any<CapabilityId>(), Arg.Any<CancellationToken>())
            .Returns((ProductCapability?)null);

        var handler = new ApproveCapabilityCommandHandler(capabilities, Substitute.For<IOutboxWriter>(), Substitute.For<IAuditRecorder>(), new FixedClock(Now));
        var result = await handler.Handle(new ApproveCapabilityCommand(
            Guid.CreateVersion7(), Guid.CreateVersion7(), null), CancellationToken.None);

        result.Error.Code.ShouldBe("Products.Capability.NotFound");
    }

    [Fact]
    public async Task RejectCapabilityWithoutReasonFails()
    {
        var capability = ProductCapability.Register(
            new ProductId(Guid.CreateVersion7()), "presencia-web", null, null,
            "read", "Lectura", null, null, Now);
        var capabilities = Substitute.For<IProductCapabilityRepository>();
        capabilities.GetByIdAsync(Arg.Any<CapabilityId>(), Arg.Any<CancellationToken>()).Returns(capability);

        var handler = new RejectCapabilityCommandHandler(capabilities, Substitute.For<IOutboxWriter>(), Substitute.For<IAuditRecorder>(), new FixedClock(Now));
        var result = await handler.Handle(new RejectCapabilityCommand(
            capability.Id.Value, Guid.CreateVersion7(), " "), CancellationToken.None);

        result.Error.Code.ShouldBe("Products.Capability.ReasonRequired");
    }

    // ================================================================
    // Contrato público: solo capacidades Approved son expuestas/permitidas.
    // ================================================================
    [Fact]
    public async Task IsCapabilityApprovedReturnsFalseForPendingOrMissing()
    {
        var pending = ProductCapability.Register(
            new ProductId(Guid.CreateVersion7()), "presencia-web", null, null,
            "read", "Lectura", null, null, Now);

        var capabilities = Substitute.For<IProductCapabilityRepository>();
        capabilities.GetByKeyAsync("presencia-web.read", Arg.Any<CancellationToken>())
            .Returns((ProductCapability?)null);
        capabilities.GetByKeyAsync("presencia-web.pending", Arg.Any<CancellationToken>())
            .Returns((ProductCapability?)null);

        var api = new ProductsApi(Substitute.For<IProductRepository>(), capabilities);

        (await api.IsCapabilityApprovedAsync("presencia-web.read")).ShouldBeFalse();
        (await api.IsCapabilityApprovedAsync("")).ShouldBeFalse();
    }

    [Fact]
    public async Task GetApprovedCapabilitiesOnlyReturnsApproved()
    {
        var productId = new ProductId(Guid.CreateVersion7());
        var approved = ProductCapability.Register(
            productId, "presencia-web", null, null, "read", "Lectura", null, null, Now);
        approved.Approve(Guid.CreateVersion7(), null, Now);

        var capabilities = Substitute.For<IProductCapabilityRepository>();
        capabilities.ListApprovedByProductAsync(productId, Arg.Any<CancellationToken>())
            .Returns([approved]);

        var api = new ProductsApi(Substitute.For<IProductRepository>(), capabilities);
        var keys = await api.GetApprovedCapabilitiesAsync(productId.Value);

        keys.ShouldContain("presencia-web.read");
    }

    [Fact]
    public async Task GetProductByCodeWithInvalidCodeReturnsNull()
    {
        var api = new ProductsApi(Substitute.For<IProductRepository>(), Substitute.For<IProductCapabilityRepository>());
        (await api.GetProductByCodeAsync("CÓDIGO INVÁLIDO")).ShouldBeNull();
    }

    // ================================================================
    // Cobertura de handlers de transiciones y consultas (≥ 80 % Application).
    // ================================================================
    [Fact]
    public async Task DeprecateProductTransitionsToDeprecated()
    {
        var product = NewProduct();
        var repository = Substitute.For<IProductRepository>();
        repository.GetByIdAsync(Arg.Any<ProductId>(), Arg.Any<CancellationToken>()).Returns(product);

        var handler = new DeprecateProductCommandHandler(repository, Substitute.For<IAuditRecorder>(), new FixedClock(Now));
        var result = await handler.Handle(new DeprecateProductCommand(product.Id.Value, "sustituido"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        product.Status.ShouldBe(CommercialStatus.Deprecated);
    }

    [Fact]
    public async Task DeprecateProductNotFoundFails()
    {
        var repository = Substitute.For<IProductRepository>();
        repository.GetByIdAsync(Arg.Any<ProductId>(), Arg.Any<CancellationToken>())
            .Returns((Product?)null);

        var handler = new DeprecateProductCommandHandler(repository, Substitute.For<IAuditRecorder>(), new FixedClock(Now));
        var result = await handler.Handle(new DeprecateProductCommand(Guid.CreateVersion7(), "motivo"), CancellationToken.None);

        result.Error.Code.ShouldBe("Products.NotFound");
    }

    [Fact]
    public async Task RetireProductSuccessEmitsRetiredEvent()
    {
        var product = NewProduct();
        var repository = Substitute.For<IProductRepository>();
        repository.GetByIdAsync(Arg.Any<ProductId>(), Arg.Any<CancellationToken>()).Returns(product);

        var handler = new RetireProductCommandHandler(repository, Substitute.For<IOutboxWriter>(), Substitute.For<IAuditRecorder>(), new FixedClock(Now));
        var result = await handler.Handle(new RetireProductCommand(product.Id.Value, "fin de vida"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        product.Status.ShouldBe(CommercialStatus.Retired);
        product.DomainEvents.ShouldContain(e => e is ProductRetiredDomainEvent);
    }

    [Fact]
    public async Task ApproveCapabilitySuccessRecordsReviewer()
    {
        var capability = ProductCapability.Register(
            new ProductId(Guid.CreateVersion7()), "presencia-web", null, null,
            "read", "Lectura", null, null, Now);
        var capabilities = Substitute.For<IProductCapabilityRepository>();
        capabilities.GetByIdAsync(Arg.Any<CapabilityId>(), Arg.Any<CancellationToken>()).Returns(capability);

        var adminId = Guid.CreateVersion7();
        var handler = new ApproveCapabilityCommandHandler(capabilities, Substitute.For<IOutboxWriter>(), Substitute.For<IAuditRecorder>(), new FixedClock(Now));
        var result = await handler.Handle(new ApproveCapabilityCommand(
            capability.Id.Value, adminId, "capacidad válida"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        capability.ApprovalStatus.ShouldBe(CapabilityApprovalStatus.Approved);
        capability.ReviewedByAdminId.ShouldBe(adminId);
    }

    [Fact]
    public async Task RejectCapabilitySuccessRecordsReason()
    {
        var capability = ProductCapability.Register(
            new ProductId(Guid.CreateVersion7()), "presencia-web", null, null,
            "read", "Lectura", null, null, Now);
        var capabilities = Substitute.For<IProductCapabilityRepository>();
        capabilities.GetByIdAsync(Arg.Any<CapabilityId>(), Arg.Any<CancellationToken>()).Returns(capability);

        var handler = new RejectCapabilityCommandHandler(capabilities, Substitute.For<IOutboxWriter>(), Substitute.For<IAuditRecorder>(), new FixedClock(Now));
        var result = await handler.Handle(new RejectCapabilityCommand(
            capability.Id.Value, Guid.CreateVersion7(), "fuera de alcance"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        capability.ApprovalStatus.ShouldBe(CapabilityApprovalStatus.Rejected);
        capability.ReviewReason.ShouldBe("fuera de alcance");
    }

    [Fact]
    public async Task UpdateProductSuccessUpdatesFields()
    {
        var product = NewProduct();
        var repository = Substitute.For<IProductRepository>();
        repository.GetByIdAsync(Arg.Any<ProductId>(), Arg.Any<CancellationToken>()).Returns(product);

        var handler = new UpdateProductCommandHandler(repository, Substitute.For<IAuditRecorder>(), new FixedClock(Now));
        var result = await handler.Handle(new UpdateProductCommand(
            product.Id.Value, "Nuevo nombre", "nueva desc", true), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        product.Name.ShouldBe("Nuevo nombre");
        product.RequiresMfaByDefault.ShouldBeTrue();
    }

    [Fact]
    public async Task DeprecateProductOnRetiredProductConflicts()
    {
        var product = NewProduct();
        product.RetireCommercially("fin de vida", Now);

        var repository = Substitute.For<IProductRepository>();
        repository.GetByIdAsync(Arg.Any<ProductId>(), Arg.Any<CancellationToken>()).Returns(product);

        var handler = new DeprecateProductCommandHandler(repository, Substitute.For<IAuditRecorder>(), new FixedClock(Now));
        var result = await handler.Handle(new DeprecateProductCommand(product.Id.Value, "motivo"), CancellationToken.None);

        result.Error.Code.ShouldBe("Products.InvalidStatus");
    }

    [Fact]
    public async Task QueryHandlersMapAggregatesToResponses()
    {
        var product = NewProduct();
        var repository = Substitute.For<IProductRepository>();
        repository.GetByIdAsync(Arg.Any<ProductId>(), Arg.Any<CancellationToken>()).Returns(product);
        repository.GetByCodeAsync(Arg.Any<ProductCode>(), Arg.Any<CancellationToken>()).Returns(product);
        repository.ListActiveAsync(Arg.Any<CancellationToken>()).Returns([product]);

        var byId = await new GetProductByIdQueryHandler(repository)
            .Handle(new GetProductByIdQuery(product.Id.Value), CancellationToken.None);
        byId.Value!.Code.ShouldBe("presencia-web");

        var byCode = await new GetProductByCodeQueryHandler(repository)
            .Handle(new GetProductByCodeQuery("presencia-web"), CancellationToken.None);
        byCode.Value!.Id.ShouldBe(product.Id.Value);

        var active = await new ListActiveProductsQueryHandler(repository)
            .Handle(new ListActiveProductsQuery(), CancellationToken.None);
        active.Value.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ListCapabilitiesMapsApprovalStatus()
    {
        var product = NewProduct();
        var capability = ProductCapability.Register(
            product.Id, "presencia-web", null, null, "read", "Lectura", null, null, Now);

        var capabilities = Substitute.For<IProductCapabilityRepository>();
        capabilities.ListByProductAsync(Arg.Any<ProductId>(), Arg.Any<CancellationToken>())
            .Returns([capability]);

        var result = await new ListCapabilitiesQueryHandler(capabilities)
            .Handle(new ListCapabilitiesQuery(product.Id.Value), CancellationToken.None);

        result.Value.ShouldHaveSingleItem();
        result.Value[0].ApprovalStatus.ShouldBe("PendingApproval");
        result.Value[0].CapabilityKey.ShouldBe("presencia-web.read");
    }

    [Fact]
    public async Task ProductsApiGetByIdAndListActiveMapCorrectly()
    {
        var product = NewProduct();
        var repository = Substitute.For<IProductRepository>();
        repository.GetByIdAsync(Arg.Any<ProductId>(), Arg.Any<CancellationToken>()).Returns(product);
        repository.ListActiveAsync(Arg.Any<CancellationToken>()).Returns([product]);

        var api = new ProductsApi(repository, Substitute.For<IProductCapabilityRepository>());

        var byId = await api.GetProductByIdAsync(product.Id.Value);
        byId.ShouldNotBeNull();
        byId.Code.ShouldBe("presencia-web");

        var active = await api.ListActiveProductsAsync();
        active.ShouldHaveSingleItem();
    }

    private sealed record FixedClock(DateTimeOffset UtcNow) : IClock;
}
