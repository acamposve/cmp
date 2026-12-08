using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Identity.Domain;

namespace Cmp.Modules.Identity.Application.Handlers;

/// <summary>
/// Login de emergencia break-glass (Doc 04 §4.4): ensambla el secreto dual
/// exclusivamente en memoria, emite alerta crítica obligatoria y exige rotación
/// tras cada uso. La verificación vive en Infrastructure (BreakGlassService).
/// </summary>
public sealed class BreakGlassLoginCommandHandler : ICommandHandler<BreakGlassLoginCommand, BreakGlassResponse>
{
    public Task<Result<BreakGlassResponse>> Handle(BreakGlassLoginCommand command, CancellationToken cancellationToken)
    {
        // La verificación del secreto dual y la alerta crítica ocurren en
        // Infrastructure (BreakGlassService); el endpoint emite los tokens.
        throw new NotImplementedException("Se resuelve en el endpoint vía BreakGlassService (Doc 04 §4.4).");
    }
}
