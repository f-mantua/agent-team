using System.Text.Json;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Console.Profiles;

/// <summary>The content of profiles.json.</summary>
public sealed record ProfilesFile(int Version, List<AgentProfile> Profiles)
{
    public static ProfilesFile Empty() => new(1, []);
}

/// <summary>The profiles on offer and why some are not.</summary>
public sealed record ProfileList(IReadOnlyList<AgentProfile> Profiles, string? Error);

/// <summary>
/// 006 T050: the built-in profiles (embedded resource, read-only, names reserved) and the custom ones in
/// <c>&lt;data folder&gt;/profiles.json</c> (owner-only, <see cref="AtomicJsonFile{T}"/>). An invalid custom file offers no custom
/// profile at all and reports why; the built-in ones stay available.
/// </summary>
public sealed class ProfileStore(string dataDirectory)
{
    public const string FileName = "profiles.json";

    private readonly AtomicJsonFile<ProfilesFile> file = new(Path.Combine(dataDirectory, FileName), ProfilesFile.Empty)
    {
        OnInvalid = (path, ex) => new CliException(ErrorCodes.ValidationError, $"{path} is not valid JSON ({ex.Message}).", null),
    };

    public string FilePath => file.Path;

    /// <summary>The embedded profiles.</summary>
    public static IReadOnlyList<AgentProfile> BuiltIn()
    {
        var assembly = typeof(ProfileStore).Assembly;
        var resource = assembly.GetManifestResourceNames().Single(n => n.EndsWith("Templates.profiles.json", StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(resource)!;
        var content = JsonSerializer.Deserialize<ProfilesFile>(stream, JsonFiles.Options)!;
        return [.. content.Profiles.Select(p => p with { BuiltIn = true })];
    }

    /// <summary>Built-in profiles first, then the valid custom ones; a broken custom file is only reported.</summary>
    public ProfileList List()
    {
        var all = new List<AgentProfile>(BuiltIn());
        var (custom, error) = ReadCustom();
        all.AddRange(custom);
        return new(all, error);
    }

    /// <summary>The custom profiles; none and the reason when the file or any profile in it is invalid.</summary>
    public (IReadOnlyList<AgentProfile> Profiles, string? Error) ReadCustom()
    {
        ProfilesFile content;
        try
        {
            content = file.Read();
        }
        catch (CliException ex)
        {
            return ([], ex.Message);
        }
        var errors = new List<string>();
        var builtIn = BuiltIn().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var profile in content.Profiles)
        {
            errors.AddRange(profile.Validate());
            if (builtIn.Contains(profile.Name))
            {
                errors.Add($"'{profile.Name}' is a built-in profile name.");
            }
            if (!seen.Add(profile.Name))
            {
                errors.Add($"profile '{profile.Name}' is listed twice.");
            }
        }
        return errors.Count == 0 ? (content.Profiles, null) : ([], $"{file.Path}: {string.Join(" ", errors)}");
    }

    /// <summary>Adds or replaces a custom profile; the reasons it cannot be saved otherwise (nothing is written then).</summary>
    public IReadOnlyList<string> Save(AgentProfile profile)
    {
        var errors = profile.Validate().ToList();
        if (BuiltIn().Any(p => p.Name == profile.Name))
        {
            errors.Add($"'{profile.Name}' is a built-in profile name: choose another.");
        }
        if (errors.Count > 0)
        {
            return errors;
        }
        file.Update(f => f with { Profiles = [.. f.Profiles.Where(p => p.Name != profile.Name), profile with { BuiltIn = false }] });
        return [];
    }

    /// <summary>Removes a custom profile; false when there is none of that name (built-in ones cannot be removed).</summary>
    public bool Delete(string name)
    {
        var found = false;
        file.Update(f =>
        {
            found = f.Profiles.Any(p => p.Name == name);
            return f with { Profiles = [.. f.Profiles.Where(p => p.Name != name)] };
        });
        return found;
    }
}
