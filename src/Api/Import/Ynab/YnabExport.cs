using System.Text.Json;

namespace Budgeting.Api.Import.Ynab;

// The source's export, as read from its API (specification 1.92.0, read 30 November 2026). Every field is nullable:
// the source is untrusted, and the planner checks each value before anything uses it. Amounts are milliunits.

public sealed class YnabEnvelope<T>
{
    public T? Data { get; init; }
}

public sealed class YnabPlanListData
{
    public List<YnabPlanSummary>? Plans { get; init; }
}

public sealed class YnabPlanSummary
{
    public string? Id { get; init; }
    public string? Name { get; init; }
    public string? FirstMonth { get; init; }
    public string? LastMonth { get; init; }
}

public sealed class YnabPlanData
{
    public YnabPlan? Plan { get; init; }
}

public sealed class YnabCurrencyFormat
{
    public string? IsoCode { get; init; }
    public int? DecimalDigits { get; init; }
}

/// <summary>A whole plan: the summary fields and every list, transactions and their lines flat and joined by id.</summary>
public sealed class YnabPlan
{
    public string? Id { get; init; }
    public string? Name { get; init; }
    public YnabCurrencyFormat? CurrencyFormat { get; init; }
    public List<YnabAccount>? Accounts { get; init; }
    public List<YnabPayee>? Payees { get; init; }
    public List<YnabCategoryGroup>? CategoryGroups { get; init; }
    public List<YnabCategory>? Categories { get; init; }
    public List<YnabMonth>? Months { get; init; }
    public List<YnabTransaction>? Transactions { get; init; }
    public List<YnabSubtransaction>? Subtransactions { get; init; }
    public List<YnabScheduledTransaction>? ScheduledTransactions { get; init; }
}

public sealed class YnabAccount
{
    public string? Id { get; init; }
    public string? Name { get; init; }
    public string? Type { get; init; }
    public bool? OnBudget { get; init; }
    public bool? Closed { get; init; }
    public long? Balance { get; init; }
    public long? ClearedBalance { get; init; }
    public long? UnclearedBalance { get; init; }
    public string? LastReconciledAt { get; init; }
    public bool? Deleted { get; init; }
}

public sealed class YnabPayee
{
    public string? Id { get; init; }
    public string? Name { get; init; }
    public string? TransferAccountId { get; init; }
    public bool? Deleted { get; init; }
}

public sealed class YnabCategoryGroup
{
    public string? Id { get; init; }
    public string? Name { get; init; }
    public bool? Hidden { get; init; }
    public bool? Internal { get; init; }
    public bool? Deleted { get; init; }
}

public sealed class YnabCategory
{
    public string? Id { get; init; }
    public string? CategoryGroupId { get; init; }
    public string? Name { get; init; }
    public bool? Hidden { get; init; }
    public bool? Internal { get; init; }
    public long? Budgeted { get; init; }
    public long? Activity { get; init; }
    public long? Balance { get; init; }
    public string? GoalType { get; init; }
    public bool? GoalNeedsWholeAmount { get; init; }
    public int? GoalCadence { get; init; }
    public int? GoalCadenceFrequency { get; init; }
    public long? GoalTarget { get; init; }
    public string? GoalTargetDate { get; init; }
    public bool? Deleted { get; init; }
}

public sealed class YnabMonth
{
    public string? Month { get; init; }
    public long? Income { get; init; }
    public long? Budgeted { get; init; }
    public long? Activity { get; init; }
    public long? ToBeBudgeted { get; init; }
    public bool? Deleted { get; init; }
    public List<YnabCategory>? Categories { get; init; }
}

public sealed class YnabTransaction
{
    public string? Id { get; init; }
    public string? Date { get; init; }
    public long? Amount { get; init; }
    public string? Memo { get; init; }
    public string? Cleared { get; init; }
    public bool? Approved { get; init; }
    public string? AccountId { get; init; }
    public string? PayeeId { get; init; }
    public string? CategoryId { get; init; }
    public string? TransferAccountId { get; init; }
    public string? TransferTransactionId { get; init; }
    public bool? Deleted { get; init; }
}

public sealed class YnabSubtransaction
{
    public string? Id { get; init; }
    public string? TransactionId { get; init; }
    public long? Amount { get; init; }
    public string? Memo { get; init; }
    public string? PayeeId { get; init; }
    public string? CategoryId { get; init; }
    public string? TransferAccountId { get; init; }
    public string? TransferTransactionId { get; init; }
    public bool? Deleted { get; init; }
}

public sealed class YnabScheduledTransaction
{
    public string? Id { get; init; }
    public string? DateFirst { get; init; }
    public string? DateNext { get; init; }
    public string? Frequency { get; init; }
    public long? Amount { get; init; }
    public string? Memo { get; init; }
    public string? AccountId { get; init; }
    public string? PayeeId { get; init; }
    public string? CategoryId { get; init; }
    public string? TransferAccountId { get; init; }
    public bool? Deleted { get; init; }
}

/// <summary>The source's answer could not be read: not JSON of the expected shape, too deep, or over the size limit.</summary>
public sealed class YnabAnswerUnreadableException(bool tooLarge) : Exception(tooLarge ? "The answer was too large." : "The answer could not be read.")
{
    public bool TooLarge { get; } = tooLarge;
}

/// <summary>
/// Reads an answer as a stream with a size limit counted after decompression and a JSON depth limit. Nothing read is
/// trusted: the planner checks every value.
/// </summary>
public static class YnabJson
{
    /// <summary>50 MB, counted on the decompressed bytes.</summary>
    public const long MaxBytes = 50L * 1024 * 1024;

    public const int MaxDepth = 32;

    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        MaxDepth = MaxDepth,
    };

    public static async Task<T> ReadAsync<T>(Stream body, CancellationToken ct, long maxBytes = MaxBytes) where T : class
    {
        await using var limited = new LimitedStream(body, maxBytes);
        try
        {
            return await JsonSerializer.DeserializeAsync<T>(limited, Options, ct) ?? throw new YnabAnswerUnreadableException(false);
        }
        catch (JsonException)
        {
            throw new YnabAnswerUnreadableException(limited.Exceeded);
        }
        catch (LimitExceededException)
        {
            throw new YnabAnswerUnreadableException(true);
        }
    }

    private sealed class LimitExceededException : IOException;

    /// <summary>A read-only stream that refuses to give more than <c>max</c> bytes.</summary>
    private sealed class LimitedStream(Stream inner, long max) : Stream
    {
        private long _read;

        public bool Exceeded { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Count(await inner.ReadAsync(buffer, cancellationToken));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private int Count(int read)
        {
            _read += read;
            if (_read > max)
            {
                Exceeded = true;
                throw new LimitExceededException();
            }
            return read;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
