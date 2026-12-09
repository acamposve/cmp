namespace Cmp.Modules.Modules.Domain;

/// <summary>
/// Estado comercial de un módulo del catálogo (Doc 06 §3.1). Copia local del enum
/// del catálogo: los dominios de módulos distintos no se referencian entre sí
/// (playbook regla 4). La transición Active → Retired es irreversible (Doc 06 §3.1).
/// </summary>
public enum CommercialStatus
{
    Active,
    Deprecated,
    Retired,
}
