using System.Text.Json;
using AgentTeam.Cli.Commands;

namespace AgentTeam.Cli.Config;

// One owner-only atomic replacement per port. Never combine fields from separate imports.
internal sealed record ComposeOwner(string Origin, string Certificate, string Secret)
{
    private static string FileName(string dir, Uri uri) => Path.Combine(dir, $"compose-{uri.Port}.json");

    /// <summary>Saves the import and returns the path of its public certificate (<see cref="CertificateFile"/>).</summary>
    public string Save(string dir)
    {
        var uri = new Uri(Origin);
        AdminCommand.WritePrivate(FileName(dir, uri), JsonSerializer.Serialize(this));
        return CertificateFile(dir, uri)!;
    }

    /// <summary>
    /// T-51: the public certificate imported for this server, alone in a PEM file that the agents' CLIs can be told to trust;
    /// null when none was imported. Written again when missing (an import made by an older version) or different.
    /// </summary>
    public static string? CertificateFile(string dir, Uri uri)
    {
        if (Read(dir, uri) is not { } owner) return null;
        var path = Path.ChangeExtension(FileName(dir, uri), ".crt");
        var pem = owner.Certificate.TrimEnd() + "\n";
        if (!File.Exists(path) || File.ReadAllText(path) != pem) AdminCommand.WritePrivate(path, pem);
        return path;
    }

    public static ComposeOwner? Read(string dir, Uri uri)
    {
        if (uri is not { Scheme: "https", Host: "127.0.0.1" }) return null;
        var path = FileName(dir, uri);
        if (!File.Exists(path)) return null;
        var owner = JsonSerializer.Deserialize<ComposeOwner>(File.ReadAllText(path));
        if (owner?.Origin != uri.GetLeftPart(UriPartial.Authority))
            throw new IOException("Compose origin mismatch. Import owner access again.");
        return owner;
    }
}
