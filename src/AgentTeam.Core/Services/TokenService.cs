using System.Security.Cryptography;
using System.Text;
using AgentTeam.Core.Abstractions;

namespace AgentTeam.Core.Services;

/// <summary>Token opachi di 32 byte (base64url); il server salva solo l'hash SHA-256 (research.md R8).</summary>
public sealed class TokenService : ITokenService
{
    public string NewToken() => Base64Url(RandomNumberGenerator.GetBytes(32));

    public string Hash(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
