namespace Cmp.Modules.Privacy.Application;

/// <summary>
/// Reloj del módulo Privacy alineado con la precisión de PostgreSQL: timestamptz
/// almacena microsegundos y .NET ticks de 100 ns. Truncar al microsegundo evita
/// que la respuesta del alta (GrantedAt, SubmittedAt, DueAt...) difiera del valor
/// persistido y luego releído (evidencia de consentimiento, constitution §16.2).
/// </summary>
internal static class PrivacyClock
{
    private const long TicksPerMicrosecond = TimeSpan.TicksPerMillisecond / 1000;

    public static DateTimeOffset GetUtcNowMicros(this TimeProvider clock)
    {
        var now = clock.GetUtcNow();
        return now.AddTicks(-(now.Ticks % TicksPerMicrosecond));
    }
}
