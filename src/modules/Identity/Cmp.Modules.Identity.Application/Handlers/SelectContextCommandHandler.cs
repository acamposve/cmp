using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Companies.PublicApi;
using Cmp.Modules.Identity.Domain;

namespace Cmp.Modules.Identity.Application.Handlers;

/// <summary>
/// Selección de contexto de empresa (Doc 04 §4.2): valida membresía activa y
/// estado de la empresa vía ICompaniesApi; rechaza Suspended/Deactivated con 403.
/// </summary>
public sealed class SelectContextCommandHandler(
    IGlobalUserRepository users,
    IUserSessionRepository sessions,
    IJwtTokenService tokenService,
    ICompaniesApi companiesApi,
    IContextRoleResolver roleResolver) : ICommandHandler<SelectContextCommand, ContextTokenResponse>
{
    public async Task<Result<ContextTokenResponse>> Handle(SelectContextCommand command, CancellationToken cancellationToken)
    {
        var session = await sessions.GetByIdAsync(new SessionId(command.SessionId), cancellationToken);
        if (session is null || !session.IsActive)
        {
            return Result.Failure<ContextTokenResponse>(Error.Unauthorized("session_invalid", "La sesión no es válida."));
        }

        // W4-T7b: la sesión debe pertenecer al titular del Bearer (claim sub);
        // un sessionId ajeno responde igual que una sesión inexistente.
        if (command.CallerUserId is { } caller && session.UserId.Value != caller)
        {
            return Result.Failure<ContextTokenResponse>(Error.Unauthorized("session_invalid", "La sesión no es válida."));
        }

        var user = await users.GetByIdAsync(session.UserId, cancellationToken);
        return await IssueContextTokenAsync(user, command.CompanyId, session.Id, cancellationToken);
    }

    internal async Task<Result<ContextTokenResponse>> IssueContextTokenAsync(
        GlobalUser? user, Guid companyId, SessionId sessionId, CancellationToken ct)
    {
        if (user is null)
        {
            return Result.Failure<ContextTokenResponse>(Error.Unauthorized("session_invalid", "La sesión no es válida."));
        }

        var membership = user.Memberships.FirstOrDefault(m => m.CompanyId == companyId && m.Status == MembershipStatus.Active);
        if (membership is null)
        {
            return Result.Failure<ContextTokenResponse>(Error.Forbidden("membership_not_active", "No existe una membresía activa en la empresa indicada."));
        }

        var status = await companiesApi.GetStatusAsync(companyId, ct);
        if (status.Status is "Suspended" or "Deactivated")
        {
            return Result.Failure<ContextTokenResponse>(Error.Forbidden("company_not_active", "La empresa no está activa."));
        }

        var now = TimeProvider.System.GetUtcNow().UtcDateTime;
        var token = tokenService.IssueContextualToken(new ContextualTokenRequest(
            user.Id.Value, companyId, membership.Id.Value,
            await roleResolver.ResolveMembershipRoleAsync(membership.Id.Value, companyId, ct), ["pwd"], sessionId.Value, now, 10));

        return Result.Success(new ContextTokenResponse(token.Token, token.ExpiresAtUtc));
    }

}

/// <summary>Cambio de contexto sin reautenticación (Doc 04 §4.2): reutiliza la validación de SelectContext.</summary>
public sealed class SwitchContextCommandHandler(
    IGlobalUserRepository users,
    IUserSessionRepository sessions,
    IJwtTokenService tokenService,
    ICompaniesApi companiesApi,
    IContextRoleResolver roleResolver) : ICommandHandler<SwitchContextCommand, ContextTokenResponse>
{
    public async Task<Result<ContextTokenResponse>> Handle(SwitchContextCommand command, CancellationToken cancellationToken)
    {
        var session = await sessions.GetByIdAsync(new SessionId(command.SessionId), cancellationToken);
        if (session is null || !session.IsActive)
        {
            return Result.Failure<ContextTokenResponse>(Error.Unauthorized("session_invalid", "La sesión no es válida."));
        }

        // W4-T7b: la sesión debe pertenecer al titular del Bearer (claim sub);
        // un sessionId ajeno responde igual que una sesión inexistente.
        if (command.CallerUserId is { } caller && session.UserId.Value != caller)
        {
            return Result.Failure<ContextTokenResponse>(Error.Unauthorized("session_invalid", "La sesión no es válida."));
        }

        var user = await users.GetByIdAsync(session.UserId, cancellationToken);
        if (user is null)
        {
            return Result.Failure<ContextTokenResponse>(Error.Unauthorized("session_invalid", "La sesión no es válida."));
        }

        var membership = user.Memberships.FirstOrDefault(m => m.CompanyId == command.CompanyId && m.Status == MembershipStatus.Active);
        if (membership is null)
        {
            return Result.Failure<ContextTokenResponse>(Error.Forbidden("membership_not_active", "No existe una membresía activa en la empresa indicada."));
        }

        var status = await companiesApi.GetStatusAsync(command.CompanyId, cancellationToken);
        if (status.Status is "Suspended" or "Deactivated")
        {
            return Result.Failure<ContextTokenResponse>(Error.Forbidden("company_not_active", "La empresa no está activa."));
        }

        var now = TimeProvider.System.GetUtcNow().UtcDateTime;
        var token = tokenService.IssueContextualToken(new ContextualTokenRequest(
            user.Id.Value, command.CompanyId, membership.Id.Value,
            await roleResolver.ResolveMembershipRoleAsync(membership.Id.Value, command.CompanyId, cancellationToken), ["pwd"], session.Id.Value, now, 10));

        return Result.Success(new ContextTokenResponse(token.Token, token.ExpiresAtUtc));
    }

}
