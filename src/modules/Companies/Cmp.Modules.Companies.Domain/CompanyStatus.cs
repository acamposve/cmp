namespace Cmp.Modules.Companies.Domain;

/// <summary>
/// Estados comerciales de una empresa (Doc 03 §2.2). La baja (<see cref="Deactivated"/>)
/// es lógica e irreversible por vía comercial: solo reactivación administrativa excepcional.
/// </summary>
public enum CompanyStatus
{
    /// <summary>Operando normalmente.</summary>
    Active = 1,

    /// <summary>Suspendida por mora (2+ facturas vencidas, Doc 03 §2.2).</summary>
    Suspended = 2,

    /// <summary>Baja lógica administrativa; sin operaciones comerciales (Doc 03 §2.2).</summary>
    Deactivated = 3
}
