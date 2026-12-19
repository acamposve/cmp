using Cmp.Modules.Integrations.Application;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Integrations.Tests;

/// <summary>
/// Pruebas del calculator canónico del Sync Digest (Doc 09 §5.3, U11–U13):
/// determinismo, cambio de cualquier componente y orden canónico de colecciones.
/// </summary>
public sealed class SyncDigestCalculatorTests
{
    private static readonly Guid License1 = Guid.CreateVersion7();
    private static readonly Guid License2 = Guid.CreateVersion7();
    private static readonly Guid Subscription1 = Guid.CreateVersion7();
    private static readonly Guid Subscription2 = Guid.CreateVersion7();
    private static readonly Guid Product = Guid.CreateVersion7();
    private static readonly Guid Module1 = Guid.CreateVersion7();
    private static readonly Guid Module2 = Guid.CreateVersion7();
    private static readonly Guid Module3 = Guid.CreateVersion7();
    private static readonly DateTimeOffset Date1 = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    private static SyncDigestSnapshot Snapshot() => new(
        "Active",
        [
            new SyncDigestLicense(License1, Module1, Date1.AddMonths(1).ToUnixTimeSeconds()),
            new SyncDigestLicense(License2, Module2, Date1.AddMonths(2).ToUnixTimeSeconds()),
        ],
        [
            new SyncDigestSubscription(Subscription1, Product, "Active", Date1.AddMonths(1).ToUnixTimeSeconds(), 25, [Module1, Module2]),
            new SyncDigestSubscription(Subscription2, Product, "GracePeriod", Date1.AddMonths(2).ToUnixTimeSeconds(), 10, [Module3]),
        ],
        EffectivePermissionsEpoch: 17,
        UserQuotaLimit: 25,
        SchemaVersion: 1);

    // U11: mismo estado → mismo hash; cambiar cualquier componente → hash distinto.
    [Fact]
    public void U11DigestIsDeterministicAndChangesWithAnyComponent()
    {
        var baseline = Snapshot();
        var digest = SyncDigestCalculator.ComputeDigest(baseline);

        digest.ShouldStartWith("sha256:");
        digest.Length.ShouldBe(7 + 64);
        SyncDigestCalculator.ComputeDigest(Snapshot()).ShouldBe(digest);

        var changedStatus = baseline with { CompanyStatus = "Suspended" };
        var changedLicense = baseline with
        {
            ActiveLicenses = [baseline.ActiveLicenses[0] with { LicenseId = Guid.CreateVersion7() }, baseline.ActiveLicenses[1]],
        };
        var changedCoverage = baseline with
        {
            ActiveLicenses = [baseline.ActiveLicenses[0] with { CoverageEndAtEpoch = 1 }, baseline.ActiveLicenses[1]],
        };
        var changedSubscription = baseline with
        {
            ActiveSubscriptions = [baseline.ActiveSubscriptions[0], baseline.ActiveSubscriptions[1] with { SubscriptionId = Guid.CreateVersion7() }],
        };
        var changedQuota = baseline with { UserQuotaLimit = 99 };
        var changedPermissions = baseline with { EffectivePermissionsEpoch = 18 };
        var changedSchema = baseline with { SchemaVersion = 2 };

        foreach (var changed in new[]
                 {
                     changedStatus, changedLicense, changedCoverage, changedSubscription,
                     changedQuota, changedPermissions, changedSchema,
                 })
        {
            SyncDigestCalculator.ComputeDigest(changed).ShouldNotBe(digest);
        }
    }

    // U13: colecciones desordenadas producen el mismo digest (orden canónico).
    [Fact]
    public void U13UnorderedCollectionsProduceTheSameDigest()
    {
        var ordered = Snapshot();
        var reordered = ordered with
        {
            ActiveLicenses = ordered.ActiveLicenses.Reverse().ToList(),
            ActiveSubscriptions = ordered.ActiveSubscriptions.Reverse().ToList(),
        };

        SyncDigestCalculator.ComputeDigest(reordered).ShouldBe(SyncDigestCalculator.ComputeDigest(ordered));
        SyncDigestCalculator.CanonicalJson(reordered).ShouldBe(SyncDigestCalculator.CanonicalJson(ordered));
        SyncDigestCalculator.CanonicalJson(ordered).ShouldNotContain(" ");
    }

    // U13b: la huella de estado usa la huella de permisos y también es determinista.
    [Fact]
    public void StateFingerprintIsDeterministicAndPermissionsSensitive()
    {
        var snapshot = Snapshot();

        var first = SyncDigestCalculator.ComputeStateFingerprint(snapshot, "permissions-a");
        var second = SyncDigestCalculator.ComputeStateFingerprint(Snapshot(), "permissions-a");
        var changedPermissions = SyncDigestCalculator.ComputeStateFingerprint(snapshot, "permissions-b");

        first.ShouldBe(second);
        first.ShouldNotBe(changedPermissions);
        first.Length.ShouldBe(64);
    }
}
