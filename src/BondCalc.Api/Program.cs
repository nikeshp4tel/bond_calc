// Placeholder host: only the anonymous liveness endpoint for now.
// Calculation endpoints, validation, auth and CORS arrive in later slices.
var builder = WebApplication.CreateBuilder(args);

var app = builder.Build();

app.MapGet("/health/live", () => Results.Ok()).AllowAnonymous();

app.Run();

/// <summary>Entry point marker, used by WebApplicationFactory in API tests.</summary>
public partial class Program;
