using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Identity.Application;
using Microsoft.Extensions.Logging;

namespace Cmp.Modules.Identity.Infrastructure;

/// <summary>
/// Rutas del secreto break-glass en el Secret Manager (Doc 04 §4.4): la
/// contraseña de emergencia se divide en dos mitades custodiadas por custodios
/// distintos; ninguna mitad es útil por sí sola.
/// </summary>
public static class BreakGlassPaths
{
    /// <summary>Primera mitad del secreto (custodio 1).</summary>
    public const string Half1 = "cmp/identity/break-glass/half-1";

    /// <summary>Segunda mitad del secreto (custodio 2).</summary>
    public const string Half2 = "cmp/identity/break-glass/half-2";

    /// <summary>Hash Argon2id (formato PHC) del secreto ensamblado.</summary>
    public const string PasswordHash = "cmp/identity/break-glass/password-hash";

    /// <summary>Flag: el secreto fue usado y DEBE rotarse antes del próximo uso (Doc 04 §4.4).</summary>
    public const string RequiresRotation = "cmp/identity/break-glass/requires-rotation";
}

/// <summary>
/// Servicio break-glass (Doc 04 §4.4): ensambla las dos mitades del secreto
/// exclusivamente en memoria, verifica contra el hash Argon2id custodiado,
/// emite una alerta crítica obligatoria y exige rotación tras cada uso: un uso
/// sin rotación posterior hace fallar el siguiente login de emergencia.
/// </summary>
public sealed partial class BreakGlassService(
    ISecretVault vault,
    IPasswordHasher hasher,
    ILogger<BreakGlassService> logger)
{
    [LoggerMessage(Level = LogLevel.Critical, Message = "Break-glass rechazado: {Reason}. Se requiere rotación del secreto dual.")]
    private partial void LogRejected(string reason);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Break-glass: intento de acceso con secreto dual INCORRECTO. Alerta de seguridad obligatoria.")]
    private partial void LogWrongSecret();

    [LoggerMessage(Level = LogLevel.Critical, Message = "BREAK-GLASS USADO: acceso de emergencia a la plataforma. Alerta crítica emitida; el secreto debe rotarse inmediatamente.")]
    private partial void LogUsed();

    public async Task<bool> TryLoginAsync(string half1, string half2, CancellationToken ct = default)
    {
        var storedHashBytes = await vault.GetSecretAsync(BreakGlassPaths.PasswordHash, ct);
        var requiresRotation = await vault.GetSecretAsync(BreakGlassPaths.RequiresRotation, ct);

        // Un uso sin rotación posterior bloquea el siguiente acceso (Doc 04 §4.4).
        var mustRotate = requiresRotation is not null && requiresRotation.Length > 0;
        if (storedHashBytes is null || mustRotate)
        {
            LogRejected(mustRotate ? "secreto usado sin rotar" : "secreto no inicializado");
            return false;
        }

        var storedHash = System.Text.Encoding.UTF8.GetString(storedHashBytes);
        var assembled = Assemble(half1, half2);
        var valid = hasher.Verify(assembled, storedHash);

        if (!valid)
        {
            LogWrongSecret();
            return false;
        }

        // Uso exitoso: alerta crítica obligatoria + exigir rotación (Doc 04 §4.4).
        LogUsed();
        await vault.SetSecretAsync(BreakGlassPaths.RequiresRotation, [1], ct);
        return true;
    }

    /// <summary>Rota el secreto dual: nuevas mitades + hash del ensamblado; limpia el flag de rotación.</summary>
    public async Task RotateAsync(string newHalf1, string newHalf2, CancellationToken ct = default)
    {
        var assembled = Assemble(newHalf1, newHalf2);
        await vault.SetSecretAsync(BreakGlassPaths.Half1, System.Text.Encoding.UTF8.GetBytes(newHalf1), ct);
        await vault.SetSecretAsync(BreakGlassPaths.Half2, System.Text.Encoding.UTF8.GetBytes(newHalf2), ct);
        await vault.SetSecretAsync(BreakGlassPaths.PasswordHash, System.Text.Encoding.UTF8.GetBytes(hasher.Hash(assembled)), ct);
        await vault.SetSecretAsync(BreakGlassPaths.RequiresRotation, [], ct);
    }

    /// <summary>Ensambla las mitades en memoria (Doc 04 §4.4): ninguna mitad es útil por sí sola.</summary>
    private static string Assemble(string half1, string half2)
    {
        if (string.IsNullOrWhiteSpace(half1) || string.IsNullOrWhiteSpace(half2))
        {
            throw new ArgumentException("Ambas mitades del secreto break-glass son obligatorias.");
        }

        return string.Concat(half1, half2);
    }
}
