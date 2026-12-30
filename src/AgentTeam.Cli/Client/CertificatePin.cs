using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using AgentTeam.Cli.Config;

namespace AgentTeam.Cli.Client;

internal static class CertificatePin
{
    internal static void Configure(SocketsHttpHandler handler, string directory, Uri origin, string? explicitPin)
    {
        Func<string?>? read = explicitPin == null ? Saved(directory, origin) : () => explicitPin;
        if (read == null) return;
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
            certificate is X509Certificate2 peer && Matches(read, peer, errors, DateTime.UtcNow);
    }

    // Runners outlive renewals. Select the trust source once, then reload it on each handshake.
    // If a pin disappears we must refuse the connection instead of falling back to another source.
    internal static Func<string?>? Saved(string directory, Uri origin)
    {
        if (ComposeOwner.Read(directory, origin) != null)
            return () => ComposeOwner.Read(directory, origin)?.Certificate;
        if (origin is not { Scheme: "https", Host: "127.0.0.1" }) return null;

        var certPath = Path.Combine(directory, "server.crt");
        var binding = Path.Combine(directory, "admin.origin");
        bool Bound() => File.Exists(binding) && File.ReadAllText(binding).Trim() == origin.GetLeftPart(UriPartial.Authority);
        if (!File.Exists(certPath) || !Bound()) return null;
        return () => Bound() ? File.ReadAllText(certPath) : null;
    }

    private static bool Matches(Func<string?> read, X509Certificate2 peer, SslPolicyErrors errors, DateTime now)
    {
        if ((errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != 0 ||
            peer.NotBefore.ToUniversalTime() > now || peer.NotAfter.ToUniversalTime() <= now)
            return false;
        try
        {
            if (read() is not { } pem) return false;
            using var pin = X509Certificate2.CreateFromPem(pem);
            return peer.RawDataMemory.Span.SequenceEqual(pin.RawDataMemory.Span);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or CryptographicException)
        {
            return false;
        }
    }
}
