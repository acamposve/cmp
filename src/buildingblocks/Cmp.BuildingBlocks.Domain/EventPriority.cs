namespace Cmp.BuildingBlocks.Domain;

/// <summary>
/// Canal de entrega del evento (Doc 10 §2.2, propiedad priority).
/// Vive en BuildingBlocks.Domain para que los dominios de módulo puedan
/// tipar sus agregados sin depender de EventContracts (frontera Doc 01 §5.1).
/// </summary>
public enum EventPriority
{
    /// <summary>Outbox con backoff exponencial (Doc 10 §5.4).</summary>
    Normal,

    /// <summary>Push Revocation inmediato con timeout de 5 s (constitution §11.8, Doc 10 §5.4).</summary>
    HighPriorityRevocation
}
