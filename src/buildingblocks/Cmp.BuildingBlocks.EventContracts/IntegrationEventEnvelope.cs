using System.Text.Json;
using Cmp.BuildingBlocks.Domain;

namespace Cmp.BuildingBlocks.EventContracts;

/// <summary>
/// Sobre común de todos los eventos de integración de CMP (Doc 10 §2.2, fuente de
/// verdad contracts/events/v1/envelope.v1.json). Es la única estructura estable del
/// sistema de eventos: los payloads evolucionan por evento, el sobre por versión.
/// </summary>
/// <param name="EventId">UUID v7 generado por la aplicación; clave de idempotencia universal (constitution §24.1).</param>
/// <param name="EventType">Tipo canónico del evento, p. ej. "LicenseSuspended" (Doc 10 §2.3).</param>
/// <param name="OccurredAt">Momento del hecho de negocio en UTC ISO 8601 (constitution §23.5); inmutable ante reintentos.</param>
/// <param name="CompanyId">Empresa afectada. Nulo solo para eventos globales de catálogo.</param>
/// <param name="ProductId">Producto al que se dirige o que origina el evento. Nulo para eventos de plataforma.</param>
/// <param name="SchemaVersion">Versión del contrato del evento; cambios incompatibles exigen versión nueva (constitution §24.2).</param>
/// <param name="CorrelationId">Correlación de la operación origen (Doc 09 §6.3).</param>
/// <param name="Priority">Canal de entrega: Normal (outbox) o HighPriorityRevocation (push inmediato).</param>
/// <param name="Payload">Carga útil específica; valida contra &lt;EventType&gt;.v1.json. Sin PII directa (Doc 10 §2.2.1).</param>
/// <remarks>No sellada a propósito: permite la restricción genérica
/// <c>where TEvent : IntegrationEventEnvelope</c> de IEventBus/IEventHandler (Doc 10 §4.3).</remarks>
public record IntegrationEventEnvelope(
    Guid EventId,
    string EventType,
    DateTimeOffset OccurredAtUtc,
    Guid? CompanyId,
    Guid? ProductId,
    string SchemaVersion,
    Guid? CorrelationId,
    EventPriority Priority,
    JsonDocument Payload)
{
    /// <summary>Versión actual del contrato del sobre (Doc 10 §2.2: schemaVersion const "1").</summary>
    public const string CurrentSchemaVersion = "1";
}
