using System.Text.Json;
using AgentTeam.Cli.Commands;

namespace AgentTeam.Cli.Config;

// One owner-only atomic replacement per port. Never combine fields from separate imports.
internal sealed record ComposeOwner(string Origin, string Certificate, string Secret)
{
    private static string FileName(string dir, Uri uri) => Path.Combine(dir, $"compose-{uri.Port}.json");

    public void Save(string dir) =>
        AdminCommand.WritePrivate(FileName(dir, new Uri(Origin)), JsonSerializer.Serialize(this));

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
