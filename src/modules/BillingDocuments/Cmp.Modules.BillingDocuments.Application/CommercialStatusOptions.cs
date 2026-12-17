namespace Cmp.Modules.BillingDocuments.Application;

/// <summary>
/// Opciones del motor de estado comercial (constitution §23.5): la Zona Horaria
/// Comercial Oficial es configurable a nivel de plataforma y única para toda la
/// evaluación; la persistencia permanece en UTC.
/// </summary>
public sealed class CommercialStatusOptions
{
    public const string SectionName = "CommercialStatus";

    public string CommercialTimeZoneId { get; set; } = "America/Montevideo";
}
