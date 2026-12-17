using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.Modules.Companies.Application;
using Cmp.Modules.Licenses.Application;
using Microsoft.Extensions.Logging;

namespace Cmp.Worker;

/// <summary>
/// Handler del CMP Worker para los eventos de mora (Doc 08 §5.2, §6.1, §7.2):
/// traduce <c>CompanyDelinquencyThresholdExceeded</c> en la suspensión de la
/// empresa y de todas sus licencias Active, y <c>CompanyDelinquencyRegularized</c>
/// en la reactivación automática (sin extensión gratuita). Los eventos
/// <c>CompanyDelinquencyTriggered</c> y <c>CompanyDelinquencyResolved</c> se
/// consumen para notificación/auditoría y no cambian el estado de la empresa.
/// </summary>
public sealed partial class CompanyDelinquencyEventConsumer(
    ICommandHandler<SuspendCompanyForDelinquencyCommand> suspendCompany,
    ICommandHandler<ReactivateCompanyFromDelinquencyCommand> reactivateCompany,
    ICommandHandler<SuspendLicensesByCompanyCommand> suspendLicenses,
    ICommandHandler<ReactivateLicensesByCompanyCommand> reactivateLicenses,
    IUnitOfWork unitOfWork,
    ILogger<CompanyDelinquencyEventConsumer> logger) : IEventHandler<IntegrationEventEnvelope>
{
    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Delinquency command failed for company {CompanyId} ({Command}): {Error}")]
    private partial void LogCommandFailed(Guid companyId, string command, string error);

    public async Task HandleAsync(
        IntegrationEventEnvelope integrationEvent, CancellationToken cancellationToken = default)
    {
        if (integrationEvent.CompanyId is not { } companyId)
        {
            return;
        }

        switch (integrationEvent.EventType)
        {
            case "CompanyDelinquencyThresholdExceeded":
                await SuspendCompanyAndLicensesAsync(companyId, integrationEvent.EventId, cancellationToken);
                break;
            case "CompanyDelinquencyRegularized":
                await ReactivateCompanyAndLicensesAsync(companyId, cancellationToken);
                break;
            case "CompanyDelinquencyTriggered":
            case "CompanyDelinquencyResolved":
                // Consumo explícito sin transición de estado: Notifications/Audit
                // consumen estos eventos; la suspensión/reactivación la disparan los
                // eventos de umbral/regularización anteriores.
                break;
        }
    }

    private async Task SuspendCompanyAndLicensesAsync(
        Guid companyId, Guid correlationId, CancellationToken cancellationToken)
    {
        var companyResult = await suspendCompany.Handle(
            new SuspendCompanyForDelinquencyCommand(
                companyId, "DelinquencyThresholdExceeded", correlationId), cancellationToken);

        if (companyResult.IsFailure)
        {
            LogCommandFailed(companyId, nameof(SuspendCompanyForDelinquencyCommand), companyResult.Error.Code);
        }
        else
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        var licensesResult = await suspendLicenses.Handle(
            new SuspendLicensesByCompanyCommand(companyId, "CompanySuspension"), cancellationToken);
        if (licensesResult.IsFailure)
        {
            if (licensesResult.Error.Code != "Licenses.NoneActive")
            {
                LogCommandFailed(companyId, nameof(SuspendLicensesByCompanyCommand), licensesResult.Error.Code);
            }

            return;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
    }

    private async Task ReactivateCompanyAndLicensesAsync(
        Guid companyId, CancellationToken cancellationToken)
    {
        var companyResult = await reactivateCompany.Handle(
            new ReactivateCompanyFromDelinquencyCommand(companyId), cancellationToken);

        if (companyResult.IsFailure)
        {
            LogCommandFailed(companyId, nameof(ReactivateCompanyFromDelinquencyCommand), companyResult.Error.Code);
        }
        else
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        var licensesResult = await reactivateLicenses.Handle(
            new ReactivateLicensesByCompanyCommand(companyId), cancellationToken);
        if (licensesResult.IsFailure)
        {
            if (licensesResult.Error.Code != "Licenses.NoneSuspended")
            {
                LogCommandFailed(companyId, nameof(ReactivateLicensesByCompanyCommand), licensesResult.Error.Code);
            }

            return;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
    }
}
