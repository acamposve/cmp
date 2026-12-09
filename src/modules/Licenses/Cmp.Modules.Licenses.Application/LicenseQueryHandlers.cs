using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Licenses.Domain;
using Cmp.Modules.Licenses.PublicApi;

namespace Cmp.Modules.Licenses.Application;

/// <summary>Mapeo agregado → DTO (Doc 01 §4.5).</summary>
public static class LicenseResponseMapper
{
    public static LicenseResponse Map(this License l) => new(
        l.Id.Value,
        l.CompanyId,
        l.SubscriptionId,
        l.ProductId,
        l.Status.ToString(),
        l.IssuedAt,
        l.SuspendedAt,
        l.RevokedAt,
        l.SuspensionReason);

    public static LicenseSummaryDto MapToSummary(this License l) => new(
        l.Id.Value,
        l.CompanyId,
        l.SubscriptionId,
        l.ProductId,
        l.Status.ToString(),
        l.IssuedAt,
        l.SuspendedAt,
        l.RevokedAt);
}

public sealed class GetLicenseByIdQueryHandler(ILicenseRepository licenses)
    : IQueryHandler<GetLicenseByIdQuery, LicenseResponse?>
{
    public async Task<Result<LicenseResponse?>> Handle(GetLicenseByIdQuery query, CancellationToken cancellationToken) =>
        Result.Success((await licenses.GetByIdAsync(LicenseId.From(query.LicenseId), cancellationToken))?.Map());
}

public sealed class ListLicensesQueryHandler(ILicenseRepository licenses)
    : IQueryHandler<ListLicensesQuery, IReadOnlyList<LicenseResponse>>
{
    public async Task<Result<IReadOnlyList<LicenseResponse>>> Handle(ListLicensesQuery query, CancellationToken cancellationToken)
    {
        var list = query.CompanyId is { } companyId
            ? await licenses.ListByCompanyAsync(companyId, cancellationToken)
            : await licenses.ListAllAsync(cancellationToken);

        return Result.Success((IReadOnlyList<LicenseResponse>)list.Select(l => l.Map()).ToList());
    }
}

/// <summary>Estado de licencia por empresa y producto (endpoint M2M /status, Doc 07 §6.3).</summary>
public sealed record GetLicenseByCompanyAndProductQuery(Guid CompanyId, Guid ProductId) : IQuery<LicenseResponse?>;

public sealed class GetLicenseByCompanyAndProductQueryHandler(ILicenseRepository licenses)
    : IQueryHandler<GetLicenseByCompanyAndProductQuery, LicenseResponse?>
{
    public async Task<Result<LicenseResponse?>> Handle(
        GetLicenseByCompanyAndProductQuery query, CancellationToken cancellationToken)
    {
        var license = await licenses.GetActiveByCompanyAndProductAsync(query.CompanyId, query.ProductId, cancellationToken);
        return Result.Success(license?.Map());
    }
}
