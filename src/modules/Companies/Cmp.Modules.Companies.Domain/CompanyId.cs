using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Companies.Domain;

/// <summary>
/// Identificador del agregado Company (UUID v7, constitution §24.1).
/// </summary>
public sealed record CompanyId(Guid Value)
{
    public static CompanyId New() => new(Guid.CreateVersion7());
}
