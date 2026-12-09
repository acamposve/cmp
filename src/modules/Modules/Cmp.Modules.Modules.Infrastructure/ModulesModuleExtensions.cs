using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Modules.Application;
using Cmp.Modules.Modules.PublicApi;
using Microsoft.Extensions.DependencyInjection;

namespace Cmp.Modules.Modules.Infrastructure;

/// <summary>Registro DI del módulo Modules (Doc 01 §4.1).</summary>
public static class ModulesModuleExtensions
{
    public static IServiceCollection AddModulesModule(this IServiceCollection services)
    {
        services.AddScoped<ModulesDbContext>();
        services.AddScoped<IModuleRepository, ModuleRepository>();
        services.AddScoped<IModulesApi, ModulesApi>();

        // ==== Handlers de comandos (Doc 01 §4.3) ====
        services.AddScoped<ICommandHandler<RegisterProductModuleCommand, Guid>, RegisterProductModuleCommandHandler>();
        services.AddScoped<ICommandHandler<UpdateProductModuleCommand>, UpdateProductModuleCommandHandler>();
        services.AddScoped<ICommandHandler<DeprecateProductModuleCommand>, DeprecateProductModuleCommandHandler>();
        services.AddScoped<ICommandHandler<RetireProductModuleCommand>, RetireProductModuleCommandHandler>();

        // ==== Handlers de consultas ====
        services.AddScoped<IQueryHandler<GetModuleByIdQuery, ModuleResponse?>, GetModuleByIdQueryHandler>();
        services.AddScoped<IQueryHandler<ListModulesByProductQuery, IReadOnlyList<ModuleResponse>>, ListModulesByProductQueryHandler>();

        return services;
    }
}
