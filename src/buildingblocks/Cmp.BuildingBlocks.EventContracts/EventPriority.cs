namespace Cmp.BuildingBlocks.EventContracts;

/// <summary>
/// Canal de entrega del evento (Doc 10 §2.2, propiedad priority).
/// </summary>
public enum EventPriority
{
    /// <summary>Outbox con backoff exponencial (Doc 10 §5.4).</summary>
    Normal,

    /// <summary>Push Revocation inmediato con timeout de 5 s (constitution §11.8, Doc 10 §5.4).</summary>
    HighPriorityRevocation
}
