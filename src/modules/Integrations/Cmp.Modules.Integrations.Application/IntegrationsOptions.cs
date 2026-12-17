namespace Cmp.Modules.Integrations.Application;

/// <summary>
/// Opciones del módulo Integrations (Doc 09 §3.3): ventana de coexistencia por
/// defecto de la rotación de secretos M2M y vida del token M2M opaco.
/// </summary>
public sealed class IntegrationsOptions
{
    public const string SectionName = "Integrations";

    /// <summary>Ventana de coexistencia por defecto en la rotación (Doc 09 §3.3: 72 h).</summary>
    public int DefaultGraceHours { get; set; } = 72;

    /// <summary>Vida del token M2M opaco (Doc 09 §4.2: 10 min).</summary>
    public int M2mTokenLifetimeMinutes { get; set; } = 10;
}
