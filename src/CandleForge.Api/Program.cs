using CandleForge.Api;
using CandleForge.Api.Authentication;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddApiContracts();
builder.Services.AddAdminAuthentication(builder.Configuration, builder.Environment);
var app = builder.Build();
app.UseAdminAuthentication();
app.MapAuthenticationEndpoints();

// Keep documentation under /api so the existing Vite and Nginx proxies serve it.
app.MapOpenApi("/api/openapi/{documentName}.json").AllowAnonymous();

// Liveness only: this endpoint does not check persistence or external providers.
app.MapGet("/api/health", () => TypedResults.Ok(new HealthResponse("healthy")))
    .AllowAnonymous()
    .WithName("GetHealth")
    .WithSummary("Check API liveness")
    .WithDescription("Reports that the HTTP host responds. Does not check the database, migrations or market-data providers.");

await app.RunAsync();

public sealed record HealthResponse(string Status);

// Expose the entry point to in-process HTTP integration tests.
public partial class Program;
