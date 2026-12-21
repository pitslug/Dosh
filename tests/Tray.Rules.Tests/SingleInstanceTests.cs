namespace Budgeting.Tray.Rules.Tests;

/// <summary>
/// One tray per data folder (docs/SPEC.md 4.34 "Starting and stopping"): a lock file in the data folder, which inherits the
/// account's own access list, so another Windows account cannot hold it first.
/// </summary>
public class SingleInstanceTests
{
    [Fact]
    public void The_first_tray_takes_the_lock_and_a_second_finds_it_held()
    {
        using var folder = new TestFolder();

        using var first = SingleInstance.TryTake(folder.Path);
        using var second = SingleInstance.TryTake(folder.Path);

        Assert.NotNull(first);
        Assert.Null(second);
    }

    [Fact]
    public void Once_the_tray_lets_go_the_next_start_takes_it()
    {
        using var folder = new TestFolder();
        var first = SingleInstance.TryTake(folder.Path);
        Assert.NotNull(first);

        first.Dispose();
        using var next = SingleInstance.TryTake(folder.Path);

        Assert.NotNull(next);
    }

    [Fact]
    public void The_data_folder_is_made_when_it_is_not_there_and_the_lock_is_its_own_file()
    {
        using var folder = new TestFolder();
        var data = Path.Combine(folder.Path, "DoshData");

        using var held = SingleInstance.TryTake(data);

        Assert.NotNull(held);
        Assert.True(File.Exists(Path.Combine(data, SingleInstance.FileName)));
        Assert.Equal("tray.lock", SingleInstance.FileName);
    }

    [Fact]
    public void A_lock_file_left_by_a_tray_that_ended_is_taken()
    {
        using var folder = new TestFolder();
        File.WriteAllText(folder.File(SingleInstance.FileName), "");

        using var held = SingleInstance.TryTake(folder.Path);

        Assert.NotNull(held);
    }

    [Fact]
    public void A_data_folder_that_is_not_a_full_path_is_refused()
    {
        Assert.Throws<ArgumentException>(() => SingleInstance.TryTake("DoshData"));
    }
}

/// <summary>Only a sharing violation means another process holds a lock file; anything else is a failure of its own.</summary>
public class HeldElsewhereTests
{
    [Fact]
    public void A_lock_file_that_cannot_be_opened_for_another_reason_is_a_failure_not_a_tray_running()
    {
        using var folder = new TestFolder();
        Directory.CreateDirectory(folder.File(SingleInstance.FileName));

        Assert.ThrowsAny<Exception>(() => SingleInstance.TryTake(folder.Path));
    }

    [Fact]
    public void Only_the_systems_sharing_violation_counts_as_held()
    {
        var sharing = OperatingSystem.IsWindows() ? unchecked((int)0x80070020) : OperatingSystem.IsMacOS() ? 35 : 11;
        Assert.True(SingleInstance.HeldElsewhere(new IOException("held", sharing)));
        Assert.False(SingleInstance.HeldElsewhere(new IOException("disk full", unchecked((int)0x80070070))));
        Assert.False(SingleInstance.HeldElsewhere(new IOException("no space", 28)));
        Assert.False(SingleInstance.HeldElsewhere(new IOException("other")));
    }
}

/// <summary>A named kernel object is trusted only if this process made it or this account owns it (docs/SPEC.md 4.34).</summary>
public class KernelObjectTrustTests
{
    private const string Me = "S-1-5-21-1-2-3-1001";

    [Fact]
    public void An_object_this_process_made_is_trusted()
    {
        Assert.True(KernelObjectTrust.Trusts(createdNew: true, ownerSid: null, Me));
    }

    [Fact]
    public void An_object_found_already_there_is_trusted_only_when_this_account_owns_it()
    {
        Assert.True(KernelObjectTrust.Trusts(createdNew: false, ownerSid: Me, Me));
        Assert.True(KernelObjectTrust.Trusts(createdNew: false, ownerSid: Me.ToLowerInvariant(), Me));
        Assert.False(KernelObjectTrust.Trusts(createdNew: false, ownerSid: "S-1-5-21-1-2-3-1002", Me));
        Assert.False(KernelObjectTrust.Trusts(createdNew: false, ownerSid: "S-1-5-32-544", Me));
        Assert.False(KernelObjectTrust.Trusts(createdNew: false, ownerSid: null, Me));
        Assert.False(KernelObjectTrust.Trusts(createdNew: false, ownerSid: "", Me));
    }
}

/// <summary>The tray takes a health answer only when it carries this start's proof (docs/SPEC.md 4.34).</summary>
public class ServerHealthTests
{
    private const string Proof = "0123456789abcdef0123456789abcdef";

    [Fact]
    public void An_answer_carrying_this_starts_proof_is_the_server()
    {
        Assert.True(ServerHealth.IsOurs(200, [Proof], Proof));
    }

    [Fact]
    public void An_answer_without_the_proof_is_not()
    {
        Assert.False(ServerHealth.IsOurs(200, null, Proof));
        Assert.False(ServerHealth.IsOurs(200, [], Proof));
        Assert.False(ServerHealth.IsOurs(200, [""], Proof));
        Assert.False(ServerHealth.IsOurs(200, ["fedcba9876543210fedcba9876543210"], Proof));
        Assert.False(ServerHealth.IsOurs(200, [Proof.ToUpperInvariant()], Proof));
        Assert.False(ServerHealth.IsOurs(200, [Proof + " "], Proof));
        Assert.False(ServerHealth.IsOurs(200, [Proof, Proof], Proof));
    }

    [Theory]
    [InlineData(204)]
    [InlineData(301)]
    [InlineData(503)]
    public void Only_a_200_counts(int status)
    {
        Assert.False(ServerHealth.IsOurs(status, [Proof], Proof));
    }

    [Fact]
    public void Each_proof_is_32_random_lowercase_hex_characters()
    {
        var proofs = Enumerable.Range(0, 20).Select(_ => ServerHealth.NewProof()).ToList();

        Assert.All(proofs, p => Assert.Matches("^[0-9a-f]{32}\\z", p));
        Assert.Equal(proofs.Count, proofs.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal("X-Health-Proof", ServerHealth.ProofHeader);
        Assert.Equal("HEALTH_PROOF", ServerEnvironment.HealthProofVariable);
    }
}
