using AgentTeam.Core.Services;

namespace AgentTeam.Core.Tests.Services;

public class TokenServiceTests
{
    private readonly TokenService _tokens = new();

    [Fact]
    public void Tokens_are_32_random_bytes_in_base64url()
    {
        var token = _tokens.NewToken();
        Assert.Matches("^[A-Za-z0-9_-]{43}$", token);
        Assert.NotEqual(token, _tokens.NewToken());
    }

    [Fact]
    public void Hash_is_lowercase_sha256_hex_and_deterministic()
    {
        var hash = _tokens.Hash("abc");
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", hash);
        Assert.Equal(hash, _tokens.Hash("abc"));
    }
}
