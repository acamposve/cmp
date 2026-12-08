using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;

namespace Cmp.IntegrationTests;

/// <summary>
/// IUnitOfWork de prueba para handlers instanciados directamente: no persiste nada.
/// </summary>
internal sealed class FakeUnitOfWork : IUnitOfWork
{
    public Task<Result> SaveChangesAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(Result.Success());
}
