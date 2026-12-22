using Cmp.Modules.Administration.Application;
using Cmp.Modules.Administration.Infrastructure;
using Cmp.Modules.Administration.PublicApi;
using Microsoft.Extensions.DependencyInjection;

namespace Cmp.Modules.Administration.Infrastructure;

/// <summary>
/// Registro DI del módulo Administration (Doc 15 §5.2). El host registra el
/// adaptador real de IDashboardCounterSource (composición de los contratos
/// públicos de los demás módulos, Doc 01 §4.2/§4.5) y llama a
/// AddAdministrationModule.
/// </summary>
public static class AdministrationModuleExtensions
{
    public static IServiceCollection AddAdministrationModule(this IServiceCollection services)
    {
        services.AddScoped<DashboardService>();
        services.AddScoped<IAdministrationApi, AdministrationApi>();

        // Registro de latidos del Worker (Doc 15 §2.3): singleton en memoria;
        // el Worker reporta su latido y el dashboard lo consulta (prueba I24).
        services.AddSingleton<WorkerHeartbeatRegistry>();
        services.AddSingleton<IWorkerHealthProvider>(sp => sp.GetRequiredService<WorkerHeartbeatRegistry>());

        return services;
    }
}
