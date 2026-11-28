using System.Security.Cryptography;
using System.Text;
using AgentTeam.Core.Abstractions;

namespace AgentTeam.Core.Services;

/// <summary>Opaque 32-byte tokens (base64url); the server stores only the SHA-256 hash (research.md R8).</summary>
public sealed class TokenService : ITokenService
{
    public string NewToken() => Base64Url(RandomNumberGenerator.GetBytes(32));

    public string Hash(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
