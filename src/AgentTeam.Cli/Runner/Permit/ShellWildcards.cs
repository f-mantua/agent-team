namespace AgentTeam.Cli.Runner.Permit;

/// <summary>
/// What a wildcard can bring besides files (review of T-81): Bash passes the names it matches as words, and a word can be an
/// option (a file `-oTEAM.md` for `sort *`), a program, or the value of an option.
/// </summary>
public sealed partial class Classifier
{
    static readonly HashSet<string> GitMoves = Set("checkout switch restore reset rebase merge cherry-pick revert stash bisect apply am pull " +
        "worktree sparse-checkout subtree");

    /// <summary>No option of these writes or runs a program: a name that is an option only changes what they print.</summary>
    static readonly HashSet<string> HarmlessOptions = Set("cat ls wc head tail stat nl");

    static readonly HashSet<string> LinkOptions = Set("archive recursive no-dereference link copy-contents");
    static readonly HashSet<string> PlainCopyOptions = Set(
        "attributes-only backup context debug dereference force help interactive no-clobber no-preserve no-target-directory one-file-system " +
        "parents preserve reflink remove-destination sparse strip-trailing-slashes suffix target-directory update verbose version");

    sealed partial class ShellClassifier
    {
        /// <summary>How the names of files made earlier in the line start (`-`, `+`), or `=` when one has it.</summary>
        readonly HashSet<char> _odd = [];

        /// <summary>An earlier command may have made files: a wildcard can match more than what is there now.</summary>
        bool _wrote;

        /// <summary>git brought files of another commit, whose names are not known here.</summary>
        bool _moved;

        static bool IsOdd(string name, char kind) => kind == '=' ? name.Contains('=') : name.StartsWith(kind);

        /// <summary>A file that the line makes. <paramref name="operand"/>: never an option, whatever it starts with.</summary>
        void Made(string path, bool operand)
        {
            var names = path.Split('/');
            foreach (var name in operand || !path.StartsWith('-') ? names : names[1..])
            {
                _odd.UnionWith("-+=".Where(k => IsOdd(name, k)));
            }
        }

        /// <summary>Files that get another place keep their names, whatever these are.</summary>
        void Moved(List<ShellWord> files)
        {
            if (files.Exists(f => _here.Exists(h => SensitivePaths.Holds(f.Text, f.Glob, h, e => "-+=".Any(k => IsOdd(e.Name, k))))))
            {
                _odd.UnionWith("-+=");
            }
        }

        /// <summary>Unclear when a wildcard matches, or may match when it runs, a name of this <paramref name="kind"/>.</summary>
        void Brings(IEnumerable<ShellWord> words, char kind, string what, bool harmless = false)
        {
            foreach (var word in words.Where(w => w.Glob))
            {
                // Only the first folder or file of a path can start the word; `src/*` and `./*` are always files.
                var first = word.Text.Split('/')[0];
                var possible = kind == '=' || (first.Length > 0 && (first[0] == kind || first[0] is '*' or '?' or '['));
                if (possible && first.IndexOfAny(['*', '?', '[']) >= 0
                    && (_odd.Contains(kind) || (_moved && !harmless) || _here.Exists(h => SensitivePaths.AnyMatch(first, h, n => IsOdd(n, kind)))))
                {
                    Add(Unclear, $"{word.Text} in {_shown} can match a file with the name of {what}");
                }
            }
        }

        /// <summary>
        /// Unclear when a wildcard stands where a pattern, a program or a value is expected and there is something it can match:
        /// the first name takes that place and the others move on, as files that nobody named.
        /// </summary>
        void Literal(IEnumerable<ShellWord> words, string what)
        {
            foreach (var word in words.Where(w => w.Glob))
            {
                if (_wrote || _here.Exists(h => owner._paths.Expand(word.Text, glob: true, h) is not { Count: 1 }))
                {
                    Add(Unclear, $"{word.Text} in {_shown}, a wildcard for {what}");
                }
            }
        }

        /// <summary>The values that are words of their own; `--include=*.cs` matches only a file with that whole name.</summary>
        void Values(ShellOptions.Parsed? parsed, List<ShellWord> args) =>
            Literal(parsed?.Options.Select(o => o.Value).OfType<ShellWord>().Where(v => args.Contains(v, ReferenceEqualityComparer.Instance)) ?? [], "the value of an option");

        /// <summary>Programs that read some words as more than a file or an option.</summary>
        void SpecialWords(string name, List<ShellWord> args)
        {
            if (name is "less" or "more")
            {
                Brings(args, '+', $"a command of {name}");
            }
            else if (name is "make" or "gmake" or "just" or "dd")
            {
                Brings(args, '=', $"a variable or a setting of {name}");
            }
            else if (name is "printf" or "jq")
            {
                Literal(args.Where(a => !a.Text.StartsWith('-')).Take(1), name == "jq" ? "a program" : "a format");
            }
            else if (Evaluators.Contains(name) && (name is not ("test" or "[") || args.Exists(a => a.Text is "-v" or "-R")))
            {
                Literal(args, $"what {name} evaluates");
            }
        }

        /// <summary>Whether a long option of `cp`, which may be cut short, keeps links; null for one that is not known.</summary>
        static bool? KeepsLinks(string option)
        {
            var name = option[2..].Split('=')[0];
            return name.Length == 0 || PlainCopyOptions.Contains(name) ? false
                : LinkOptions.Any(o => o.StartsWith(name, StringComparison.Ordinal)) ? true
                : PlainCopyOptions.Any(o => o.StartsWith(name, StringComparison.Ordinal)) ? false : null;
        }
    }
}
