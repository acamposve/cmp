using Cmp.Modules.BillingDocuments.Domain;
using Shouldly;
using Xunit;

namespace Cmp.Modules.BillingDocuments.Tests;

/// <summary>Pruebas de la fotografía diaria de estado comercial (Doc 08 §5.3).</summary>
public sealed class CommercialStatusEvaluationTests
{
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly DateOnly Date = new(2026, 12, 16);
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void CreatePersistsCountsAndThresholdState()
    {
        var evaluation = CommercialStatusEvaluation.Create(
            CompanyId, Date, CommercialStatus.EnMora, 2, 1, true, true, Now);

        evaluation.CompanyId.ShouldBe(CompanyId);
        evaluation.EvaluationDate.ShouldBe(Date);
        evaluation.Status.ShouldBe(CommercialStatus.EnMora);
        evaluation.OverdueUnpaidInvoices.ShouldBe(2);
        evaluation.PendingNotDueInvoices.ShouldBe(1);
        evaluation.HasActiveCommercialActivity.ShouldBeTrue();
        evaluation.ThresholdExceeded.ShouldBeTrue();
        evaluation.LastEvaluatedAtUtc.ShouldBe(Now);
    }

    [Fact]
    public void UpdateReevaluatesTheSameDaySnapshot()
    {
        var evaluation = CommercialStatusEvaluation.Create(
            CompanyId, Date, CommercialStatus.EnMora, 2, 0, true, true, Now);

        evaluation.Update(CommercialStatus.Pendiente, 0, 1, false, false, Now.AddHours(1));

        evaluation.Status.ShouldBe(CommercialStatus.Pendiente);
        evaluation.OverdueUnpaidInvoices.ShouldBe(0);
        evaluation.PendingNotDueInvoices.ShouldBe(1);
        evaluation.HasActiveCommercialActivity.ShouldBeFalse();
        evaluation.ThresholdExceeded.ShouldBeFalse();
        evaluation.LastEvaluatedAtUtc.ShouldBe(Now.AddHours(1));
    }

    [Fact]
    public void CreateValidatesCompanyDateAndCounts()
    {
        Should.Throw<ArgumentException>(() => CommercialStatusEvaluation.Create(
            Guid.Empty, Date, CommercialStatus.AlDia, 0, 0, true, false, Now));
        Should.Throw<ArgumentException>(() => CommercialStatusEvaluation.Create(
            CompanyId, default, CommercialStatus.AlDia, 0, 0, true, false, Now));
        Should.Throw<ArgumentOutOfRangeException>(() => CommercialStatusEvaluation.Create(
            CompanyId, Date, CommercialStatus.EnMora, -1, 0, true, true, Now));
        Should.Throw<ArgumentOutOfRangeException>(() => CommercialStatusEvaluation.Create(
            CompanyId, Date, CommercialStatus.Pendiente, 0, -1, true, false, Now));
    }

    [Fact]
    public void UpdateValidatesCounts()
    {
        var evaluation = CommercialStatusEvaluation.Create(
            CompanyId, Date, CommercialStatus.AlDia, 0, 0, true, false, Now);

        Should.Throw<ArgumentOutOfRangeException>(
            () => evaluation.Update(CommercialStatus.EnMora, -1, 0, true, true, Now));
        Should.Throw<ArgumentOutOfRangeException>(
            () => evaluation.Update(CommercialStatus.Pendiente, 0, -1, true, false, Now));
    }

    [Fact]
    public void EvaluationIdIsUuidV7AndRejectsEmpty()
    {
        var id = CommercialStatusEvaluationId.New();

        Guid.TryParseExact(id.Value.ToString(), "D", out _).ShouldBeTrue();
        id.Value.ToString()[14].ShouldBe('7');
        CommercialStatusEvaluationId.From(id.Value).ShouldBe(id);
        Should.Throw<ArgumentException>(() => CommercialStatusEvaluationId.From(Guid.Empty));
        id.ToString().ShouldBe(id.Value.ToString());
    }
}
