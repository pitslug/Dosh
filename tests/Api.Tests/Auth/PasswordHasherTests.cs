using Budgeting.Api.Auth;

namespace Budgeting.Api.Tests.Auth;

public class PasswordHasherTests
{
    private readonly PasswordHasher _hasher = new();

    [Fact]
    public void Hash_is_argon2id_with_its_parameters_stored_alongside()
    {
        var hash = _hasher.Hash("a long enough password");
        Assert.StartsWith("$argon2id$v=19$m=19456,t=2,p=1$", hash);
        Assert.DoesNotContain("a long enough password", hash);
    }

    [Fact]
    public void Each_hash_gets_its_own_random_salt()
    {
        Assert.NotEqual(_hasher.Hash("same password twice"), _hasher.Hash("same password twice"));
    }

    [Fact]
    public void The_right_password_verifies_and_a_wrong_one_does_not()
    {
        var hash = _hasher.Hash("the right password");
        Assert.True(_hasher.Verify("the right password", hash));
        Assert.False(_hasher.Verify("the wrong password", hash));
    }

    [Fact]
    public void A_hash_made_with_older_parameters_still_verifies_and_is_flagged_for_rehash()
    {
        var older = new PasswordHasher(new Argon2Parameters(MemoryKiB: 8192, Iterations: 1, Parallelism: 1));
        var hash = older.Hash("an older password");
        Assert.True(_hasher.Verify("an older password", hash));
        Assert.True(_hasher.NeedsRehash(hash));
        Assert.False(_hasher.NeedsRehash(_hasher.Hash("a current password")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("plain text")]
    [InlineData("$argon2i$v=19$m=19456,t=2,p=1$c2FsdHNhbHRzYWx0$aGFzaGhhc2hoYXNoaGFzaA")]
    [InlineData("$argon2id$v=16$m=19456,t=2,p=1$c2FsdHNhbHRzYWx0$aGFzaGhhc2hoYXNoaGFzaA")]
    [InlineData("$argon2id$v=19$m=19456,t=2$c2FsdHNhbHRzYWx0$aGFzaGhhc2hoYXNoaGFzaA")]
    [InlineData("$argon2id$v=19$m=19456,t=2,p=1$not base64!$aGFzaGhhc2hoYXNoaGFzaA")]
    public void A_malformed_stored_hash_never_verifies(string stored)
    {
        Assert.False(_hasher.Verify("anything at all", stored));
    }
}
