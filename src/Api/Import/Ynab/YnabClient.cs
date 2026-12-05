using System.Net;
using System.Net.Http.Headers;
using Budgeting.Api.Accounts;
using Budgeting.Api.Infrastructure;

namespace Budgeting.Api.Import.Ynab;

/// <summary>
/// Makes the HTTP handler for requests to the source. Production gets a plain handler that follows no redirects, keeps
/// no cookies and uses no proxy settings from the request; tests swap in a stub through this factory (SPEC 4.11).
/// </summary>
public class YnabHttpHandlerFactory
{
    public virtual HttpMessageHandler Create() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        // No proxy from the environment can change where the token goes.
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(15),
    };
}

/// <summary>
/// Reads from the source's API: only the fixed address, only GET, the token set on each request (never a default header,
/// never in a URL), redirects never followed, a 60 second timeout, and no logging handlers. Every failure is one of a few
/// fixed problems that never repeat the token or the provider's answer.
/// </summary>
public sealed class YnabClient(YnabHttpHandlerFactory handlers)
{
    public const string BaseAddress = "https://api.ynab.com/v1";
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    public const string TokenRefused = "YNAB did not accept that token.";
    public const string LimitReached = "YNAB's hourly limit has been reached. Try again later.";
    public const string Unreachable = "YNAB could not be reached.";
    public const string Unreadable = "YNAB's answer could not be read.";
    public const string TooLarge = "YNAB's answer is too large to import.";

    /// <summary>The problem codes of an answer that could not be read and of one over the size limit (a plain unreachable 502 has none).</summary>
    public const string UnreadableCode = "source-unreadable";
    public const string TooLargeCode = "source-too-large";

    private static ApiProblem UnreadableAnswer() => ApiProblem.BadGateway(Unreadable, UnreadableCode);

    private static ApiProblem TooLargeAnswer() => ApiProblem.BadGateway(TooLarge, TooLargeCode);

    /// <summary>Every plan this token can read.</summary>
    public async Task<List<YnabPlanSummary>> PlansAsync(string token, CancellationToken ct)
    {
        var answer = await GetAsync<YnabEnvelope<YnabPlanListData>>(token, BaseAddress + "/plans", ct);
        return answer.Data?.Plans ?? throw UnreadableAnswer();
    }

    /// <summary>One whole plan. The id is a parsed UUID, so nothing a request sends can change the address's shape.</summary>
    public async Task<YnabPlan> PlanAsync(string token, Guid planId, CancellationToken ct)
    {
        var answer = await GetAsync<YnabEnvelope<YnabPlanData>>(token, BaseAddress + "/plans/" + planId.ToString("D"), ct);
        return answer.Data?.Plan ?? throw UnreadableAnswer();
    }

    private async Task<T> GetAsync<T>(string token, string address, CancellationToken requestAborted) where T : class
    {
        // One limit for the whole exchange, body included; HttpClient's own timeout stops at the headers.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
        timeout.CancelAfter(Timeout);
        var ct = timeout.Token;
        using var client = new HttpClient(handlers.Create(), disposeHandler: true) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is OperationCanceledException && !requestAborted.IsCancellationRequested))
        {
            throw ApiProblem.BadGateway(Unreachable);
        }

        using (response)
        {
            switch (response.StatusCode)
            {
                case HttpStatusCode.OK:
                    break;
                case HttpStatusCode.Unauthorized:
                    throw ApiProblem.BadInput(TokenRefused);
                case HttpStatusCode.TooManyRequests:
                    throw ApiProblem.Unavailable(LimitReached);
                default:
                    // Includes every redirect: it is never followed, so the token never goes anywhere else.
                    throw ApiProblem.BadGateway(Unreachable);
            }
            if (response.Content.Headers.ContentLength > YnabJson.MaxBytes) throw TooLargeAnswer();

            try
            {
                await using var body = await response.Content.ReadAsStreamAsync(ct);
                return await YnabJson.ReadAsync<T>(body, ct);
            }
            catch (YnabAnswerUnreadableException unreadable)
            {
                throw unreadable.TooLarge ? TooLargeAnswer() : UnreadableAnswer();
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is OperationCanceledException && !requestAborted.IsCancellationRequested))
            {
                throw ApiProblem.BadGateway(Unreachable);
            }
        }
    }
}
