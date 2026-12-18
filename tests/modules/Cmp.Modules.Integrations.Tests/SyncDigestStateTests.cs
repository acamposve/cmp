using Cmp.Modules.Integrations.Domain;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Integrations.Tests;

/// <summary>Pruebas del estado persistido de epochs del Sync Digest (Doc 09 §5.3).</summary>
public sealed class SyncDigestStateTests
{
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly Guid ProductId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void CreateAndAdvanceMaintainEpochState()
    {
        var state = SyncDigestState.Create(
            CompanyId, ProductId, 1, 1, "state-fp-1", "perm-fp-1", "sha256:aa", Now);

        state.CompanyId.ShouldBe(CompanyId);
        state.ProductId.ShouldBe(ProductId);
        state.StateEpoch.ShouldBe(1);
        state.PermissionsEpoch.ShouldBe(1);
        state.ComputedAtUtc.ShouldBe(Now);
        state.UpdatedAtUtc.ShouldBe(Now);

        state.Advance(2, 3, "state-fp-2", "perm-fp-2", "sha256:bb", Now.AddHours(1));

        state.StateEpoch.ShouldBe(2);
        state.PermissionsEpoch.ShouldBe(3);
        state.StateFingerprint.ShouldBe("state-fp-2");
        state.PermissionsFingerprint.ShouldBe("perm-fp-2");
        state.LastDigest.ShouldBe("sha256:bb");
        state.UpdatedAtUtc.ShouldBe(Now.AddHours(1));
    }

    [Fact]
    public void CreateAndAdvanceValidateArguments()
    {
        Should.Throw<ArgumentException>(() => SyncDigestState.Create(
            Guid.Empty, ProductId, 1, 1, "state", "perm", "sha256:aa", Now));
        Should.Throw<ArgumentException>(() => SyncDigestState.Create(
            CompanyId, Guid.Empty, 1, 1, "state", "perm", "sha256:aa", Now));
        Should.Throw<ArgumentOutOfRangeException>(() => SyncDigestState.Create(
            CompanyId, ProductId, 0, 1, "state", "perm", "sha256:aa", Now));
        Should.Throw<ArgumentOutOfRangeException>(() => SyncDigestState.Create(
            CompanyId, ProductId, 1, 0, "state", "perm", "sha256:aa", Now));
        Should.Throw<ArgumentException>(() => SyncDigestState.Create(
            CompanyId, ProductId, 1, 1, "", "perm", "sha256:aa", Now));
        Should.Throw<ArgumentException>(() => SyncDigestState.Create(
            CompanyId, ProductId, 1, 1, "state", "", "sha256:aa", Now));
        Should.Throw<ArgumentException>(() => SyncDigestState.Create(
            CompanyId, ProductId, 1, 1, "state", "perm", "", Now));

        var state = SyncDigestState.Create(
            CompanyId, ProductId, 1, 1, "state", "perm", "sha256:aa", Now);
        Should.Throw<ArgumentOutOfRangeException>(() => state.Advance(
            0, 1, "state", "perm", "sha256:aa", Now));
    }

    [Fact]
    public void SyncDigestStateIdIsUuidV7AndRejectsEmpty()
    {
        var id = SyncDigestStateId.New();

        id.Value.ToString()[14].ShouldBe('7');
        SyncDigestStateId.From(id.Value).ShouldBe(id);
        id.ToString().ShouldBe(id.Value.ToString());
        Should.Throw<ArgumentException>(() => SyncDigestStateId.From(Guid.Empty));
    }
}
