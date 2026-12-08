using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Authorization.Domain;

namespace Cmp.Modules.Authorization.Application.Handlers;

/// <summary>Lista roles visibles para la empresa: estándar + personalizados propios (Doc 05 §5.2).</summary>
public sealed class ListRolesQueryHandler(IRoleRepository roles) : IQueryHandler<ListRolesQuery, IReadOnlyList<RoleSummary>>
{
    public async Task<Result<IReadOnlyList<RoleSummary>>> Handle(ListRolesQuery query, CancellationToken cancellationToken)
    {
        var all = await roles.ListForCompanyAsync(query.CompanyId, cancellationToken);
        var summaries = all.Select(r => new RoleSummary(
            r.Id.Value,
            r.CompanyId,
            r.Name.Value,
            r.IsStandard,
            r.Permissions.Select(p => p.Permission.Value).ToList())).ToList();

        return Result.Success<IReadOnlyList<RoleSummary>>(summaries);
    }
}

/// <summary>Permisos efectivos de una membresía para un producto (Doc 05 §5.1).</summary>
public sealed class GetEffectivePermissionsQueryHandler(
    IAuthorizationEvaluationService evaluation) : IQueryHandler<GetEffectivePermissionsQuery, IReadOnlySet<PermissionKey>>
{
    public async Task<Result<IReadOnlySet<PermissionKey>>> Handle(GetEffectivePermissionsQuery query, CancellationToken cancellationToken)
    {
        var effective = await evaluation.GetEffectivePermissionsAsync(query.MembershipId, query.ProductId, cancellationToken);
        return Result.Success(effective);
    }
}
