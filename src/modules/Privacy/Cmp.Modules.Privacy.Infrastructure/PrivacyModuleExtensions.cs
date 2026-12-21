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
        services.AddScoped<ILegalHoldRepository, LegalHoldRepository>();
        services.AddScoped<IShreddingExecutionRepository, ShreddingExecutionRepository>();
        services.AddScoped<ConsentService>();
        services.AddScoped<DataSubjectRequestService>();
        services.AddScoped<LegalHoldService>();
        services.AddScoped<CryptoShreddingVerificationJob>();
        services.AddScoped<PrivacySlaJob>();
        services.AddScoped<IPrivacyApi, PrivacyApi>();

        // W4-T1/W4-T2 (Doc 13 §4): orquestación de Crypto-Shredding con Identity y
        // verificación compuesta de bloqueos legales previa (registro + representante único).
        services.AddScoped<ICryptoShreddingOrchestrator, IdentityCryptoShreddingOrchestrator>();
        services.AddScoped<ILegalHoldProvider, CompositeLegalHoldProvider>();

        return services;
    }
}
