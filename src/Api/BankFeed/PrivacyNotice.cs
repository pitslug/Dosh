using System.Text.Encodings.Web;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// The privacy notice served at <c>/privacy</c> (docs/SPEC.md 4.17). The words are the owner-approved template of
/// <c>mockups/privacy.html</c> (approved 6 December 2026), with the operator's name and contact and the app's display name
/// filled in; it is the instance's own notice, not legal advice. <c>BankFeedPrivacyTests</c> asserts the visible text
/// section by section, so a change here is a change of approved wording: change the mock-up first. No script and no
/// external resource: the page's content security policy allows inline style only. Every value is HTML-encoded, and the
/// contact's <c>mailto:</c> address is percent-encoded first.
/// </summary>
public static class PrivacyNotice
{
    /// <summary>The date the wording last changed, shown on the page.</summary>
    public const string LastChanged = "6 December 2026";

    public static string Render(string appName, string operatorName, string operatorContact)
    {
        var html = HtmlEncoder.Default;
        var app = html.Encode(appName);
        var name = html.Encode(operatorName);
        var contact = html.Encode(operatorContact);
        var mailto = html.Encode(MailTo(operatorContact));
        return $$"""
            <!DOCTYPE html>
            <html lang="en-AU">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>Privacy notice · {{app}}</title>
            <style>
              body { font: 16px/1.55 system-ui, -apple-system, "Segoe UI", sans-serif; color: #1d2125; background: #fff; margin: 0; }
              main { max-width: 42rem; margin: 0 auto; padding: 2.5rem 1.25rem 4rem; }
              h1 { font-size: 1.6rem; margin: 0 0 .25rem; }
              h2 { font-size: 1.1rem; margin: 2rem 0 .4rem; }
              p, li { margin: .4rem 0; }
              .meta { color: #5c6670; font-size: .9rem; margin-bottom: 1.5rem; }
              a { color: #1f5fbf; }
            </style>
            </head>
            <body>
            <main>
              <h1>Privacy notice</h1>
              <p class="meta">This instance of {{app}} · Last changed {{LastChanged}}</p>

              <p>This is a private, self-hosted copy of {{app}}, a household budgeting app. It is run by <b>{{name}}</b> for their own
                household. This notice explains what happens to bank information that reaches it.</p>

              <h2>Who to contact</h2>
              <p>{{name}}, <a href="{{mailto}}">{{contact}}</a>. Ask here about anything in this notice, or to see,
                correct or delete your information.</p>

              <h2>What is collected</h2>
              <p>If you choose to connect a bank account, this instance receives that account's name, type, balance and transactions
                (date, amount, description and the bank's reference for each).</p>
              <p>It receives this only through openfeed, an accredited Consumer Data Right recipient, after you give consent at openfeed
                and at your bank. Your bank sign-in details are never given to this instance or to the person who runs it.</p>

              <h2>Why</h2>
              <p>Only to show and budget your household's money in this instance. It is not used for anything else.</p>

              <h2>Where it is kept, and who sees it</h2>
              <ul>
                <li>It is stored in this instance's own database, on equipment the person above runs.</li>
                <li>Only people that person has given access to this budget can see it.</li>
                <li>It is never sold, never shared with anyone else, and never used for advertising.</li>
                <li>This instance sends it nowhere else, in Australia or overseas. Copies in this instance's backups are kept the same
                  way.</li>
                <li>openfeed keeps its own copy, under its own privacy policy and the Consumer Data Right rules.</li>
              </ul>

              <h2>Which law applies</h2>
              <p>Once your information reaches this instance it is handled under the Privacy Act 1988 and the Australian Privacy
                Principles, not the Consumer Data Right rules.</p>

              <h2>Stopping, seeing, correcting or deleting</h2>
              <ul>
                <li>You can withdraw consent at any time, at openfeed or at your bank. No new information arrives after that.</li>
                <li>What is already here stays until it is deleted. Withdrawing consent does not remove it.</li>
                <li>To see or correct what is held, or to have it deleted, contact the person above. Deleting the budget removes
                  everything in it.</li>
              </ul>

              <h2>If something goes wrong</h2>
              <p>If your information is accessed without permission, the person above will tell you and openfeed as soon as possible,
                and will notify the Office of the Australian Information Commissioner where the law requires it.</p>

              <h2>Complaints</h2>
              <p>To complain about how your information is handled, contact the person above. If you are not satisfied with the answer,
                you can complain to the Office of the Australian Information Commissioner at
                <a href="https://www.oaic.gov.au">oaic.gov.au</a>.</p>
            </main>
            </body>
            </html>

            """;
    }

    /// <summary>
    /// A <c>mailto:</c> address with the local part and the domain each percent-encoded. The contact has exactly one
    /// <c>@</c> (the operator rule); anything else is encoded whole.
    /// </summary>
    internal static string MailTo(string contact)
    {
        var at = contact.LastIndexOf('@');
        return at < 0
            ? "mailto:" + Uri.EscapeDataString(contact)
            : "mailto:" + Uri.EscapeDataString(contact[..at]) + "@" + Uri.EscapeDataString(contact[(at + 1)..]);
    }
}
