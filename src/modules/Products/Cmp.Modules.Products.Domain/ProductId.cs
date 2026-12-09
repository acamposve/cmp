using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Products.Domain;

/// <summary>
/// Identificador del agregado Product (UUID v7 inmutable, constitution §24.1, Doc 06 §2.1).
/// Nunca se recicla ni se reutiliza: un relanzamiento comercial crea una nueva entrada.
/// </summary>
public sealed record ProductId(Guid Value)
{
    public static ProductId New() => new(Guid.CreateVersion7());

    public static ProductId From(Guid value) => new(value);
}
