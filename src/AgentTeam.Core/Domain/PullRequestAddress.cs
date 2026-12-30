using System.Globalization;

namespace AgentTeam.Core.Domain;

/// <summary>
/// The address of a pull request (specs/011-task-pull-requests/data-model.md "Address rules"). It is shown as a link and
/// its parts are given to `gh`, so nothing but a plain https address passes. Every form of one GitHub PR gives one Url.
/// </summary>
/// <param name="Repository">owner/repo in lower case, for github.com only.</param>
/// <param name="Number">The PR's number, for github.com only.</param>
public sealed record PullRequestAddress(string Url, string? Repository, int? Number)
{
    public const int MaxLength = 500;
    private const string GitHub = "github.com";

    /// <summary>Throws validation_error on the field url. The text is not repeated: it may contain a password.</summary>
    public static PullRequestAddress Parse(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > MaxLength || text.Any(IsForbidden)
            || !Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || uri.Host.Length == 0 || uri.UserInfo.Length > 0)
        {
            throw Invalid($"The address of a pull request must be a plain https address of at most {MaxLength} characters, " +
                "without spaces, quotes, user name or password.");
        }
        return uri.Host == GitHub && uri.IsDefaultPort
            ? ParseGitHub(uri)
            : new PullRequestAddress(text.Split('#')[0], null, null);
    }

    private static PullRequestAddress ParseGitHub(Uri uri)
    {
        var parts = uri.AbsolutePath.Split('/');
        if (parts.Length < 5 || !IsName(parts[1]) || !IsName(parts[2]) || parts[3] != "pull"
            || !int.TryParse(parts[4], NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number == 0)
        {
            throw Invalid($"This is not the address of a pull request on GitHub: use https://{GitHub}/<owner>/<repo>/pull/<number>.");
        }
        var repository = $"{parts[1]}/{parts[2]}".ToLowerInvariant();
        return new PullRequestAddress($"https://{GitHub}/{repository}/pull/{number}", repository, number);
    }

    private static bool IsForbidden(char c) => SingleLine.IsBreaking(c) || char.IsWhiteSpace(c) || c is '"' or '\'' or '<' or '>';

    private static bool IsName(string text) =>
        text is not ("" or "." or "..") && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

    private static TeamException Invalid(string message) => TeamException.Validation(message, ("field", "url"));
}
