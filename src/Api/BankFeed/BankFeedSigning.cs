using System.Security.Cryptography;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// The two bank feed private keys, loaded for signing (docs/SPEC.md 4.17 and 4.18): <see cref="Client"/> signs the
/// <c>private_key_jwt</c> client assertion and <see cref="Dpop"/> signs DPoP proofs. Made only by
/// <see cref="BankFeedKeys.LoadSigning"/>, and only from a <c>ready</c> pair. <see cref="ClientKid"/> is the client key's
/// RFC 7638 thumbprint (the published <c>kid</c>); <see cref="DpopThumbprint"/> is the DPoP key's, which a connection
/// records so a replaced key is noticed. Dispose it when the work is done; neither key is ever logged or returned.
/// </summary>
public sealed class BankFeedSigning : IDisposable
{
    internal BankFeedSigning(RSA client, RSA dpop, string clientKid, string dpopThumbprint)
    {
        Client = client;
        Dpop = dpop;
        ClientKid = clientKid;
        DpopThumbprint = dpopThumbprint;
    }

    public RSA Client { get; }
    public RSA Dpop { get; }
    public string ClientKid { get; }
    public string DpopThumbprint { get; }

    public void Dispose()
    {
        Client.Dispose();
        Dpop.Dispose();
    }
}
