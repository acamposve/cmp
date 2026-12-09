using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Modules.Application;
using Cmp.Modules.Modules.Domain;
using Cmp.Modules.Products.PublicApi;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Modules.Tests;

/// <summary>
/// Pruebas unitarias del módulo Modules (Doc 06 §5.3): ciclo de vida del módulo,
/// retiro comercial irreversible, invariante de módulo core y validación referencial
/// lógica vía IProductsApi (Doc 06 §2.2 regla R8).
/// </summary>
public sealed class ModulesDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private static ProductModule NewModule(bool isCore = false) =>
        ProductModule.Register(Guid.CreateVersion7(), ModuleCode.Create("facturacion")!, "Facturación", null, isCore, Now);

    // ================================================================
    // Registro y ciclo de vida.
    // ================================================================
    [Fact]
    public void RegisterCreatesActiveModuleWithEvent()
    {
        var productId = Guid.CreateVersion7();
        var module = ProductModule.Register(
            productId, ModuleCode.Create("facturacion")!, "Facturación", "desc", false, Now);

        module.Status.ShouldBe(CommercialStatus.Active);
        module.ProductId.ShouldBe(productId);
        module.IsCore.ShouldBeFalse();
        module.DomainEvents.ShouldContain(e => e is ModuleRegisteredDomainEvent);
    }

    [Fact]
    public void RegisterWithEmptyNameIsRejected()
    {
        Should.Throw<ArgumentException>(() => ProductModule.Register(
            Guid.CreateVersion7(), ModuleCode.Create("facturacion")!, "  ", null, false, Now));
    }

    [Fact]
    public void RetireWithoutReasonIsRejected()
    {
        var module = NewModule();
        Should.Throw<ArgumentException>(() => module.RetireCommercially(" ", Now));
    }

    [Fact]
    public void RetireTwiceIsIrreversible()
    {
        var module = NewModule();
        module.RetireCommercially("fin de vida", Now);

        Should.Throw<InvalidOperationException>(() => module.RetireCommercially("otro", Now))
            .Message.ShouldContain("irreversible");
    }

    [Fact]
    public void CoreModuleCannotBeRetiredWithoutRetiringProduct()
    {
        var module = NewModule(isCore: true);

        Should.Throw<InvalidOperationException>(() => module.RetireCommercially("intento", Now))
            .Message.ShouldContain("core");
    }

    [Fact]
    public void NonCoreModuleCanBeRetired()
    {
        var module = NewModule(isCore: false);
        module.RetireCommercially("fin de comercialización", Now);

        module.Status.ShouldBe(CommercialStatus.Retired);
    }

    [Fact]
    public void UpdateOnRetiredModuleIsRejected()
    {
        var module = NewModule();
        module.RetireCommercially("fin de vida", Now);

        Should.Throw<InvalidOperationException>(() => module.Update("Nuevo", null, false, Now));
    }

    [Fact]
    public void DeprecationRequiresActiveStatusAndReason()
    {
        var module = NewModule();
        module.Deprecate("sustituido", Now);
        module.Status.ShouldBe(CommercialStatus.Deprecated);

        Should.Throw<InvalidOperationException>(() => module.Deprecate("otro", Now));
    }

    // ================================================================
    // Application: registro con validación de producto (R8) y unicidad.
    // ================================================================
    [Fact]
    public async Task RegisterModuleOnMissingProductFails()
    {
        var productsApi = Substitute.For<IProductsApi>();
        productsApi.GetProductByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns((ProductSummaryDto?)null);

        var handler = new RegisterProductModuleCommandHandler(
            Substitute.For<IModuleRepository>(), productsApi,
            Substitute.For<IOutboxWriter>(), Substitute.For<IAuditRecorder>(), new FixedClock(Now));

        var result = await handler.Handle(new RegisterProductModuleCommand(
            Guid.CreateVersion7(), "core", "Core", null, true), CancellationToken.None);

        result.Error.Code.ShouldBe("Modules.ProductNotFound");
    }

    [Fact]
    public async Task RegisterDuplicateModuleCodeConflicts()
    {
        var productsApi = Substitute.For<IProductsApi>();
        productsApi.GetProductByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new ProductSummaryDto(
                Guid.CreateVersion7(), "presencia-web", "Presencia Web", "", false, "Active", Now));

        var modules = Substitute.For<IModuleRepository>();
        modules.ExistsByProductAndCodeAsync(Arg.Any<Guid>(), Arg.Any<ModuleCode>(), Arg.Any<CancellationToken>())
            .Returns(true);

        var handler = new RegisterProductModuleCommandHandler(modules, productsApi, Substitute.For<IOutboxWriter>(), Substitute.For<IAuditRecorder>(), new FixedClock(Now));
        var result = await handler.Handle(new RegisterProductModuleCommand(
            Guid.CreateVersion7(), "core", "Core", null, true), CancellationToken.None);

        result.Error.Code.ShouldBe("Modules.Code.Duplicate");
    }

    [Fact]
    public async Task RegisterModuleAddsAggregate()
    {
        var productsApi = Substitute.For<IProductsApi>();
        productsApi.GetProductByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new ProductSummaryDto(
                Guid.CreateVersion7(), "presencia-web", "Presencia Web", "", false, "Active", Now));

        var modules = Substitute.For<IModuleRepository>();
        var handler = new RegisterProductModuleCommandHandler(modules, productsApi, Substitute.For<IOutboxWriter>(), Substitute.For<IAuditRecorder>(), new FixedClock(Now));

        var result = await handler.Handle(new RegisterProductModuleCommand(
            Guid.CreateVersion7(), "core", "Core", null, true), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await modules.Received(1).AddAsync(
            Arg.Is<ProductModule>(m => m.Status == CommercialStatus.Active),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RetireCoreModuleConflicts()
    {
        var module = NewModule(isCore: true);
        var modules = Substitute.For<IModuleRepository>();
        modules.GetByIdAsync(Arg.Any<ModuleId>(), Arg.Any<CancellationToken>()).Returns(module);

        var handler = new RetireProductModuleCommandHandler(modules, Substitute.For<IOutboxWriter>(), Substitute.For<IAuditRecorder>(), new FixedClock(Now));
        var result = await handler.Handle(new RetireProductModuleCommand(module.Id.Value, "intento"), CancellationToken.None);

        result.Error.Code.ShouldBe("Modules.InvalidRetirement");
    }

    // ================================================================
    // Contrato público IModulesApi.
    // ================================================================
    [Fact]
    public async Task AreModulesActiveReturnsFalseForUnknownModules()
    {
        var modules = Substitute.For<IModuleRepository>();
        modules.ListByIdsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns([]);

        var api = new ModulesApi(modules);
        var result = await api.AreModulesActiveAsync([Guid.CreateVersion7(), Guid.CreateVersion7()]);

        result.Values.All(active => !active).ShouldBeTrue();
    }

    [Fact]
    public async Task GetModuleByIdReturnsNullForMissing()
    {
        var modules = Substitute.For<IModuleRepository>();
        modules.GetByIdAsync(Arg.Any<ModuleId>(), Arg.Any<CancellationToken>())
            .Returns((ProductModule?)null);

        var api = new ModulesApi(modules);
        (await api.GetModuleByIdAsync(Guid.CreateVersion7())).ShouldBeNull();
    }

    // ================================================================
    // Cobertura de handlers de transiciones y consultas (≥ 80 % Application).
    // ================================================================
    [Fact]
    public async Task UpdateModuleSuccessUpdatesFields()
    {
        var module = NewModule();
        var modules = Substitute.For<IModuleRepository>();
        modules.GetByIdAsync(Arg.Any<ModuleId>(), Arg.Any<CancellationToken>()).Returns(module);

        var handler = new UpdateProductModuleCommandHandler(modules, Substitute.For<IAuditRecorder>(), new FixedClock(Now));
        var result = await handler.Handle(new UpdateProductModuleCommand(
            module.Id.Value, "Nuevo nombre", "desc", true), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        module.Name.ShouldBe("Nuevo nombre");
        module.IsCore.ShouldBeTrue();
    }

    [Fact]
    public async Task UpdateModuleNotFoundFails()
    {
        var modules = Substitute.For<IModuleRepository>();
        modules.GetByIdAsync(Arg.Any<ModuleId>(), Arg.Any<CancellationToken>())
            .Returns((ProductModule?)null);

        var handler = new UpdateProductModuleCommandHandler(modules, Substitute.For<IAuditRecorder>(), new FixedClock(Now));
        var result = await handler.Handle(new UpdateProductModuleCommand(
            Guid.CreateVersion7(), "Nuevo", null, false), CancellationToken.None);

        result.Error.Code.ShouldBe("Modules.NotFound");
    }

    [Fact]
    public async Task DeprecateModuleSuccessTransitionsToDeprecated()
    {
        var module = NewModule();
        var modules = Substitute.For<IModuleRepository>();
        modules.GetByIdAsync(Arg.Any<ModuleId>(), Arg.Any<CancellationToken>()).Returns(module);

        var handler = new DeprecateProductModuleCommandHandler(modules, Substitute.For<IAuditRecorder>(), new FixedClock(Now));
        var result = await handler.Handle(new DeprecateProductModuleCommand(
            module.Id.Value, "sustituido"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        module.Status.ShouldBe(CommercialStatus.Deprecated);
    }

    [Fact]
    public async Task DeprecateModuleNotFoundFails()
    {
        var modules = Substitute.For<IModuleRepository>();
        modules.GetByIdAsync(Arg.Any<ModuleId>(), Arg.Any<CancellationToken>())
            .Returns((ProductModule?)null);

        var handler = new DeprecateProductModuleCommandHandler(modules, Substitute.For<IAuditRecorder>(), new FixedClock(Now));
        var result = await handler.Handle(new DeprecateProductModuleCommand(
            Guid.CreateVersion7(), "motivo"), CancellationToken.None);

        result.Error.Code.ShouldBe("Modules.NotFound");
    }

    [Fact]
    public async Task RetireModuleSuccessEmitsRetiredEvent()
    {
        var module = NewModule(isCore: false);
        var modules = Substitute.For<IModuleRepository>();
        modules.GetByIdAsync(Arg.Any<ModuleId>(), Arg.Any<CancellationToken>()).Returns(module);

        var handler = new RetireProductModuleCommandHandler(modules, Substitute.For<IOutboxWriter>(), Substitute.For<IAuditRecorder>(), new FixedClock(Now));
        var result = await handler.Handle(new RetireProductModuleCommand(
            module.Id.Value, "fin de comercialización"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        module.Status.ShouldBe(CommercialStatus.Retired);
        module.DomainEvents.ShouldContain(e => e is ModuleRetiredDomainEvent);
    }

    [Fact]
    public async Task RetireModuleWithoutReasonFailsValidation()
    {
        var module = NewModule();
        var modules = Substitute.For<IModuleRepository>();
        modules.GetByIdAsync(Arg.Any<ModuleId>(), Arg.Any<CancellationToken>()).Returns(module);

        var handler = new RetireProductModuleCommandHandler(modules, Substitute.For<IOutboxWriter>(), Substitute.For<IAuditRecorder>(), new FixedClock(Now));
        var result = await handler.Handle(new RetireProductModuleCommand(module.Id.Value, " "), CancellationToken.None);

        result.Error.Code.ShouldBe("Modules.Reason.Required");
    }

    [Fact]
    public async Task QueryHandlersMapAggregatesToResponses()
    {
        var module = NewModule();
        var modules = Substitute.For<IModuleRepository>();
        modules.GetByIdAsync(Arg.Any<ModuleId>(), Arg.Any<CancellationToken>()).Returns(module);
        modules.ListByProductAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns([module]);

        var byId = await new GetModuleByIdQueryHandler(modules)
            .Handle(new GetModuleByIdQuery(module.Id.Value), CancellationToken.None);
        byId.Value!.Code.ShouldBe("facturacion");

        var byProduct = await new ListModulesByProductQueryHandler(modules)
            .Handle(new ListModulesByProductQuery(module.ProductId), CancellationToken.None);
        byId.Value!.Id.ShouldBe(module.Id.Value);
        byProduct.Value.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ModulesApiListByProductMapsCorrectly()
    {
        var module = NewModule();
        var modules = Substitute.For<IModuleRepository>();
        modules.ListByProductAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns([module]);

        var api = new ModulesApi(modules);
        var list = await api.ListModulesByProductAsync(module.ProductId);

        list.ShouldHaveSingleItem();
        list[0].IsCore.ShouldBeFalse();
    }

    private sealed record FixedClock(DateTimeOffset UtcNow) : IClock;
}
