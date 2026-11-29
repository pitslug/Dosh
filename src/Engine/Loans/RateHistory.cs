namespace Budgeting.Engine.Loans;

/// <summary>A loan's interest rate from a given date.</summary>
/// <param name="From">The first day the rate applies.</param>
/// <param name="BasisPoints">The annual rate in basis points (5.50% is 550).</param>
public readonly record struct RateChange(DateOnly From, int BasisPoints);

/// <summary>A loan's rate history (spec 2.5). Immutable once built.</summary>
public sealed class RateHistory
{
    private readonly RateChange[] _changes;

    /// <summary>Builds a rate history from changes given in any order.</summary>
    /// <exception cref="ArgumentException">Two changes share a date.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A rate is negative.</exception>
    public RateHistory(IEnumerable<RateChange> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        _changes = changes.OrderBy(c => c.From).ToArray();
        for (var i = 0; i < _changes.Length; i++)
        {
            if (_changes[i].BasisPoints < 0)
                throw new ArgumentOutOfRangeException(nameof(changes), $"The rate from {_changes[i].From} is negative.");
            if (i > 0 && _changes[i].From == _changes[i - 1].From)
                throw new ArgumentException($"Two rates start on {_changes[i].From}.", nameof(changes));
        }
    }

    /// <summary>The changes in date order.</summary>
    public IReadOnlyList<RateChange> Changes => _changes;

    /// <summary>
    /// The rate in force on a date: the latest change on or before it, or null if the date is before the first change.
    /// </summary>
    public int? RateOn(DateOnly date)
    {
        int? rate = null;
        foreach (var change in _changes)
        {
            if (change.From > date) break;
            rate = change.BasisPoints;
        }
        return rate;
    }
}
