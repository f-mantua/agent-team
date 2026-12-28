namespace AgentTeam.Cli.Runner.Permit;

public sealed partial class Classifier
{
    /// <summary>Known options of git, whatever the command: none runs a program or writes a file that another word does not name.</summary>
    static readonly HashSet<string> GitLong = Set(
        "oneline graph all decorate stat name-only name-status format pretty abbrev-commit abbrev date since until after before author grep patch no-patch " +
        "numstat shortstat summary cached staged color no-color word-diff follow first-parent merges no-merges reverse max-count skip left-right not " +
        "branches tags remotes porcelain short branch show-stash untracked-files ignored long verbose quiet amend no-edit message file signoff " +
        "allow-empty allow-empty-message no-verify fixup squash reuse-message update force hard soft mixed keep merge abort continue quit onto " +
        "autostash no-autostash autosquash root rebase-merges ff ff-only no-ff no-commit track no-track set-upstream-to unset-upstream show-current list " +
        "contains merged no-merged delete move copy sort points-at source worktree ours theirs detach orphan create force-create include-untracked " +
        "keep-index index exclude-standard others modified deleted stage error-unmatch abbrev-ref show-toplevel show-prefix git-dir git-common-dir " +
        "is-inside-work-tree verify symbolic-full-name count ancestry-path is-ancestor fork-point independent dirty always match exact-match relative " +
        "diff-filter unified ignore-all-space ignore-space-change ignore-blank-lines minimal patience histogram diff-algorithm raw binary full-index " +
        "text find-renames check exit-code no-index no-renames function-context dry-run prune expire line-porcelain show-email line-number " +
        "files-with-matches ignore-case word-regexp extended-regexp fixed-strings perl-regexp and or max-depth heading break untracked no-ext-diff " +
        "no-textconv get get-all get-regexp local global show-origin show-scope intent-to-add pathspec-from-file recursive ignore-unmatch lock reason " +
        "guess no-guess merge-base walk-reflogs no-walk objects boundary dereference heads hash batch end-of-options version help");

    /// <summary>The same for options of one letter; `x` only for `clean`, since it runs a command for `rebase`.</summary>
    const string GitLetters = "acdefghiklpqrstuvwzADEINPRWZ";

    /// <summary>Options of one letter that take a value and so end a group: `-am "text"`, `-n5`, `-U3`.</summary>
    static readonly char[] GitValued = ['m', 'n', 'U', 'S', 'G', 'L', 'C', 'F', 'b', 'B', 'M'];

    sealed partial class ShellClassifier
    {
        /// <summary>Options that are not known, and the messages of commits and tags, which are text and no path or address.</summary>
        void GitOptions(string verb, List<ShellWord> rest)
        {
            var message = verb is "commit" or "tag" or "merge" or "notes" or "stash";
            for (var i = 0; i < rest.Count && rest[i].Text != "--"; i++)
            {
                var text = rest[i].Text;
                if (text.StartsWith("--", StringComparison.Ordinal))
                {
                    var name = text[2..].Split('=')[0];
                    if (!GitLong.Contains(name))
                    {
                        AddUnknown($"an option of git {verb}: --{name}");
                    }
                    if (message && name == "message")
                    {
                        _text.Add(text.Contains('=') || i + 1 >= rest.Count ? rest[i] : rest[++i]);
                    }
                    continue;
                }
                var letters = ShortOptions(text);
                if (letters.Length == 0 || letters.All(char.IsAsciiDigit))
                {
                    continue;
                }
                var value = letters.IndexOfAny(GitValued);
                var group = value < 0 ? letters : letters[..value];
                // `-s` of merge and rebase names a strategy, which can be a program.
                if (!group.All(c => GitLetters.Contains(c) || (c == 'x' && verb == "clean")) || (verb is "merge" or "rebase" && group.Contains('s')))
                {
                    AddUnknown($"an option of git {verb}: {text}");
                }
                if (message && value >= 0 && letters[value] == 'm')
                {
                    _text.Add(value + 1 < letters.Length || i + 1 >= rest.Count ? rest[i] : rest[++i]);
                }
            }
        }
    }
}
