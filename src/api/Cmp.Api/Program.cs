using System.Security.Claims;
using Cmp.Api;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Administration.Application;
using Cmp.Modules.Administration.Infrastructure;
using Cmp.Modules.Audit.Application;
using Cmp.Modules.Audit.Infrastructure;
using Cmp.Modules.Authorization.Application;
using Cmp.Modules.Authorization.Application.Handlers;
using Cmp.Modules.Authorization.Infrastructure;
using Cmp.Modules.BillingDocuments.Infrastructure;
using Cmp.Modules.Companies.Application;
using Cmp.Modules.Companies.Infrastructure;
using Cmp.Modules.Documents.Infrastructure;
using Cmp.Modules.Events.Infrastructure;
using Cmp.Modules.Identity.Application;
using Cmp.Modules.Identity.Application.Handlers;
using Cmp.Modules.Identity.Infrastructure;
using Cmp.Modules.Integrations.Application;
using Cmp.Modules.Integrations.Infrastructure;
using Cmp.Modules.Licenses.Application;
using Cmp.Modules.Licenses.Infrastructure;
using Cmp.Modules.Modules.Infrastructure;
using Cmp.Modules.Notifications.Application;
using Cmp.Modules.Notifications.Infrastructure;
using Cmp.Modules.Privacy.Infrastructure;
using Cmp.Modules.Products.Infrastructure;
using Cmp.Modules.SecurityIncidents.Infrastructure;
using Cmp.Modules.Subscriptions.Infrastructure;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

// W0-T1: host de composición sin lógica. Los módulos registran sus servicios
// y exponen sus endpoints vía Map<Dominio>Endpoints().

// ==== Base de datos (PostgreSQL + RLS, Doc 02 §2.1) ====
var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? "Host=localhost;Database=cmp;Username=cmp_app;Password=cmp_app";

builder.Services.AddSingleton<ITenantContextAccessor, AsyncLocalTenantContextAccessor>();
builder.Services.AddSingleton<TenantSessionInterceptor>();
builder.Services.AddSingleton<IClock, SystemClock>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(new Npgsql.NpgsqlDataSourceBuilder(connectionString).Build());
builder.Services.AddScoped<IOutboxWriter, OutboxWriter>();
builder.Services.AddScoped<IUnitOfWork, EfUnitOfWork>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICorrelationIdAccessor, HttpCorrelationIdAccessor>();
builder.Services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();

builder.Services.AddDbContext<CompaniesDbContext>((sp, options) =>
    options.UseNpgsql(connectionString).AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));
builder.Services.AddDbContext<IdentityDbContext>((sp, options) =>
    options.UseNpgsql(connectionString).AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));
builder.Services.AddDbContext<AuthorizationDbContext>((sp, options) =>
    options.UseNpgsql(connectionString).AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));
builder.Services.AddDbContext<AuditDbContext>((sp, options) =>
    options.UseNpgsql(connectionString).AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));
builder.Services.AddDbContext<EventsDbContext>((sp, options) =>
    options.UseNpgsql(connectionString).AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));
builder.Services.AddDbContext<DocumentsDbContext>((sp, options) =>
    options.UseNpgsql(connectionString).AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));
builder.Services.AddDbContext<ProductsDbContext>((sp, options) =>
    options.UseNpgsql(connectionString).AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));
builder.Services.AddDbContext<ModulesDbContext>((sp, options) =>
    options.UseNpgsql(connectionString).AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));
builder.Services.AddDbContext<SubscriptionsDbContext>((sp, options) =>
    options.UseNpgsql(connectionString).AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));
builder.Services.AddDbContext<BillingDocumentsDbContext>((sp, options) =>
    options.UseNpgsql(connectionString).AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));
builder.Services.AddDbContext<LicensesDbContext>((sp, options) =>
    options.UseNpgsql(connectionString).AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));
builder.Services.AddDbContext<IntegrationsDbContext>((sp, options) =>
    options.UseNpgsql(connectionString).AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));
builder.Services.AddDbContext<PrivacyDbContext>((sp, options) =>
    options.UseNpgsql(connectionString).AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));
builder.Services.AddDbContext<SecurityIncidentsDbContext>((sp, options) =>
    options.UseNpgsql(connectionString).AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));
builder.Services.AddDbContext<NotificationsDbContext>((sp, options) =>
    options.UseNpgsql(connectionString).AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));

// AddDbContext registra cada contexto con su tipo concreto: para que EfUnitOfWork
// los reciba vía IEnumerable<DbContext> se exponen también como DbContext.
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<CompaniesDbContext>());
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<IdentityDbContext>());
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<AuthorizationDbContext>());
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<AuditDbContext>());
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<EventsDbContext>());
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<DocumentsDbContext>());
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<ProductsDbContext>());
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<ModulesDbContext>());
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<SubscriptionsDbContext>());
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<BillingDocumentsDbContext>());
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<LicensesDbContext>());
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<IntegrationsDbContext>());
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<PrivacyDbContext>());
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<NotificationsDbContext>());

builder.Services.AddCompaniesModule();
builder.Services.AddIdentityModule();
builder.Services.AddAuthorizationModule();
builder.Services.AddAuditModule();
builder.Services.AddEventsModule();
builder.Services.AddDocumentsModule();
builder.Services.AddProductsModule();
builder.Services.AddModulesModule();
builder.Services.AddSubscriptionsModule();
builder.Services.AddBillingDocumentsModule();
builder.Services.AddLicensesModule();
builder.Services.AddIntegrationsModule();
builder.Services.AddPrivacyModule();
builder.Services.AddSecurityIncidentsModule();
builder.Services.AddNotificationsModule();
builder.Services.AddAdministrationModule();

// W4-T4: dashboard del CMP Admin (Doc 15 §5.2) — adaptador que agrega contadores
// vía los contratos públicos de los demás módulos; jamás consulta tablas ajenas.
builder.Services.AddScoped<IDashboardCounterSource, PublicApiDashboardCounterSource>();

// W4-T4: resolución de destinatarios de notificaciones (Doc 15 §5.1) — usuarios con
// membresía activa y rol estándar "Company Administrator" (Identity + Authorization).
builder.Services.AddScoped<ICompanyAdministratorResolver, CompanyAdministratorResolver>();

// W3-T6: pepper HMAC M2M sobre el Secret Manager de Identity (Doc 09 §3.2).
builder.Services.AddSingleton<IM2mPepperProvider, SecretVaultM2mPepperProvider>();
builder.Services.AddSingleton<Cmp.Modules.Integrations.Infrastructure.HmacM2mSecretHasher>();
builder.Services.AddSingleton<Cmp.Modules.Integrations.Application.IM2mSecretHasher>(sp =>
    sp.GetRequiredService<Cmp.Modules.Integrations.Infrastructure.HmacM2mSecretHasher>());

// ==== Sondas de salud (Doc 15 §2.3): readiness con las tres dependencias críticas ====
builder.Services.AddHealthChecks()
    .AddCheck<PostgresReadinessHealthCheck>(
        "postgres", tags: [HealthEndpoints.ReadinessTag], timeout: TimeSpan.FromSeconds(3))
    .AddCheck<ObjectStorageReadinessHealthCheck>(
        "object-storage", tags: [HealthEndpoints.ReadinessTag], timeout: TimeSpan.FromSeconds(3))
    .AddCheck<SecretManagerReadinessHealthCheck>(
        "secret-manager", tags: [HealthEndpoints.ReadinessTag], timeout: TimeSpan.FromSeconds(3));

// ==== Puertos reales de Identity/Authorization respaldados por Subscriptions/Products ====
// Reemplaza los adaptadores iniciales ilimitados de W1-T4/W1-T5 (constitution §7.2, Doc 05 §2.2).
builder.Services.AddScoped<IUserQuotaProvider, SubscriptionUserQuotaProvider>();
builder.Services.AddScoped<IContractedCapabilitiesProvider, ContractedCapabilitiesProvider>();
builder.Services.AddSingleton<ILeaseSigningKeyProvider, SecretVaultLeaseSigningKeyProvider>();

// ==== Webhook HTTP sender (Doc 10 §5.2): cliente dedicado para entregas firmadas ====
builder.Services.AddHttpClient<Cmp.Modules.Events.Application.IWebhookHttpSender,
    Cmp.Modules.Events.Infrastructure.WebhookHttpSender>();

// ==== MediatR (Doc 01 §4.3): pipeline con logging, validación y UnitOfWork ====
builder.Services.AddMediatR(cfg =>
{
    cfg.RegisterServicesFromAssemblyContaining<RegisterCompanyCommandHandler>();
    cfg.RegisterServicesFromAssemblyContaining<LoginCommandHandler>();
    cfg.RegisterServicesFromAssemblyContaining<CreateCustomRoleCommandHandler>();
    cfg.RegisterServicesFromAssemblyContaining<RecordAuditEntryCommandHandler>();
    cfg.RegisterServicesFromAssemblyContaining<Cmp.Modules.Products.Application.RegisterProductCommandHandler>();
    cfg.RegisterServicesFromAssemblyContaining<Cmp.Modules.Modules.Application.RegisterProductModuleCommandHandler>();
    cfg.RegisterServicesFromAssemblyContaining<Cmp.Modules.Subscriptions.Application.RegisterSubscriptionCommandHandler>();
    cfg.RegisterServicesFromAssemblyContaining<Cmp.Modules.BillingDocuments.Application.RegisterInvoiceCommandHandler>();
    cfg.RegisterServicesFromAssemblyContaining<Cmp.Modules.Licenses.Application.IssueLicenseCommandHandler>();
    cfg.RegisterServicesFromAssemblyContaining<LoggingBehavior<RegisterCompanyCommand, Guid>>();
    cfg.AddOpenBehavior(typeof(UnitOfWorkBehavior<,>));
    cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
    cfg.AddOpenBehavior(typeof(LoggingBehavior<,>));
});

// ==== Autenticación JWT ES256 (Doc 04 §4.1): valida contra las claves activas ====
// Sin mapeo de claims: los nombres del token (sub, company_id, ...) se leen tal cual.
Microsoft.IdentityModel.JsonWebTokens.JsonWebTokenHandler.DefaultInboundClaimTypeMap.Clear();
builder.Services.AddAuthentication("Smart")
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = "cmp-platform",
            ValidateAudience = true,
            ValidAudience = "cmp-products",
            ValidateIssuerSigningKey = true,
            ValidateLifetime = true,
            ValidAlgorithms = ["ES256"],
            ClockSkew = TimeSpan.FromSeconds(30)
        };

        options.Events = new JwtBearerEvents
        {
            // JWKS propio del módulo Identity (rotación multi-kid, Doc 04 §4.2).
            OnMessageReceived = async context =>
            {
                var jwks = context.HttpContext.RequestServices.GetRequiredService<IJwksProvider>();
                var jwksJson = await jwks.GetJwksJsonAsync(context.HttpContext.RequestAborted);
                context.Options.TokenValidationParameters.IssuerSigningKeys =
                    new JsonWebKeySet(jwksJson).GetSigningKeys();
            }
        };
    })
    .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions,
        Cmp.Api.M2mAuthenticationHandler>(Cmp.Api.M2mAuthenticationHandler.SchemeName, _ => { })
    .AddPolicyScheme("Smart", "Selector de esquema (JWT o M2M)", options =>
    {
        // Enruta al esquema correcto según la forma del token: JWT contextual
        // (3 segmentos) → JwtBearer; token opaco M2M → handler M2M (Doc 09 §4).
        options.ForwardDefaultSelector = context =>
        {
            var authorization = context.Request.Headers.Authorization.ToString();
            if (authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                var token = authorization["Bearer ".Length..].Trim();
                return token.Count(c => c == '.') == 2
                    ? JwtBearerDefaults.AuthenticationScheme
                    : Cmp.Api.M2mAuthenticationHandler.SchemeName;
            }

            return JwtBearerDefaults.AuthenticationScheme;
        };
    });
builder.Services.AddAuthorizationBuilder()
    // W3-T7 (Doc 09 §5.2): el Sync Digest es Modo 2/3 M2M; el esquema M2m
    // autentica Basic (ClientId/Secret) o token M2M opaco, nunca un JWT solo.
    .AddPolicy("M2m", policy => policy
        .AddAuthenticationSchemes(M2mAuthenticationHandler.SchemeName)
        .RequireAuthenticatedUser());

// W4-T7b (constitution §21.4, Doc 05 §4.2): política de reserva (fallback) —
// TODA operación exige un principal autenticado salvo las marcadas explícitamente
// con AllowAnonymous (las 10 operaciones anónimas del contrato cmp-api.v1.yaml).
// Fail-closed: un endpoint nuevo sin .RequireAuthorization() queda protegido por
// defecto; jamás se ejecuta con un contexto de plataforma implícito.
//
// Los tokens restringidos (scope mfa_enrollment / mfa_challenge, Doc 04 §3.1 y
// §6.4) NO satisfacen la política por defecto ni la de reserva: solo la política
// MfaStep (aplicada a /mfa/verify y /mfa/enroll) los admite.
builder.Services.Configure<AuthorizationOptions>(options =>
{
    var unrestricted = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .RequireAssertion(ctx => Cmp.Modules.Identity.Infrastructure.IdentityAuthorizationPolicies.IsUnrestricted(ctx.User))
        .Build();
    options.DefaultPolicy = unrestricted;
    options.FallbackPolicy = unrestricted;
    options.AddPolicy(Cmp.Modules.Identity.Infrastructure.IdentityAuthorizationPolicies.MfaStep, policy => policy
        .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
        .RequireAuthenticatedUser());
});

// ==== Manejo global de errores RFC 9457 con X-Correlation-Id (Doc 09 §6.3) ====
builder.Services.AddProblemDetails(options =>
    options.CustomizeProblemDetails = ctx =>
    {
        var correlationId = ctx.HttpContext.Items.TryGetValue("CorrelationId", out var value) && value is Guid g
            ? g.ToString()
            : ctx.HttpContext.Request.Headers["X-Correlation-Id"].FirstOrDefault()
                ?? Guid.CreateVersion7().ToString();
        ctx.HttpContext.Response.Headers["X-Correlation-Id"] = correlationId;
        ctx.ProblemDetails.Extensions["correlationId"] = correlationId;

        // Todo error RFC 9457 debe exponer un code estable (Doc 09 §6.3).
        if (!ctx.ProblemDetails.Extensions.ContainsKey("code"))
        {
            ctx.ProblemDetails.Extensions["code"] = $"http_{ctx.ProblemDetails.Status ?? 500}";
        }
    });

var app = builder.Build();

// Correlación end-to-end (Doc 09 §6.3): se conserva el header válido entrante o
// se genera un UUID v7; se propaga en la respuesta, ProblemDetails y TenantContext.
app.Use(async (context, next) =>
{
    var incoming = context.Request.Headers["X-Correlation-Id"].FirstOrDefault();
    var correlationId = Guid.TryParse(incoming, out var parsed) ? parsed : Guid.CreateVersion7();
    context.Items["CorrelationId"] = correlationId;
    context.Response.Headers["X-Correlation-Id"] = correlationId.ToString();
    await next();
});

app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    await Results.Problem(
        statusCode: StatusCodes.Status500InternalServerError,
        title: "Error interno",
        detail: "Error interno del servicio.",
        extensions: new Dictionary<string, object?> { ["code"] = "internal_error" })
        .ExecuteAsync(context);
}));
app.UseStatusCodePages(async context =>
{
    var status = context.HttpContext.Response.StatusCode;
    var code = status switch
    {
        StatusCodes.Status400BadRequest => "bad_request",
        StatusCodes.Status401Unauthorized => "unauthorized",
        StatusCodes.Status403Forbidden => "forbidden",
        StatusCodes.Status404NotFound => "not_found",
        StatusCodes.Status405MethodNotAllowed => "method_not_allowed",
        StatusCodes.Status409Conflict => "conflict",
        _ => $"http_{status}",
    };
    await Results.Problem(
        statusCode: status,
        title: code,
        extensions: new Dictionary<string, object?> { ["code"] = code })
        .ExecuteAsync(context.HttpContext);
});
if (app.Environment.IsEnvironment("Testing"))
{
    // Diagnóstico en pruebas: registra la excepción real (solo Testing).
    app.Use(async (context, next) =>
    {
        try
        {
            await next();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[E2E-DIAG] {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
            throw;
        }
    });
}
app.UseAuthentication();
app.UseAuthorization();

// W3-T6 (Doc 09 §4.3.1): enforcement de capacidades M2M tras la autenticación.
app.UseMiddleware<Cmp.Api.CapabilityEnforcementMiddleware>();

// ==== Middleware de población de ITenantContextAccessor desde los claims del JWT ====
// Debe correr DESPUÉS de UseAuthentication para que context.User esté poblado.
app.Use(async (context, next) =>
{
    var accessor = context.RequestServices.GetRequiredService<ITenantContextAccessor>();
    if (context.User.Identity?.IsAuthenticated == true)
    {
        var sub = context.User.FindFirstValue("sub");
        var companyId = context.User.FindFirstValue("company_id");
        var membershipId = context.User.FindFirstValue("membership_id");

        var correlationId = context.Items.TryGetValue("CorrelationId", out var item) && item is Guid g
            ? g
            : Guid.CreateVersion7();
        accessor.SetContext(new TenantContext(
            CompanyId: string.IsNullOrEmpty(companyId) ? null : Guid.Parse(companyId),
            UserId: string.IsNullOrEmpty(sub) ? null : Guid.Parse(sub),
            MembershipId: string.IsNullOrEmpty(membershipId) ? null : Guid.Parse(membershipId),
            // W4-T7b: el claim role lleva el nombre canónico del rol (Doc 05 §3,
            // p. ej. "CMP Admin Full"); antes se comparaba con un valor que nunca
            // se emitía y el contexto de plataforma jamás se activaba desde el JWT.
            // Solo CMP Admin Full activa el bypass de plataforma: Operational y
            // Privacy Administrator tienen permisos acotados (Doc 05 §3.1, I-4,
            // I12-I14) y no deben heredar las operaciones exclusivas de Full.
            IsPlatformAdmin: Cmp.Modules.Authorization.Domain.StandardRoles.ActivatesPlatformContext(
                context.User.FindFirstValue("role")),
            CorrelationId: correlationId));
    }
    else
    {
        // Fail-closed (Doc 03 §4.1): cada request anónimo arranca con contexto
        // vacío. Sin este reset, el ExecutionContext del host puede filtrar el
        // AsyncLocal del request anterior y contaminar peticiones anónimas
        // (p. ej. onboarding multi-empresa en el host de pruebas en memoria).
        accessor.Clear();
    }

    await next();
});

app.MapOpenApi();
app.MapHealthEndpoints();
app.MapIdentityEndpoints();
app.MapCompaniesEndpoints();
app.MapAuthorizationEndpoints();
app.MapAuditEndpoints();
app.MapEventsEndpoints();
app.MapDocumentsEndpoints();
app.MapProductsEndpoints();
app.MapCapabilityReviewEndpoints();
app.MapModulesEndpoints();
app.MapSubscriptionsEndpoints();
app.MapBillingDocumentsEndpoints();
app.MapSubscriptionLifecycleEndpoints();
app.MapLicensesEndpoints();
app.MapIntegrationsEndpoints();
app.MapPrivacyEndpoints();
app.MapSecurityIncidentEndpoints();
app.MapNotificationsEndpoints();
app.MapAdministrationEndpoints();

// Inicialización de claves de firma ES256 (Doc 04 §4.2): genera la clave activa
// si no existe (rotación multi-kid con claves retiradas conservadas en el vault).
using (var scope = app.Services.CreateScope())
{
    var keyManager = scope.ServiceProvider.GetRequiredService<IJwtSigningKeyManager>();
    await keyManager.EnsureSigningKeysAsync();
}

// W3-T6: inicialización del pepper HMAC M2M (fail-fast si el vault no responde).
await app.Services.GetRequiredService<Cmp.Modules.Integrations.Infrastructure.HmacM2mSecretHasher>()
    .InitializeAsync();

app.Run();
