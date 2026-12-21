using Cmp.Modules.Privacy.Application;
using Cmp.Modules.Privacy.PublicApi;
using Microsoft.Extensions.DependencyInjection;

namespace Cmp.Modules.Privacy.Infrastructure;

/// <summary>Registro DI del módulo Privacy (Doc 13 §5, Doc 01 §4.1).</summary>
public static class PrivacyModuleExtensions
{
    public static IServiceCollection AddPrivacyModule(this IServiceCollection services)
    {
        services.AddScoped<PrivacyDbContext>();
        services.AddScoped<IConsentRepository, ConsentRepository>();
        services.AddScoped<IDataSubjectRequestRepository, DataSubjectRequestRepository>();
        services.AddScoped<ConsentService>();
        services.AddScoped<DataSubjectRequestService>();
        services.AddScoped<PrivacySlaJob>();
        services.AddScoped<IPrivacyApi, PrivacyApi>();

        // W4-T1 (Doc 13 §4): orquestación de Crypto-Shredding con Identity y
        // verificación de bloqueos legales previa.
        services.AddScoped<ICryptoShreddingOrchestrator, IdentityCryptoShreddingOrchestrator>();
        services.AddScoped<ILegalHoldProvider, IdentityLegalHoldProvider>();

        return services;
    }
}
