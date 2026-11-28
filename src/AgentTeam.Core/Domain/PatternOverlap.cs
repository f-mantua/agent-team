using Microsoft.Extensions.FileSystemGlobbing;

namespace AgentTeam.Core.Domain;

/// <summary>
/// Sovrapposizione conservativa tra pattern di file (research.md R10): può segnalare falsi
/// conflitti, non deve mai mancarne di reali.
/// </summary>
public static class PatternOverlap
{
    private static readonly char[] Wildcards = ['*', '?', '[', '{'];

    public static string Normalize(string pattern)
    {
        var p = (pattern ?? "").Trim().Replace('\\', '/');
        while (p.StartsWith("./", StringComparison.Ordinal))
        {
            p = p[2..];
        }
        return p.TrimStart('/');
    }

    public static bool IsGlob(string pattern) => pattern.IndexOfAny(Wildcards) >= 0;

    public static bool Overlaps(string a, string b)
    {
        a = Normalize(a);
        b = Normalize(b);
        var aGlob = IsGlob(a);
        var bGlob = IsGlob(b);
        if (!aGlob && !bGlob)
        {
            return string.Equals(a, b, StringComparison.Ordinal) || a.StartsWith(b + "/", StringComparison.Ordinal)
                || b.StartsWith(a + "/", StringComparison.Ordinal);
        }
        if (aGlob != bGlob)
        {
            var (glob, literal) = aGlob ? (a, b) : (b, a);
            var matcher = new Matcher(StringComparison.Ordinal);
            matcher.AddInclude(glob);
            return matcher.Match(literal).HasMatches || PrefixesCompatible(glob, literal);
        }
        return PrefixesCompatible(a, b);
    }

    /// <summary>Il prefisso statico (fino al primo carattere jolly) di uno è prefisso dell'altro.</summary>
    private static bool PrefixesCompatible(string a, string b)
    {
        var pa = StaticPrefix(a);
        var pb = StaticPrefix(b);
        return pa.StartsWith(pb, StringComparison.Ordinal) || pb.StartsWith(pa, StringComparison.Ordinal);
    }

    private static string StaticPrefix(string pattern)
    {
        var i = pattern.IndexOfAny(Wildcards);
        if (i < 0)
        {
            return pattern;
        }
        var prefix = pattern[..i];
        // Si tronca all'ultima cartella completa: "src/auth/lo*" → "src/auth/".
        var slash = prefix.LastIndexOf('/');
        return slash < 0 ? "" : prefix[..(slash + 1)];
    }
}
