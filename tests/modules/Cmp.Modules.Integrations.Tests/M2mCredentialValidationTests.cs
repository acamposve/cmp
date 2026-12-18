using Cmp.Modules.Integrations.Application;
using Cmp.Modules.Integrations.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Integrations.Tests;

/// <summary>
/// Pruebas de validación de secretos y aprobación de capacidades (Doc 09 §3):
/// ValidateSecretAsync (tiempo constante, anti-enumeración) y ApproveCapabilityAsync
/// (techo M2M por producto, exclusivo de CMP Admin Full).
/// </summary>
public sealed class M2mCredentialValidationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    private static M2mCredentialService CreateService(FakeM2mCredentialRepository repository)
    {
        return new M2mCredentialService(
            repository,
            new FakeCapabilityApprovalRepository(),
            new FixedPepperSecretHasher(),
            new FakeUnitOfWork(),
            new FakeAuditRecorder(),
            Options.Create(new IntegrationsOptions()),
            new FixedTimeProvider(Now),
            NullLogger<M2mCredentialService>.Instance);
    }

    [Fact]
    public async Task ValidateSecretAcceptsValidSecret()
    {
        var repository = new FakeM2mCredentialRepository();
        var service = CreateService(repository);
        var created = await service.CreateAsync(
            new CreateM2mCredentialCommand(Guid.CreateVersion7(), null, Guid.CreateVersion7()));

        var valid = await service.ValidateSecretAsync(created.Value.ClientId, created.Value.Secret);

        valid.ShouldNotBeNull();
        valid.ClientId.ShouldBe(created.Value.ClientId);
    }

    [Fact]
    public async Task ValidateSecretRejectsWrongSecret()
    {
        var service = CreateService(new FakeM2mCredentialRepository());
        var created = await service.CreateAsync(
            new CreateM2mCredentialCommand(Guid.CreateVersion7(), null, Guid.CreateVersion7()));

        (await service.ValidateSecretAsync(created.Value.ClientId, "secreto-incorrecto")).ShouldBeNull();
    }

    [Fact]
    public async Task ValidateSecretWithUnknownClientIdReturnsNull()
    {
        var service = CreateService(new FakeM2mCredentialRepository());

        (await service.ValidateSecretAsync("cmp-desconocido", "secreto")).ShouldBeNull();
    }

    [Fact]
    public async Task ApproveCapabilityAddsToCredentialScope()
    {
        var repository = new FakeM2mCredentialRepository();
        var service = CreateService(repository);
        var created = await service.CreateAsync(
            new CreateM2mCredentialCommand(Guid.CreateVersion7(), null, Guid.CreateVersion7()));

        var approval = await service.ApproveCapabilityAsync(
            new ApproveProductCapabilityCommand(created.Value.ProductId, "cmp-portal.module-requests.create", Guid.CreateVersion7()));

        approval.IsSuccess.ShouldBeTrue();
        var credential = await repository.GetByClientIdAsync(created.Value.ClientId);
        credential!.HasCapability("cmp-portal.module-requests.create").ShouldBeTrue();
    }

    [Fact]
    public async Task ApproveCapabilityWithEmptyKeyFails()
    {
        var service = CreateService(new FakeM2mCredentialRepository());

        var result = await service.ApproveCapabilityAsync(
            new ApproveProductCapabilityCommand(Guid.CreateVersion7(), "", Guid.CreateVersion7()));

        result.IsFailure.ShouldBeTrue();
    }

    // U-extra: revocación sin actor (Guid.Empty) usa el actor de sistema (auditoría).
    [Fact]
    public async Task RevokeWithEmptyActorUsesSystemActor()
    {
        var repository = new FakeM2mCredentialRepository();
        var audit = new FakeAuditRecorder();
        var service = new M2mCredentialService(
            repository,
            new FakeCapabilityApprovalRepository(),
            new FixedPepperSecretHasher(),
            new FakeUnitOfWork(),
            audit,
            Options.Create(new IntegrationsOptions()),
            new FixedTimeProvider(Now),
            NullLogger<M2mCredentialService>.Instance);
        var created = await service.CreateAsync(
            new CreateM2mCredentialCommand(Guid.CreateVersion7(), null, Guid.CreateVersion7()));

        var result = await service.RevokeAsync(
            new RevokeM2mCredentialCommand(created.Value.Id, "baja del producto", Guid.Empty));

        result.IsSuccess.ShouldBeTrue();
        audit.Entries.ShouldNotBeEmpty();
    }

    // U-extra: la creación hereda las capacidades aprobadas del producto (techo M2M).
    [Fact]
    public async Task CreateInheritsApprovedCapabilitiesFromProduct()
    {
        var repository = new FakeM2mCredentialRepository();
        var approvals = new FakeCapabilityApprovalRepository();
        var productId = Guid.CreateVersion7();
        await approvals.AddAsync(ProductCapabilityApproval.Create(
            productId, "cmp-portal.module-requests.create", Guid.CreateVersion7(), Now));

        var service = new M2mCredentialService(
            repository,
            approvals,
            new FixedPepperSecretHasher(),
            new FakeUnitOfWork(),
            new FakeAuditRecorder(),
            Options.Create(new IntegrationsOptions()),
            new FixedTimeProvider(Now),
            NullLogger<M2mCredentialService>.Instance);
        var created = await service.CreateAsync(
            new CreateM2mCredentialCommand(productId, null, Guid.CreateVersion7()));

        created.IsSuccess.ShouldBeTrue();
        var credential = await repository.GetByClientIdAsync(created.Value.ClientId);
        credential!.HasCapability("cmp-portal.module-requests.create").ShouldBeTrue();
    }

    // U-extra: colisión de ClientId → 409 Integrations.ClientIdDuplicated.
    [Fact]
    public async Task CreateWithDuplicateClientIdReturnsConflict()
    {
        var repository = new ThrowingOnAddRepository();
        var service = new M2mCredentialService(
            repository,
            new FakeCapabilityApprovalRepository(),
            new FixedPepperSecretHasher(),
            new FakeUnitOfWork(),
            new FakeAuditRecorder(),
            Options.Create(new IntegrationsOptions()),
            new FixedTimeProvider(Now),
            NullLogger<M2mCredentialService>.Instance);

        var result = await service.CreateAsync(
            new CreateM2mCredentialCommand(Guid.CreateVersion7(), null, Guid.CreateVersion7()));

        result.IsFailure.ShouldBeTrue();
        result.Error!.Code.ShouldBe("Integrations.ClientIdDuplicated");
    }

    /// <summary>Repositorio que simula la violación de unicidad de la BD.</summary>
    private sealed class ThrowingOnAddRepository : IM2mCredentialRepository
    {
        public Task<M2mCredential?> GetByIdAsync(CredentialId id, CancellationToken ct = default) =>
            Task.FromResult<M2mCredential?>(null);

        public Task<M2mCredential?> GetByClientIdAsync(string clientId, CancellationToken ct = default) =>
            Task.FromResult<M2mCredential?>(null);

        public Task<IReadOnlyList<M2mCredential>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<M2mCredential>>([]);

        public Task AddAsync(M2mCredential credential, CancellationToken ct = default) =>
            throw new InvalidOperationException(
                "23505: duplicate key value violates unique constraint \"ux_m2m_credentials_client_id\"");

        public Task<IReadOnlyList<M2mCredential>> ListWithExpiredGraceAsync(
            DateTimeOffset now, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<M2mCredential>>([]);

        public Task<IReadOnlyList<M2mCredential>> ListExpiredAsync(
            DateTimeOffset now, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<M2mCredential>>([]);
    }
}
