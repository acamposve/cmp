namespace Cmp.Modules.Products.Domain;

/// <summary>
/// Estado comercial de un producto del catálogo (Doc 06 §3.1): Active | Deprecated |
/// Retired. La transición a Retired es irreversible (un relanzamiento crea una nueva
/// entrada de catálogo, Doc 06 §3.1).
/// </summary>
public enum CommercialStatus
{
    Active,
    Deprecated,
    Retired,
}
