using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Identity.Application;
using Cmp.Modules.Identity.Application.Handlers;
using Cmp.Modules.Identity.Domain;
using Cmp.Modules.Identity.PublicApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Cmp.Modules.Identity.Infrastructure;

/// <summary>
/// Registro DI del módulo Identity (Doc 01 §4.4): el host de composición llama a
/// AddIdentityModule() y MapIdentityEndpoints(). Sin lógica de negocio aquí.
/// </summary>
public static class IdentityModuleExtensions
{
    public static IServiceCollection AddIdentityModule(this IServiceCollection services)
    {
        // ==== Puertos de autenticación (Doc 04 §§3-6) ====
        services.AddSingleton<ILoginThrottle, InMemoryLoginThrottle>();
        services.AddSingleton<IMfaChallengeStore, InMemoryMfaChallengeStore>();
        services.AddSingleton<IPendingMfaEnrollmentStore, InMemoryPendingMfaEnrollmentStore>();

        // W4-T7b: claim role desde el directorio de administradores de plataforma
        // (fail-closed) y las asignaciones de Authorization (Doc 05 §3).
        services.AddOptions<Auth.PlatformAdministratorsOptions>()
            .BindConfiguration(Auth.PlatformAdministratorsOptions.SectionName);
        services.AddScoped<IContextRoleResolver, Auth.ContextRoleResolver>();
        services.AddSingleton<IEmailCodeGenerator, EmailCodeGenerator>();
        services.AddSingleton<IMfaPolicy, DefaultMfaPolicy>();
        services.AddSingleton<IUserQuotaProvider, UnlimitedUserQuotaProvider>();

        // ==== JWT ES256 + JWKS (Doc 04 §4.1-§4.2) ====
        services.AddSingleton<ISecretVault, InMemorySecretVault>();
        services.AddSingleton<IJwtSigningKeyManager, Es256SigningKeyManager>();
        services.AddSingleton<IJwksProvider, Es256JwksProvider>();
        services.AddSingleton<IJwtTokenService>(sp => new Es256JwtTokenService(
            sp.GetRequiredService<ISecretVault>(),
            sp.GetRequiredService<IJwtSigningKeyManager>(),
            issuer: "cmp-platform",
            audience: "cmp-products",
            accessTokenMinutes: 10));

        // ==== Criptografía (W1-T3) ====
        services.AddSingleton<IPasswordHasher, Argon2idPasswordHasher>();
        services.AddSingleton<IPiiEncryptor, PiiEncryptor>();
        services.AddSingleton<IUserKeyManager, UserKeyManager>();
        services.AddSingleton<ITotpService, TotpService>();

        // ==== Break-glass (Doc 04 §4.4) ====
        services.AddSingleton<BreakGlassService>();

        // ==== Repositorios ====
        services.AddScoped<IGlobalUserRepository, GlobalUserRepository>();
        services.AddScoped<IInvitationRepository, InvitationRepository>();
        services.AddScoped<IUserSessionRepository, UserSessionRepository>();
        services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
        services.AddScoped<IPasswordRecoveryTokenRepository, PasswordRecoveryTokenRepository>();

        // ==== Public API (consumo inter-módulo, W1-T6) ====
        services.AddScoped<IIdentityApi, IdentityApi>();
        services.AddScoped<IIdentityPrivacyApi, IdentityPrivacyApi>();

        // ==== Handlers de MediatR ====
        services.AddScoped<ICommandHandler<RegisterGlobalUserCommand, Guid>, RegisterGlobalUserCommandHandler>();
        services.AddScoped<ICommandHandler<LoginCommand, LoginResponse>, LoginCommandHandler>();
        services.AddScoped<ICommandHandler<SelectContextCommand, ContextTokenResponse>, SelectContextCommandHandler>();
        services.AddScoped<ICommandHandler<SwitchContextCommand, ContextTokenResponse>, SwitchContextCommandHandler>();
        services.AddScoped<ICommandHandler<VerifyMfaCommand, ContextTokenResponse>, VerifyMfaCommandHandler>();
        services.AddScoped<ICommandHandler<EnrollMfaCommand, EnrollMfaResponse>, EnrollMfaCommandHandler>();
        services.AddScoped<ICommandHandler<RefreshTokenCommand, RefreshResponse>, RefreshTokenCommandHandler>();
        services.AddScoped<ICommandHandler<LogoutCommand>, LogoutCommandHandler>();
        services.AddScoped<ICommandHandler<PasswordRecoveryCommand>, PasswordRecoveryCommandHandler>();
        services.AddScoped<ICommandHandler<ResetPasswordCommand>, ResetPasswordCommandHandler>();
        services.AddScoped<ICommandHandler<BreakGlassLoginCommand, BreakGlassResponse>, BreakGlassLoginCommandHandler>();
        services.AddScoped<ICommandHandler<CreateInvitationCommand, InvitationResponse>, CreateInvitationCommandHandler>();
        services.AddScoped<ICommandHandler<AcceptInvitationCommand, AcceptInvitationResponse>, AcceptInvitationCommandHandler>();
        services.AddScoped<ICommandHandler<CancelInvitationCommand>, CancelInvitationCommandHandler>();
        services.AddScoped<IQueryHandler<ListSessionsQuery, IReadOnlyList<SessionInfo>>, ListSessionsQueryHandler>();
        services.AddScoped<IQueryHandler<ListCompanyMembersQuery, IReadOnlyList<CompanyMemberResponse>>, ListCompanyMembersQueryHandler>();
        services.AddScoped<ICommandHandler<RevokeSessionCommand>, RevokeSessionCommandHandler>();

        return services;
    }
}
