using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Licenses.PublicApi;

namespace Cmp.Modules.Licenses.Application;

/// <summary>Emisión de licencia activa (pago confirmado, constitution §8.2).</summary>
public sealed record IssueLicenseCommand(Guid CompanyId, Guid SubscriptionId, Guid ProductId) : ICommand<Guid>;

/// <summary>Suspensión por mora confirmada (constitution §10.2, Push Revocation §11.8).</summary>
public sealed record SuspendLicenseCommand(Guid LicenseId, string Reason) : ICommand;

/// <summary>Suspensión de todas las licencias Active de la empresa (constitution §10.2).</summary>
public sealed record SuspendLicensesByCompanyCommand(Guid CompanyId, string Reason) : ICommand;

/// <summary>Reactivación de licencias suspendidas (constitution §10.3).</summary>
public sealed record ReactivateLicensesByCompanyCommand(Guid CompanyId) : ICommand;

/// <summary>Revocación definitiva (constitution §11.8 Push Revocation).</summary>
public sealed record RevokeLicenseCommand(Guid LicenseId, string Reason) : ICommand;

/// <summary>Emisión de Signed License Lease ES256 de 72 h (constitution §11.7).</summary>
public sealed record IssueSignedLeaseCommand(Guid CompanyId, Guid ProductId) : ICommand<SignedLicenseLeaseDto>;

public sealed record LicenseResponse(
    Guid Id,
    Guid CompanyId,
    Guid SubscriptionId,
    Guid ProductId,
    string Status,
    DateTimeOffset IssuedAt,
    DateTimeOffset? SuspendedAt,
    DateTimeOffset? RevokedAt,
    string? SuspensionReason);

public sealed record GetLicenseByIdQuery(Guid LicenseId) : IQuery<LicenseResponse?>;

public sealed record ListLicensesQuery(Guid? CompanyId) : IQuery<IReadOnlyList<LicenseResponse>>;
