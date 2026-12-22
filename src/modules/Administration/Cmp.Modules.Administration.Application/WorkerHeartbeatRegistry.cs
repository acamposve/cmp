using System.Collections.Concurrent;
using Cmp.Modules.Administration.PublicApi;

namespace Cmp.Modules.Administration.Application;

/// <summary>
/// Registro en memoria de latidos del Worker (Doc 15 §2.3 + §4): cada instancia del
/// Worker reporta su latido periódico; el dashboard lo consulta (prueba I24). La
/// implementación por defecto es el registro en memoria del proceso; en despliegue
/// multi-instancia el latido se publica por el canal de observabilidad (OTel).
/// </summary>
public sealed class WorkerHeartbeatRegistry : IWorkerHealthProvider
{
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _heartbeats = new();
    private readonly TimeProvider _timeProvider;

    /// <summary>Una instancia se considera activa con latido ≤ 5 minutos (Doc 15 §2.3).</summary>
    public static readonly TimeSpan ActiveWindow = TimeSpan.FromMinutes(5);

    public WorkerHeartbeatRegistry(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    /// <summary>Registra el latido de una instancia del Worker (idempotente).</summary>
    public void RecordHeartbeat(Guid instanceId)
    {
        _heartbeats[instanceId] = _timeProvider.GetUtcNow();
    }

    /// <summary>Elimina el registro de una instancia (apagado ordenado).</summary>
    public bool RemoveHeartbeat(Guid instanceId) => _heartbeats.TryRemove(instanceId, out _);

    public Task<WorkerHealthDto> GetHealthAsync(CancellationToken ct = default)
    {
        var now = _timeProvider.GetUtcNow();
        var active = _heartbeats
            .Where(kvp => now - kvp.Value <= ActiveWindow)
            .ToList();

        var lastHeartbeat = active.Count == 0
            ? default
            : active.Max(kvp => kvp.Value);

        return Task.FromResult(new WorkerHealthDto(
            ActiveInstances: active.Count,
            RunningJobs: 0,
            IsHealthy: active.Count > 0,
            LastHeartbeatUtc: lastHeartbeat));
    }
}
