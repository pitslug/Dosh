using Budgeting.Api.Budgets;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Logging;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddSecretFiles();
builder.Logging.AddAppLogging(); // LOG_LEVEL and LOG_FORMAT, docs/SPEC.md 6.1

// The budget a request works in (docs/SPEC.md 4.10). The context reads it for every query, so it is never pooled.
builder.Services.AddScoped<CurrentBudget>();
if (DatabaseSetup.IsSqlite(builder.Configuration))
    builder.Services.AddDbContext<AppDbContext, SqliteAppDbContext>((sp, options) =>
        DatabaseSetup.Configure(options, sp.GetRequiredService<IConfiguration>()));
else
    builder.Services.AddDbContext<AppDbContext>((sp, options) =>
        DatabaseSetup.Configure(options, sp.GetRequiredService<IConfiguration>()));
builder.Services.AddProblemDetails(RequestLog.NoteProblems);
builder.Services.AddAuthentication();
builder.Services.AddAuthorization();
// A request names every choice by its word: a number or a numeric string for an enum is refused, so a value outside the
// enum can never be stored and break a later read. A body that will not bind is a 400 problem (RequestLog.NoteProblems).
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new EnumWordsConverter()));

var features = FeatureDiscovery.FindAll();
foreach (var feature in features) feature.AddServices(builder.Services, builder.Configuration);

var app = builder.Build();
LogSettings.Check(app.Configuration);

DatabaseReady database;
try
{
    database = await DatabaseSetup.InitialiseAsync(app.Services);
}
catch (Exception ex) when (StartupFailure.IsReportable(ex))
{
    return await StartupFailure.ReportAsync(app, ex, StartupFailure.Stage.Database); // one log line, never the message
}
StartupSummary.WriteWhenStarted(app, database);

// Outermost, so it sees every status and any exception nothing else handled.
app.UseRequestLog();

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
        await RequestLog.WriteProblemAsync(context, StatusCodes.Status400BadRequest, "Missing request header", "State-changing API calls must send X-Requested-With: fetch.");
        return;
    }
    await next();
});

app.UseAuthentication();
app.UseAuthorization();

// On the Windows app it echoes the tray's proof, so the tray knows its own server (docs/SPEC.md 4.34, HealthProof).
app.MapGet("/api/health", (HttpContext context, Budgeting.Api.About.HealthProof proof) =>
{
    proof.Stamp(context.Response);
    return Results.Ok(new { status = "ok" });
}).AllowAnonymous();

// Everything under /api needs a signed-in user unless an endpoint opts out.
var api = app.MapGroup("/api").RequireAuthorization();
foreach (var feature in features) feature.MapEndpoints(api);

// Budget data lives under one budget (docs/SPEC.md 4.10). The access filter is the group's own, so it runs before
// any handler and before each feature's ApiErrorFilter. The route has no guid constraint: a malformed id reaches
// the filter and gets the same 404 as an unknown budget.
var budget = api.MapGroup("/budgets/{budgetId}").AddEndpointFilter<BudgetAccessFilter>();
foreach (var feature in features) feature.MapBudgetEndpoints(budget);

// Anonymous routes outside /api, mapped by features on the app itself, before the fallbacks (PublicRoutesTests).
foreach (var feature in features) feature.MapPublicEndpoints(app);

// Unknown /api paths are a 404, not the web client.
app.MapFallback("/api/{**rest}", () => Results.NotFound()).AllowAnonymous();
app.MapFallbackToFile("index.html").AllowAnonymous();

// Started here, not with RunAsync: RunAsync disposes the host, and its logger, before a start failure reaches a catch,
// so the failure could not be reported in the app's own format.
try
{
    await app.StartAsync();
}
catch (Exception ex) when (StartupFailure.IsReportable(ex))
{
    return await StartupFailure.ReportAsync(app, ex, StartupFailure.Stage.Run);
}
await app.WaitForShutdownAsync();
await app.DisposeAsync();
return 0;

public partial class Program;
