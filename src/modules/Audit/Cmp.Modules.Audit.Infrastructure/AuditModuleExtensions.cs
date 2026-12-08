using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Audit.Application;
using Cmp.Modules.Audit.PublicApi;
using Microsoft.Extensions.DependencyInjection;

namespace Cmp.Modules.Audit.Infrastructure;

/// <summary>
/// Registro DI del módulo Audit (Doc 01 §4.4): el host de composición llama a
/// AddAuditModule() y MapAuditEndpoints(). Sin lógica de negocio aquí.
/// </summary>
public static class AuditModuleExtensions
{
    public static IServiceCollection AddAuditModule(this IServiceCollection services)
    {
        // ==== Contrato público (Doc 11 §6.1) ====
        services.AddScoped<IAuditApi, AuditApi>();

        // ==== Puerto transversal para los demás módulos (Doc 01 §4.4) ====
        services.AddScoped<Cmp.BuildingBlocks.Application.IAuditRecorder, BuildingBlocksAuditRecorder>();

        // ==== Repositorios (Doc 11 §2.4, §6.1) ====
        services.AddScoped<IAuditEntryWriter, AuditEntryWriter>();
        services.AddScoped<IAuditEntryReader, AuditEntryReader>();

        // ==== Handlers de MediatR ====
        services.AddScoped<ICommandHandler<RecordAuditEntryCommand>, RecordAuditEntryCommandHandler>();
        services.AddScoped<IQueryHandler<QueryAuditEntriesQuery, AuditQueryResult>, QueryAuditEntriesQueryHandler>();
        services.AddScoped<IQueryHandler<VerifyAuditChainQuery, ChainVerificationResult>, VerifyAuditChainQueryHandler>();

        // ==== Jobs (Doc 11 §4.3) ====
        services.AddScoped<AuditChainVerificationJob>();
        services.AddSingleton<AuditPartitionManager>();

        return services;
    }
}
