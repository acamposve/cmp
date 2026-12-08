using Cmp.BuildingBlocks.Domain;

namespace Cmp.BuildingBlocks.Application;

/// <summary>
/// Abstracción del mediador para invocar comandos y consultas (Doc 01 §4.2:
/// "los casos de uso se invocan mediante comandos/consultas de mediador").
/// Permite que Application no dependa de una librería concreta.
/// </summary>
public interface IMediator
{
    Task<Result> SendAsync(ICommand command, CancellationToken cancellationToken = default);

    Task<Result<TResponse>> SendAsync<TResponse>(ICommand<TResponse> command, CancellationToken cancellationToken = default);

    Task<Result<TResponse>> SendAsync<TResponse>(IQuery<TResponse> query, CancellationToken cancellationToken = default);
}
