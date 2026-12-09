using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Modules.Domain;

/// <summary>
/// Identificador del agregado ProductModule (UUID v7 inmutable, constitution §24.1, Doc 06 §2.2).
/// </summary>
public sealed record ModuleId(Guid Value)
{
    public static ModuleId New() => new(Guid.CreateVersion7());

    public static ModuleId From(Guid value) => new(value);
}
