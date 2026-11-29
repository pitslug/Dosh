using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddSecretFiles();

builder.Services.AddDbContext<AppDbContext>((sp, options) =>
    DatabaseSetup.Configure(options, sp.GetRequiredService<IConfiguration>()));
builder.Services.AddProblemDetails();
builder.Services.AddAuthentication();
builder.Services.AddAuthorization();
builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.CamelCase)));

var features = FeatureDiscovery.FindAll();
foreach (var feature in features) feature.AddServices(builder.Services, builder.Configuration);

var app = builder.Build();

await DatabaseSetup.InitialiseAsync(app.Services);

// Bare error statuses (a body that will not bind, an unknown route) still get a problem-details body.
app.UseStatusCodePages();

app.UseDefaultFiles();
app.UseStaticFiles();
// Cross-site request guard: a browser will not add a custom header to a cross-site form post or
// simple request, so requiring one on every state-changing API call blocks forged requests.
app.Use(async (context, next) =>
{
    var request = context.Request;
    var changesState = !(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method));
    if (changesState && request.Path.StartsWithSegments("/api") && request.Headers["X-Requested-With"] != "fetch")
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new { title = "Missing request header", detail = "State-changing API calls must send X-Requested-With: fetch.", status = 400 });
        return;
    }
    await next();
});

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
