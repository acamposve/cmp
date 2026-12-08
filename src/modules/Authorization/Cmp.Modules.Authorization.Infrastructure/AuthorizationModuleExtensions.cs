using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Authorization.Application;
using Cmp.Modules.Authorization.Application.Handlers;
using Cmp.Modules.Authorization.Domain;
using Cmp.Modules.Authorization.PublicApi;

using Microsoft.Extensions.DependencyInjection;

namespace Cmp.Modules.Authorization.Infrastructure;

/// <summary>
/// Registro de servicios del módulo Authorization (Doc 01 §4.1). El host de
/// composición invoca AddAuthorizationModule() y MapAuthorizationEndpoints().
/// Sin lógica de negocio aquí.
/// </summary>
public static class AuthorizationModuleExtensions
{
    public static IServiceCollection AddAuthorizationModule(this IServiceCollection services)
    {
        // ==== Puertos ====
        services.AddSingleton<IContractedCapabilitiesProvider, UnlimitedContractedCapabilitiesProvider>();

        // ==== Evaluación central + contrato público ====
        services.AddScoped<IAuthorizationEvaluationService, AuthorizationEvaluationService>();
        services.AddScoped<IAuthorizationApi, AuthorizationApi>();

        // ==== Repositorios ====
        services.AddScoped<IRoleRepository, RoleRepository>();
        services.AddScoped<IMembershipProductRoleRepository, MembershipProductRoleRepository>();
        services.AddScoped<IMembershipPermissionOverrideRepository, MembershipPermissionOverrideRepository>();

        // ==== Handlers de MediatR ====
        services.AddScoped<ICommandHandler<CreateCustomRoleCommand, CreateCustomRoleResponse>, CreateCustomRoleCommandHandler>();
        services.AddScoped<ICommandHandler<UpdateCustomRoleCommand>, UpdateCustomRoleCommandHandler>();
        services.AddScoped<ICommandHandler<DeleteCustomRoleCommand>, DeleteCustomRoleCommandHandler>();
        services.AddScoped<ICommandHandler<AssignMembershipProductRoleCommand>, AssignMembershipProductRoleCommandHandler>();
        services.AddScoped<ICommandHandler<AddPermissionOverrideCommand, AddPermissionOverrideResponse>, AddPermissionOverrideCommandHandler>();
        services.AddScoped<ICommandHandler<RevokePermissionOverrideCommand>, RevokePermissionOverrideCommandHandler>();
        services.AddScoped<IQueryHandler<ListRolesQuery, IReadOnlyList<RoleSummary>>, ListRolesQueryHandler>();
        services.AddScoped<IQueryHandler<GetEffectivePermissionsQuery, IReadOnlySet<PermissionKey>>, GetEffectivePermissionsQueryHandler>();

        return services;
    }
}
