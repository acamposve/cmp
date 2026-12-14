using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Licenses.Application;
using Cmp.Modules.Licenses.Domain;
using Cmp.Modules.Licenses.PublicApi;
using Microsoft.Extensions.DependencyInjection;

namespace Cmp.Modules.Licenses.Infrastructure;

/// <summary>Registro DI del módulo Licenses (Doc 01 §4.1).</summary>
public static class LicensesModuleExtensions
{
    public static IServiceCollection AddLicensesModule(this IServiceCollection services)
    {
        services.AddScoped<LicensesDbContext>();
        services.AddScoped<ILicenseRepository, LicenseRepository>();
        services.AddScoped<ILicenseLeaseSigner, Es256LicenseLeaseSigner>();
        services.AddScoped<ILicensesApi, LicensesApi>();

        // ==== Handlers de comandos ====
        services.AddScoped<ICommandHandler<IssueLicenseCommand, Guid>, IssueLicenseCommandHandler>();
        services.AddScoped<ICommandHandler<SuspendLicenseCommand>, SuspendLicenseCommandHandler>();
        services.AddScoped<ICommandHandler<SuspendLicensesByCompanyCommand>, SuspendLicensesByCompanyCommandHandler>();
        services.AddScoped<ICommandHandler<ReactivateLicensesByCompanyCommand>, ReactivateLicensesByCompanyCommandHandler>();
        services.AddScoped<ICommandHandler<RevokeLicenseCommand>, RevokeLicenseCommandHandler>();
        services.AddScoped<ICommandHandler<IssueSignedLeaseCommand, SignedLicenseLeaseDto>, IssueSignedLeaseCommandHandler>();

        // ==== Jobs de ciclo de vida (Doc 07 §3.2 paso 3) ====
        services.AddScoped<LicenseExpirationJob>();

        // ==== Handlers de consultas ====
        services.AddScoped<IQueryHandler<GetLicenseByIdQuery, LicenseResponse?>, GetLicenseByIdQueryHandler>();
        services.AddScoped<IQueryHandler<ListLicensesQuery, IReadOnlyList<LicenseResponse>>, ListLicensesQueryHandler>();
        services.AddScoped<IQueryHandler<GetLicenseByCompanyAndProductQuery, LicenseResponse?>, GetLicenseByCompanyAndProductQueryHandler>();

        return services;
    }
}
