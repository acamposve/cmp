using Cmp.Modules.Authorization.Infrastructure;
using Cmp.Modules.Companies.Infrastructure;
using Cmp.Modules.Identity.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// W0-T1: host de composición sin lógica. Los módulos registran sus servicios
// y exponen sus endpoints vía Map<Dominio>Endpoints().
builder.Services.AddOpenApi();
builder.Services.AddIdentityModule();
builder.Services.AddAuthorizationModule();

var app = builder.Build();

app.MapOpenApi();
app.MapGet("/health", () => Results.Ok(new { status = "Healthy" }));
app.MapIdentityEndpoints();
app.MapCompaniesEndpoints();
app.MapAuthorizationEndpoints();

app.Run();
