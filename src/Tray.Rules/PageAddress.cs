using System.Globalization;
using System.Security.Cryptography;

namespace Budgeting.Tray.Rules;

/// <summary>
/// The address the tray opens in the browser (docs/SPEC.md 4.34 "Pages left behind"): the page at the server's port, with a
/// random mark, so the browser has never seen it and no copy it kept can answer in the server's place. The server empties the
/// browser's cache on that answer, and the page takes the mark out of its address.
/// </summary>
public static class PageAddress
{
    /// <summary>The mark's name in the query, as the server (<c>ServiceWorkerFeature</c>) and the page (<c>openedAddress.ts</c>) know it.</summary>
    public const string OpenedQuery = "opened";

    /// <summary>A new address each time. Every place that opens the browser takes it from here.</summary>
    public static string New(int port) =>
        "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + "/?" + OpenedQuery + "=" + RandomNumberGenerator.GetHexString(32, lowercase: true);
}
