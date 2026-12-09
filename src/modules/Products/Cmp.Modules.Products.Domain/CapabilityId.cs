using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Products.Domain;

/// <summary>
/// Identificador del agregado ProductCapability (UUID v7 inmutable, constitution §24.1).
/// </summary>
public sealed record CapabilityId(Guid Value)
{
    public static CapabilityId New() => new(Guid.CreateVersion7());

    public static CapabilityId From(Guid value) => new(value);
}
