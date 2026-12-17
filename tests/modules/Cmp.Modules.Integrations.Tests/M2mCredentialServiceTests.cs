using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Integrations.Application;
using Cmp.Modules.Integrations.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Integrations.Tests;

/// <summary>Repositorio en memoria para pruebas del servicio de credenciales.</summary>
public sealed class FakeM2mCredentialRepository : IM2mCredentialRepository
{
    private readonly List<M2mCredential> _credentials = [];

    public IReadOnlyList<M2mCredential> Credentials => _credentials;

    public Task<M2mCredential?> GetByIdAsync(CredentialId id, CancellationToken ct = default) =>
        Task.FromResult(_credentials.FirstOrDefault(c => c.Id == id));

    public Task<M2mCredential?> GetByClientIdAsync(string clientId, CancellationToken ct = default) =>
        Task.FromResult(_credentials.FirstOrDefault(c => c.ClientId == clientId));

    public Task<IReadOnlyList<M2mCredential>> ListAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<M2mCredential>>(_credentials.ToList());

    public Task AddAsync(M2mCredential credential, CancellationToken ct = default)
    {
        _credentials.Add(credential);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<M2mCredential>> ListWithExpiredGraceAsync(
        DateTimeOffset now, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<M2mCredential>>(
            _credentials.Where(c => c.GraceRotationEndsAt is { } g && g <= now).ToList());

    public Task<IReadOnlyList<M2mCredential>> ListExpiredAsync(
        DateTimeOffset now, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<M2mCredential>>(
            _credentials.Where(c => c.ExpiresAt is { } e && e <= now).ToList());
}

/// <summary>Repositorio de aprobaciones en memoria para pruebas.</summary>
public sealed class FakeCapabilityApprovalRepository : IProductCapabilityApprovalRepository
{
    private readonly List<ProductCapabilityApproval> _approvals = [];

    public Task<ProductCapabilityApproval?> GetByIdAsync(ProductCapabilityApprovalId id, CancellationToken ct = default) =>
        Task.FromResult(_approvals.FirstOrDefault(a => a.Id == id));

    public Task<IReadOnlyList<ProductCapabilityApproval>> ListByProductAsync(
        Guid productId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ProductCapabilityApproval>>(
            _approvals.Where(a => a.ProductId == productId).ToList());

    public Task<IReadOnlyList<ProductCapabilityApproval>> ListAllAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ProductCapabilityApproval>>(_approvals.ToList());

    public Task AddAsync(ProductCapabilityApproval approval, CancellationToken ct = default)
    {
        _approvals.Add(approval);
        return Task.CompletedTask;
    }
}

/// <summary>Unit of work sin efecto para pruebas (la persistencia es en memoria).</summary>
public sealed class FakeUnitOfWork : IUnitOfWork
{
    public Task<Cmp.BuildingBlocks.Domain.Result> SaveChangesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Cmp.BuildingBlocks.Domain.Result.Success());
}

/// <summary>Recorder de auditoría nulo para pruebas unitarias.</summary>
public sealed class FakeAuditRecorder : IAuditRecorder
{
    public List<AuditEntryDraft> Entries { get; } = [];

    public Task RecordAsync(AuditEntryDraft draft, CancellationToken ct = default)
    {
        Entries.Add(draft);
        return Task.CompletedTask;
    }
}

/// <summary>TimeProvider fijo para pruebas deterministas.</summary>
public sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

/// <summary>
/// Pruebas del servicio de credenciales M2M (Doc 09 §3, U2/U5/U6/U7): visualización
/// única del secreto, rotación sin downtime con ClientId estable, purga por el
/// sweeper y revocación con motivo obligatorio.
/// </summary>
public sealed class M2mCredentialServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid AdminId = Guid.CreateVersion7();

    private static (M2mCredentialService Service, FakeM2mCredentialRepository Repository) CreateService()
    {
        var repository = new FakeM2mCredentialRepository();
        var service = new M2mCredentialService(
            repository,
            new FakeCapabilityApprovalRepository(),
            new FixedPepperSecretHasher(),
            new FakeUnitOfWork(),
            new FakeAuditRecorder(),
            Options.Create(new IntegrationsOptions()),
            new FixedTimeProvider(Now),
            NullLogger<M2mCredentialService>.Instance);
        return (service, repository);
    }

    private static async Task<(M2mCredentialService Service, FakeM2mCredentialRepository Repository, M2mCredentialSecretReveal Reveal)>
        CreateCredentialAsync()
    {
        var (service, repository) = CreateService();
        var created = await service.CreateAsync(
            new CreateM2mCredentialCommand(Guid.CreateVersion7(), null, AdminId));
        created.IsSuccess.ShouldBeTrue();
        return (service, repository, created.Value);
    }

    // U2: el secreto solo aparece en la respuesta de create; consultas posteriores no lo devuelven.
    [Fact]
    public async Task U2SecretOnlyVisibleInCreateResponse()
    {
        var (_, repository, reveal) = await CreateCredentialAsync();

        reveal.Secret.ShouldNotBeNullOrWhiteSpace();
        reveal.VerificationHash.Length.ShouldBe(8);

        var credential = await repository.GetByClientIdAsync(reveal.ClientId);
        credential.ShouldNotBeNull();
        typeof(M2mCredential).GetProperties()
            .Select(p => p.GetValue(credential)?.ToString() ?? string.Empty)
            .ShouldNotContain(s => s.Contains(reveal.Secret));
    }

    // U5: rotación sin downtime — mismo ClientId, nuevo secreto activo de inmediato.
    [Fact]
    public async Task U5RotationReturnsSameClientIdWithNewSecret()
    {
        var (service, _, reveal) = await CreateCredentialAsync();

        var rotate = await service.RotateAsync(new RotateM2mCredentialCommand(reveal.Id, 72, AdminId));

        rotate.IsSuccess.ShouldBeTrue();
        rotate.Value.ClientId.ShouldBe(reveal.ClientId);
        rotate.Value.Secret.ShouldNotBe(reveal.Secret);
        rotate.Value.GraceRotationEndsAt.ShouldNotBeNull();
    }

    // U6: el sweeper purga el secreto anterior al vencer la gracia.
    [Fact]
    public async Task U6SweeperClosesExpiredGraceWindows()
    {
        var (service, repository, reveal) = await CreateCredentialAsync();
        var rotated = await service.RotateAsync(new RotateM2mCredentialCommand(reveal.Id, 72, AdminId));
        rotated.IsSuccess.ShouldBeTrue();

        var sweeper = new CredentialRotationSweeper(
            repository, new FakeUnitOfWork(), new FixedTimeProvider(Now.AddHours(73)),
            NullLogger<CredentialRotationSweeper>.Instance);
        var summary = await sweeper.RunAsync();

        summary.GraceWindowsClosed.ShouldBe(1);
        var credential = await repository.GetByClientIdAsync(reveal.ClientId);
        credential!.RotatedSecretHash.ShouldBeNull();
    }

    // U7: revocación con motivo obligatorio.
    [Fact]
    public async Task U7RevokeRequiresReason()
    {
        var (service, _, reveal) = await CreateCredentialAsync();

        var result = await service.RevokeAsync(new RevokeM2mCredentialCommand(reveal.Id, "", AdminId));

        result.IsFailure.ShouldBeTrue();
        result.Error!.Code.ShouldBe("Integrations.RevokeReasonRequired");
    }

    // U-extra: revocación válida marca Revoked y audita.
    [Fact]
    public async Task RevokeSucceedsWithReason()
    {
        var (service, repository, reveal) = await CreateCredentialAsync();

        var result = await service.RevokeAsync(
            new RevokeM2mCredentialCommand(reveal.Id, "compromiso sospechado", AdminId));

        result.IsSuccess.ShouldBeTrue();
        var credential = await repository.GetByClientIdAsync(reveal.ClientId);
        credential!.Status.ShouldBe(M2mCredentialStatus.Revoked);
    }

    // U-extra: los ClientId generados son únicos en el repositorio (regla 4).
    [Fact]
    public async Task CreatedClientIdsAreUnique()
    {
        var (service, repository) = CreateService();

        for (var i = 0; i < 5; i++)
        {
            var created = await service.CreateAsync(
                new CreateM2mCredentialCommand(Guid.CreateVersion7(), null, AdminId));
            created.IsSuccess.ShouldBeTrue();
        }

        var all = await repository.ListAsync();
        all.Select(c => c.ClientId).Distinct().Count().ShouldBe(all.Count);
    }
}
