var builder = WebApplication.CreateBuilder(args);

// W0-T1: host de composición sin lógica. Los módulos registran sus servicios
// y exponen sus endpoints vía Map<Dominio>Endpoints() en waves posteriores.
builder.Services.AddOpenApi();

var app = builder.Build();

app.MapOpenApi();
app.MapGet("/health", () => Results.Ok(new { status = "Healthy" }));

app.Run();
