using Budgeting.Api.Infrastructure;

namespace Budgeting.Api.Reports;

/// <summary>
/// The reports (docs/SPEC.md 4.28): four reads over the budget's own figures, with no entity of their own; they change nothing and
/// no budget figure reads them. No handler binds <c>budgetId</c>: the budget is the request's <c>CurrentBudget</c>. Filters are
/// read from the query as text, so <c>accounts=</c> (none) is told apart from <c>accounts</c> left out (the report's default).
/// </summary>
public sealed class ReportsFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration) =>
        services.AddScoped<ReportService>();

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
    }

    public void MapBudgetEndpoints(RouteGroupBuilder budget)
    {
        var reports = budget.MapGroup("/reports").AddEndpointFilter<ApiErrorFilter>()
            // Stored amounts the checked sums cannot add (only data from before amounts were bounded, AmountBounds) answer the
            // budget read's 409 and words, never a bare 500. Inside ApiErrorFilter, which turns the refusal into problem details.
            .AddEndpointFilter(async (context, next) =>
            {
                try
                {
                    return await next(context);
                }
                catch (OverflowException e)
                {
                    throw Budget.BudgetComputation.CouldNotWorkOut(e);
                }
            });
        reports.MapGet("/profit-loss", (HttpRequest request, ReportService service) => service.ProfitLossAsync(request.Query));
        reports.MapGet("/net-worth", (HttpRequest request, ReportService service) => service.NetWorthAsync(request.Query));
        reports.MapGet("/spending", (HttpRequest request, ReportService service) => service.SpendingAsync(request.Query));
        reports.MapGet("/balances", (HttpRequest request, ReportService service) => service.BalancesAsync(request.Query));
    }
}
