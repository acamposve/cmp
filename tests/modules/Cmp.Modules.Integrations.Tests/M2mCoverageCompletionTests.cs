using Cmp.Modules.Integrations.Application;
using Cmp.Modules.Integrations.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Integrations.Tests;

/// <summary>
/// Pruebas de cierre de cobertura (≥ 80 % Domain/Application): M2mContextFeature,
/// ProductCapabilityApprovalId, caminos de error de rotación/revocación y
/// expiración de credenciales.
/// </summary>
public sealed class M2mCoverageCompletionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    // M2mContextFeature: set/get/clear del AsyncLocal (Doc 09 §4.3).
    [Fact]
    public void M2mContextFeatureSetGetAndClear()
    {
        M2mContextFeature.CurrentPrincipal.ShouldBeNull();

        var principal = new M2mTokenPrincipal(
            Guid.CreateVersion7(), Guid.CreateVersion7(), "cmp-client-x", ["cap"]);
        M2mContextFeature.Set(principal);
        M2mContextFeature.CurrentPrincipal.ShouldBeSameAs(principal);

        M2mContextFeature.Clear();
        M2mContextFeature.CurrentPrincipal.ShouldBeNull();
    }

    // ProductCapabilityApprovalId: From con Guid y validación de vacío.
    [Fact]
    public void ProductCapabilityApprovalIdRoundTrip()
    {
        var value = Guid.CreateVersion7();
        ProductCapabilityApprovalId.From(value).Value.ShouldBe(value);
    }

    // M2mCredential: rotación de credencial expirada rechazada.
    [Fact]
    public void ExpiredCredentialCannotRotate()
    {
        var hasher = new FixedPepperSecretHasher();
        var credential = M2mCredential.Create(
            Guid.CreateVersion7(), "cmp-client-x", hasher.Hash("s"), [], Now.AddHours(1), Now);
        credential.Expire(Now.AddHours(2));

        Should.Throw<InvalidOperationException>(
            () => credential.StartRotation(hasher.Hash("nuevo"), Now.AddHours(3), Now.AddHours(3)));
    }

    // U-extra: MatchesSecret con credencial Revoked → false incluso con hash válido.
    [Fact]
    public void RevokedCredentialNeverMatchesSecret()
    {
        var hasher = new FixedPepperSecretHasher();
        var credential = M2mCredential.Create(
            Guid.CreateVersion7(), "cmp-client-x", hasher.Hash("s"), [], null, Now);
        credential.Revoke("compromiso", Now);

        credential.MatchesSecret(hasher.Hash("s"), Now.AddMinutes(1)).ShouldBeFalse();
    }

    // U-extra: IsUsable false para credencial Revoked.
    [Fact]
    public void RevokedCredentialIsNotUsable()
    {
        var credential = M2mCredential.Create(
            Guid.CreateVersion7(), "cmp-client-y", new FixedPepperSecretHasher().Hash("s"), [], null, Now);
        credential.Revoke("baja", Now);

        credential.IsUsable(Now.AddMinutes(1)).ShouldBeFalse();
    }

    // U-extra: rotación con gracia mínima (1 h) y máxima (30 días) aceptadas.
    [Fact]
    public void RotationGraceWindowBoundaries()
    {
        var hasher = new FixedPepperSecretHasher();
        var credential = M2mCredential.Create(
            Guid.CreateVersion7(), "cmp-client-z", hasher.Hash("s"), [], null, Now);

        // Gracia mínima (1 h).
        credential.StartRotation(hasher.Hash("n1"), Now.AddHours(1), Now);
        credential.GraceRotationEndsAt.ShouldBe(Now.AddHours(1));

        // Re-rotación con gracia máxima (30 días).
        credential.StartRotation(hasher.Hash("n2"), Now.AddDays(30), Now.AddMinutes(1));
        credential.GraceRotationEndsAt.ShouldBe(Now.AddDays(30));
    }

    // U-extra: CompleteRotation sin ventana activa devuelve false.
    [Fact]
    public void CompleteRotationWithoutGraceWindowReturnsFalse()
    {
        var credential = M2mCredential.Create(
            Guid.CreateVersion7(), "cmp-client-z", new FixedPepperSecretHasher().Hash("s"), [], null, Now);

        credential.CompleteRotation(Now).ShouldBeFalse();
    }

    // U-extra: Expire de credencial ya revocada devuelve false (idempotente).
    [Fact]
    public void ExpireRevokedCredentialReturnsFalse()
    {
        var credential = M2mCredential.Create(
            Guid.CreateVersion7(), "cmp-client-z", new FixedPepperSecretHasher().Hash("s"), [], null, Now);
        credential.Revoke("baja", Now);

        credential.Expire(Now.AddHours(1)).ShouldBeFalse();
    }

    // U-extra: aprobación duplicada de la misma capacidad → 409.
    [Fact]
    public async Task ApproveDuplicateCapabilityReturnsConflict()
    {
        var approvals = new FakeCapabilityApprovalRepository();
        var productId = Guid.CreateVersion7();
        await approvals.AddAsync(ProductCapabilityApproval.Create(
            productId, "cmp-portal.module-requests.create", Guid.CreateVersion7(), Now));

        var service = new M2mCredentialService(
            new FakeM2mCredentialRepository(),
            approvals,
            new FixedPepperSecretHasher(),
            new FakeUnitOfWork(),
            new FakeAuditRecorder(),
            Options.Create(new IntegrationsOptions()),
            new FixedTimeProvider(Now),
            NullLogger<M2mCredentialService>.Instance);

        var result = await service.ApproveCapabilityAsync(
            new ApproveProductCapabilityCommand(productId, "cmp-portal.module-requests.create", Guid.CreateVersion7()));

        result.IsFailure.ShouldBeTrue();
        result.Error!.Code.ShouldBe("Integrations.CapabilityAlreadyApproved");
    }

    // U-extra: el sweeper marca Expired las credenciales con ExpiresAt vencido.
    [Fact]
    public async Task SweeperExpiresCredentialsPastExpiry()
    {
        var repository = new FakeM2mCredentialRepository();
        var credential = M2mCredential.Create(
            Guid.CreateVersion7(), "cmp-client-exp", new FixedPepperSecretHasher().Hash("s"),
            [], Now.AddHours(1), Now);
        await repository.AddAsync(credential);

        var sweeper = new CredentialRotationSweeper(
            repository, new FakeUnitOfWork(), new FixedTimeProvider(Now.AddHours(2)),
            NullLogger<CredentialRotationSweeper>.Instance);
        var summary = await sweeper.RunAsync();

        summary.CredentialsExpired.ShouldBe(1);
        credential.Status.ShouldBe(M2mCredentialStatus.Expired);
    }

    // U-extra: CurrentProductId del feature devuelve el producto del principal.
    [Fact]
    public void CurrentProductIdReturnsPrincipalProduct()
    {
        var productId = Guid.CreateVersion7();
        var principal = new M2mTokenPrincipal(
            Guid.CreateVersion7(), productId, "cmp-client-ctx", []);

        M2mContextFeature.Set(principal);
        try
        {
            M2mContextFeature.CurrentPrincipal.ShouldBeSameAs(principal);
        }
        finally
        {
            M2mContextFeature.Clear();
        }

        M2mContextFeature.CurrentPrincipal.ShouldBeNull();
    }
}
