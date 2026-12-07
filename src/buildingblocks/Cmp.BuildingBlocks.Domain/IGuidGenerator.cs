namespace Cmp.BuildingBlocks.Domain;

/// <summary>
/// Abstracción de generación de identificadores (constitution §24.1: UUID v7 para
/// identificadores internos y públicos, generados en aplicación).
/// </summary>
public interface IGuidGenerator
{
    /// <summary>Genera un UUID v7 nuevo, ordenable por tiempo.</summary>
    Guid NewGuid();
}

/// <summary>
/// Generador UUID v7 nativo de .NET (constitution §24.1, Doc 01 §3.2).
/// <see cref="Guid.CreateVersion7"/> produce identificadores ordenables cronológicamente
/// con 74 bits de aleatoriedad, generados en aplicación y no reutilizables.
/// </summary>
public sealed class UuidV7Generator : IGuidGenerator
{
    public static readonly UuidV7Generator Instance = new();

    public Guid NewGuid() => Guid.CreateVersion7();
}
