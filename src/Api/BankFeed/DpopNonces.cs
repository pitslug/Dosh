using System.Collections.Concurrent;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// The latest DPoP nonce each endpoint gave (docs/SPEC.md 4.18), keyed by the endpoint's <see cref="DpopProof.Htu"/>.
/// Held in memory only (a singleton); a restart simply asks again.
/// </summary>
public sealed class DpopNonces
{
    private const int Limit = 64;
    private readonly ConcurrentDictionary<string, string> _latest = new(StringComparer.Ordinal);

    public string? For(string endpoint) => _latest.TryGetValue(endpoint, out var nonce) ? nonce : null;

    public void Remember(string endpoint, string nonce)
    {
        if (!_latest.ContainsKey(endpoint) && _latest.Count >= Limit) _latest.Clear();
        _latest[endpoint] = nonce;
    }
}
