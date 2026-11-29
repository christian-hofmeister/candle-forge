var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

// Liveness only: this endpoint does not check persistence or external providers.
app.MapGet("/api/health", () => Results.Ok(new { status = "healthy" }));

await app.RunAsync();
