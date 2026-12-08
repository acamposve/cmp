using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Companies.Application;
using Cmp.Modules.Companies.Domain;
using Cmp.Modules.Companies.PublicApi;
using Microsoft.Extensions.DependencyInjection;

namespace Cmp.Modules.Companies.Infrastructure;

/// <summary>
/// Registro DI del módulo Companies (Doc 01 §4.4): el host de composición llama a
/// AddCompaniesModule() y MapCompaniesEndpoints(). Sin lógica de negocio aquí.
/// </summary>
public static class CompaniesModuleExtensions
{
    public static IServiceCollection AddCompaniesModule(this IServiceCollection services)
    {
        // ==== Contrato público en memoria (Doc 01 §4.2) ====
        services.AddScoped<ICompaniesApi, CompaniesApi>();

        // ==== Repositorios ====
        services.AddScoped<ICompanyRepository, CompanyRepository>();

        // ==== Handlers de MediatR ====
        services.AddScoped<ICommandHandler<RegisterCompanyCommand, Guid>, RegisterCompanyCommandHandler>();
        services.AddScoped<ICommandHandler<UpdateCompanyProfileCommand>, UpdateCompanyProfileCommandHandler>();
        services.AddScoped<ICommandHandler<SuspendCompanyForDelinquencyCommand>, SuspendCompanyForDelinquencyCommandHandler>();
        services.AddScoped<ICommandHandler<ReactivateCompanyFromDelinquencyCommand>, ReactivateCompanyFromDelinquencyCommandHandler>();
        services.AddScoped<ICommandHandler<DeactivateCompanyCommand>, DeactivateCompanyCommandHandler>();
        services.AddScoped<ICommandHandler<AdministrativelyReactivateCompanyCommand>, AdministrativelyReactivateCompanyCommandHandler>();
        services.AddScoped<IQueryHandler<GetCompanyByIdQuery, CompanyResponse>, GetCompanyByIdQueryHandler>();
        services.AddScoped<IQueryHandler<ListCompaniesQuery, IReadOnlyList<CompanyResponse>>, ListCompaniesQueryHandler>();

        return services;
    }
}
