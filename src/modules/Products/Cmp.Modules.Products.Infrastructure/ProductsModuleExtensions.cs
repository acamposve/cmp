using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Products.Application;
using Cmp.Modules.Products.Domain;
using Cmp.Modules.Products.PublicApi;
using Microsoft.Extensions.DependencyInjection;

namespace Cmp.Modules.Products.Infrastructure;

/// <summary>Registro DI del módulo Products (Doc 01 §4.1).</summary>
public static class ProductsModuleExtensions
{
    public static IServiceCollection AddProductsModule(this IServiceCollection services)
    {
        services.AddScoped<ProductsDbContext>();
        services.AddScoped<IProductRepository, ProductRepository>();
        services.AddScoped<IProductCapabilityRepository, ProductCapabilityRepository>();
        services.AddScoped<IProductsApi, ProductsApi>();

        // ==== Handlers de comandos (Doc 01 §4.3) ====
        services.AddScoped<ICommandHandler<RegisterProductCommand, Guid>, RegisterProductCommandHandler>();
        services.AddScoped<ICommandHandler<UpdateProductCommand>, UpdateProductCommandHandler>();
        services.AddScoped<ICommandHandler<DeprecateProductCommand>, DeprecateProductCommandHandler>();
        services.AddScoped<ICommandHandler<RetireProductCommand>, RetireProductCommandHandler>();
        services.AddScoped<ICommandHandler<RegisterCapabilityCommand, Guid>, RegisterCapabilityCommandHandler>();
        services.AddScoped<ICommandHandler<ApproveCapabilityCommand>, ApproveCapabilityCommandHandler>();
        services.AddScoped<ICommandHandler<RejectCapabilityCommand>, RejectCapabilityCommandHandler>();

        // ==== Handlers de consultas ====
        services.AddScoped<IQueryHandler<GetProductByIdQuery, ProductResponse?>, GetProductByIdQueryHandler>();
        services.AddScoped<IQueryHandler<GetProductByCodeQuery, ProductResponse?>, GetProductByCodeQueryHandler>();
        services.AddScoped<IQueryHandler<ListActiveProductsQuery, IReadOnlyList<ProductResponse>>, ListActiveProductsQueryHandler>();
        services.AddScoped<IQueryHandler<ListCapabilitiesQuery, IReadOnlyList<CapabilityResponse>>, ListCapabilitiesQueryHandler>();

        return services;
    }
}
