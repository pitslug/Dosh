namespace Budgeting.Api.Infrastructure;

/// <summary>
/// The one check on an amount a request brings in (AGENTS.md: amounts from outside are bounded before they are saved, because
/// the engine's arithmetic is checked): within <see cref="Import.ImportPlanner.MaxCents"/> either way. Every write path that
/// stores a transaction amount, a split line, an opening figure, a valuation, a reconcile's bank balance or a loan repayment
/// asks it (a transaction and its lines through <see cref="Transactions.TransactionShape.Check"/>), so one absurd figure cannot
/// make every budget read throw.
/// </summary>
public static class AmountBounds
{
    /// <summary>The words after the subject: "{subject} is beyond the largest amount the app can hold."</summary>
    public const string BeyondWords = "is beyond the largest amount the app can hold.";

    /// <summary>Whether the amount is within the bound either way.</summary>
    public static bool Holds(long cents) => cents is >= -Import.ImportPlanner.MaxCents and <= Import.ImportPlanner.MaxCents;

    /// <summary>"{subject} is beyond the largest amount the app can hold.", for example "The amount is beyond ...".</summary>
    public static string Beyond(string subject) => $"{subject} {BeyondWords}";

    /// <summary>The amount, or a 400 in plain words naming <paramref name="subject"/> when it is beyond the bound.</summary>
    public static long Require(long cents, string subject) => Holds(cents) ? cents : throw ApiProblem.BadInput(Beyond(subject));
}
