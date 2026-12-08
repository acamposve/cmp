using System.Collections.Concurrent;
using Cmp.Modules.Events.Application;

namespace Cmp.Modules.Events.Infrastructure;

/// <summary>
/// Resolvedor de secretos HMAC en memoria para desarrollo y pruebas (Doc 10 §5.1).
/// En producción se sustituye por el Secret Manager (ISecretVault, Doc 04 §2.2);
/// el contrato ISigningSecretResolver no cambia.
/// </summary>
public sealed class InMemorySigningSecretResolver : ISigningSecretResolver
{
    private readonly ConcurrentDictionary<string, byte[]> _secrets = new();

    public Task<byte[]> ResolveAsync(string keyId, CancellationToken ct = default) =>
        Task.FromResult(_secrets.TryGetValue(keyId, out var secret)
            ? secret
            : throw new InvalidOperationException($"Secreto HMAC '{keyId}' no encontrado en el vault."));

    public Task StoreAsync(string keyId, byte[] secret, CancellationToken ct = default)
    {
        _secrets[keyId] = secret;
        return Task.CompletedTask;
    }
}
