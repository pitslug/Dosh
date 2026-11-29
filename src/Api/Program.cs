using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddSecretFiles();

builder.Services.AddDbContext<AppDbContext>((sp, options) =>
    DatabaseSetup.Configure(options, sp.GetRequiredService<IConfiguration>()));
builder.Services.AddAuthentication();
builder.Services.AddAuthorization();
builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.CamelCase)));

var features = FeatureDiscovery.FindAll();
foreach (var feature in features) feature.AddServices(builder.Services, builder.Configuration);

var app = builder.Build();

await DatabaseSetup.InitialiseAsync(app.Services);

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/api/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();

// Everything under /api needs a signed-in user unless an endpoint opts out.
var api = app.MapGroup("/api").RequireAuthorization();
foreach (var feature in features) feature.MapEndpoints(api);

// Unknown /api paths are a 404, not the web client.
app.MapFallback("/api/{**rest}", () => Results.NotFound()).AllowAnonymous();
app.MapFallbackToFile("index.html").AllowAnonymous();

app.Run();

public partial class Program;
