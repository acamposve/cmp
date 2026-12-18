using Cmp.Modules.Integrations.Application;
using Cmp.Modules.Integrations.PublicApi;
using Microsoft.Extensions.DependencyInjection;

namespace Cmp.Modules.Integrations.Infrastructure;

/// <summary>Registro DI del módulo Integrations (Doc 01 §4.1, Doc 09 §6).</summary>
public static class IntegrationsModuleExtensions
{
    public static IServiceCollection AddIntegrationsModule(this IServiceCollection services)
    {
        services.AddOptions<IntegrationsOptions>()
            .BindConfiguration(IntegrationsOptions.SectionName);

        services.AddScoped<IntegrationsDbContext>();
        services.AddScoped<IM2mCredentialRepository, M2mCredentialRepository>();
        services.AddScoped<IProductCapabilityApprovalRepository, ProductCapabilityApprovalRepository>();
        services.AddScoped<ISyncDigestStateRepository, SyncDigestStateRepository>();
        services.AddScoped<IIntegrationsApi, IntegrationsApi>();

        // W3-T6: ciclo de vida de credenciales M2M y token opaco (Doc 09 §2–4).
        services.AddSingleton<InMemoryM2mTokenStore>();
        services.AddSingleton<IM2mTokenStore>(sp => sp.GetRequiredService<InMemoryM2mTokenStore>());
        services.AddScoped<M2mCredentialService>();
        services.AddScoped<M2mTokenService>();
        services.AddScoped<CredentialRotationSweeper>();

        // W3-T7: Sync Digest de estado (Doc 09 §5).
        services.AddScoped<SyncDigestService>();

        return services;
    }
}
