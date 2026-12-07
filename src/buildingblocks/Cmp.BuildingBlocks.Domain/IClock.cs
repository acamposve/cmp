namespace Cmp.BuildingBlocks.Domain;

/// <summary>
/// Abstracción de reloj para timestamps estrictamente UTC (constitution §23.5).
/// Permite sustituir el tiempo en pruebas unitarias sin depender de DateTime.UtcNow.
/// </summary>
public interface IClock
{
    /// <summary>Momento actual en UTC.</summary>
    DateTimeOffset UtcNow { get; }
}

/// <summary>
/// Implementación de producción sobre <see cref="TimeProvider"/> (.NET 8+),
/// garantizando que todo timestamp del sistema sea UTC (constitution §23.5, §24.1).
/// </summary>
public sealed class SystemClock : IClock
{
    public static readonly SystemClock Instance = new();

    private readonly TimeProvider _timeProvider;

    public SystemClock() : this(TimeProvider.System)
    {
    }

    public SystemClock(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    public DateTimeOffset UtcNow => _timeProvider.GetUtcNow();
}
