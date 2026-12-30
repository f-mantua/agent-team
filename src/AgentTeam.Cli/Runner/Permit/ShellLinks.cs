namespace AgentTeam.Cli.Runner.Permit;

/// <summary>
/// What a command changes for the rest of its line (T-81): the folder, links that are not on the disk yet, variables of the
/// shell, and what `git add` takes.
/// </summary>
public sealed partial class Classifier
{
    /// <summary>Commands of the shell that can change what a later one does.</summary>
    static readonly HashSet<string> ShellState = Set(
        "export declare typeset readonly local unset read mapfile readarray getopts let set printf wait alias unalias enable hash shopt eval exec trap");

    /// <summary>A program by its name alone, or from a folder of the system.</summary>
    static bool IsPlainName(string word)
    {
        var slash = word.LastIndexOfAny(['/', '\\']);
        return slash < 0 || word[..slash] is "/bin" or "/usr/bin" or "/usr/local/bin" or "/sbin" or "/usr/sbin";
    }

    sealed partial class ShellClassifier
    {
        /// <summary>The paths by which `cd` came to a folder, when a link is among them: Bash goes back by name.</summary>
        readonly Dictionary<string, HashSet<string>> _names = new(StringComparer.Ordinal);

        /// <summary>A link or a variable was made in this line: nobody can say what a later name leads to.</summary>
        bool _changed;

        void ChangeFolder(IReadOnlyList<ShellWord> words, bool certain)
        {
            var to = words.Skip(1).Where(w => w.Text is not ("-P" or "-L" or "--")).ToList();
            if (to.Count > 1 || to.Any(w => w.Glob || w.Text.StartsWith('-')) || _folders.Count > MaxFolders || _names.Values.Sum(n => n.Count) > MaxFolders)
            {
                Add(Unclear, "the folder it runs in");
                return;
            }
            var target = to.Count == 0 ? "~" : to[0].Text;
            var moved = new HashSet<string>();
            foreach (var here in _here)
            {
                // After `cd link`, `..` is the folder that holds the link; `cd -P` and a name that is gone go by the disk.
                foreach (var name in _names.GetValueOrDefault(here, [here]).Select(n => SensitivePaths.ByName(target, n)).Append(SensitivePaths.Resolve(target, here)).ToList())
                {
                    var folder = WiderPermissions.RealPath(name);
                    moved.Add(folder);
                    if (!_names.TryGetValue(folder, out var names))
                    {
                        _names[folder] = names = new(StringComparer.Ordinal) { folder };
                    }
                    names.Add(name);
                }
            }
            _folders.UnionWith(moved);
            _here = certain ? [.. moved] : [.. _folders];
        }

        bool Covered(List<ShellWord> words) => owner._allowed.Command([.. words.Select(w => w.Text)]);

        /// <summary>A rule of the human covers this command, but not what it changes for the others.</summary>
        void Aftermath(List<ShellWord> words)
        {
            var (before, reads) = (_found.Count, OnlyReads);
            words = [.. words];
            if (Unwrap(words) && words.Count > 0)
            {
                Invoke(words);
                _changed |= _found.Count > before && ShellState.Contains(Name(words[0].Text));
            }
            _found.RemoveRange(before, _found.Count - before);
            OnlyReads = reads;
        }

        /// <summary>Whether it makes a link, or gives one another place, where it can lead elsewhere.</summary>
        bool MakesLinks(string name, List<ShellWord> args)
        {
            var kept = name == "cp" ? args.Where(a => a.Text.StartsWith("--", StringComparison.Ordinal)).Select(a => KeepsLinks(a.Text)).ToList() : [];
            if (name == "ln" || kept.Contains(null) || (name == "cp" && args.Exists(a => a.Text.StartsWith("--s", StringComparison.Ordinal) || ShortOptions(a.Text).Contains('s'))))
            {
                return true;
            }
            return (name is "mv" or "rsync" || (name == "cp" && (kept.Contains(true) || args.Exists(a => ShortOptions(a.Text).IndexOfAny(['r', 'R', 'a', 'd', 'P', 'l']) >= 0))))
                && HoldLinks(Sources(name, args));
        }

        bool HoldLinks(List<ShellWord> files) => files.Exists(f => _here.Exists(h => SensitivePaths.Holds(f.Text, f.Glob, h, e => e.LinkTarget is not null)));

        /// <summary>The words of a copy but its target.</summary>
        static List<ShellWord> Sources(string name, List<ShellWord> args)
        {
            var operands = Operands(name, args);
            var targetFirst = args.Exists(a => a.Text.StartsWith("--t", StringComparison.Ordinal) || (name != "rsync" && ShortOptions(a.Text).Contains('t')));
            return targetFirst ? operands : operands[..^Math.Min(1, operands.Count)];
        }

        /// <summary>
        /// What runs in the background, or in a pipe, can come after what is written later: all that the line changes counts from
        /// its start. This first round only finds out what that is.
        /// </summary>
        void LookAhead(IReadOnlyList<ShellCommand> commands)
        {
            if (commands.Any(c => c.Before is "&" or "|"))
            {
                Round(commands);
                _found.Clear();
                _folders.Clear();
                _folders.Add(cwd);
                _here = [cwd];
                OnlyReads = true;
                _wrote &= commands.Any(c => c.Before == "&");
            }
        }

        /// <summary>What a git command takes into the repository, and the names and links it brings to the worktree.</summary>
        void GitFiles(string verb, List<ShellWord> rest, List<string> folders, bool reads)
        {
            if (verb == "add")
            {
                GitAdd(rest, folders);
            }
            else if (verb == "commit")
            {
                GitCommit(rest, folders);
            }
            else if (verb == "mv")
            {
                List<ShellWord> moved = [.. rest.Where(a => !a.Text.StartsWith('-')).SkipLast(1)];
                _changed |= HoldLinks(moved);
                Moved(moved);
            }
            else if (!reads && GitMoves.Contains(verb))
            {
                // Files of another commit, with any name.
                _moved = true;
            }
        }

        /// <summary>
        /// `git add` of a folder takes what is in it, and a later `git diff --cached` or `git log -p` shows that without naming
        /// it: as for `git stash -a`, credentials count, and with `-f` whatever `.gitignore` leaves out.
        /// </summary>
        void GitAdd(List<ShellWord> rest, List<string> folders)
        {
            var end = rest.FindIndex(a => a.Text == "--");
            var options = (end < 0 ? rest : rest[..end]).FindAll(a => a.Text.StartsWith('-')).ConvertAll(a => a.Text);
            List<ShellWord> files = [.. rest.Where((a, i) => (end >= 0 && i > end) || (!a.Text.StartsWith('-') && i != end))];
            // git takes long options cut short.
            var force = Given(options, "--f", 'f');
            var listed = Given(options, "--pathspec-fr");
            var all = listed || Given(options, "--a", 'A') || Given(options, "--no-i") || Given(options, "--inter", 'i');
            // Only files that git has already.
            var tracked = !all && (Given(options, "--u", 'u') || Given(options, "--ren") || Given(options, "--pa", 'p') || Given(options, "--e", 'e'));
            Takes("add", files, folders, whole: listed || (files.Count == 0 && (all || tracked)), force, tracked);
        }

        /// <summary>`git commit -a` and `git commit file` take what changed in the files that git has, without a `git add`.</summary>
        void GitCommit(List<ShellWord> rest, List<string> folders)
        {
            var end = rest.FindIndex(a => a.Text == "--");
            // After one of these letters comes a value: `-mall`.
            var options = (end < 0 ? rest : rest[..end]).FindAll(a => a.Text.StartsWith('-'))
                .ConvertAll(a => ShortOptions(a.Text) is { Length: > 0 } letters ? "-" + letters.Split('m', 'C', 'c', 'F', 't', 'S', 'u')[0] : a.Text);
            List<ShellWord> files = [.. rest.Where((a, i) => (end >= 0 && i > end) || (!a.Text.StartsWith('-') && i != end && !_text.Contains(a)))];
            var whole = options.Contains("--all") || Given(options, "--pa", 'p') || Given(options, "--inter", 'a');
            Takes("commit", files, folders, whole, force: false, tracked: true);
        }

        static bool Given(List<string> options, string start, char letter = '\0') =>
            options.Exists(o => o.StartsWith(start, StringComparison.Ordinal) || ShortOptions(o).Contains(letter));

        /// <summary><paramref name="whole"/>: all of the repository. <paramref name="tracked"/>: only files that git has.</summary>
        void Takes(string verb, List<ShellWord> files, List<string> folders, bool whole, bool force, bool tracked)
        {
            foreach (var folder in folders)
            {
                var root = owner._paths.RepositoryOf(folder);
                List<string> starts = whole ? [root] : [];
                foreach (var file in files)
                {
                    var plain = PathspecMagic().Replace(file.Text, "");
                    // `:/` is the root, `:!x` all but x, and git expands a quoted pattern itself, at any depth.
                    var magic = file.Text.StartsWith(':');
                    var pattern = !file.Glob && plain.IndexOfAny(['*', '?', '[']) >= 0;
                    if (magic || (pattern && (force || tracked)))
                    {
                        starts.Add(magic ? root : folder);
                    }
                    else if (!pattern && owner._paths.Expand(file.Text, file.Glob, folder) is { } found)
                    {
                        starts.AddRange(found);
                    }
                }
                switch (owner._paths.Adds(starts, root, force, _ignoreChanged, tracked, commit: verb == "commit"))
                {
                    case null:
                        Add(Unclear, $"git {verb} of too many files");
                        break;
                    case true:
                        Add(Secrets, $"{_shown} (it takes a credential file{(force ? " or one that .gitignore leaves out" : "")})");
                        break;
                }
            }
        }
    }
}
