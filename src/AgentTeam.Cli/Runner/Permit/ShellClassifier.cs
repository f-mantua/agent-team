using System.Text.RegularExpressions;

namespace AgentTeam.Cli.Runner.Permit;

public sealed partial class Classifier
{
    static HashSet<string> Set(string words) => new(words.Split(' '), StringComparer.Ordinal);

    /// <summary>Commands that only read: naming `TEAM.md` or `.claude` in them changes nothing.</summary>
    static readonly HashSet<string> Readers = Set(
        "cat less more head tail ls grep egrep fgrep rg wc diff cmp stat file find tree echo printf cd pwd test [ true false basename dirname " +
        "realpath readlink cut tr uniq jq which type du md5sum sha1sum sha256sum awk gawk mawk sed sort nl od hexdump strings column team");

    static readonly HashSet<string> GitReaders = Set(
        "status diff log show add commit blame annotate ls-files ls-tree grep rev-parse rev-list describe cat-file shortlog whatchanged show-ref for-each-ref merge-base name-rev var help version");

    /// <summary>Known git commands that are in no list below. Any other word may be an alias, which can run anything.</summary>
    static readonly HashSet<string> GitKnown = Set(
        "branch tag checkout switch restore reset rebase merge cherry-pick revert stash clean worktree rm mv init gc fsck prune notes bisect reflog " +
        "range-diff format-patch archive bundle remote config submodule lfs subtree sparse-checkout check-ignore rerere pack-refs");

    /// <summary>They delete or overwrite files of the worktree, those a pattern matches included.</summary>
    static readonly HashSet<string> GitOverwrites = Set("rm checkout restore reset clean stash sparse-checkout submodule");

    static readonly HashSet<string> GitPush = Set("push send-pack send-email svn p4 http-push");
    static readonly HashSet<string> GitNetwork = Set("fetch pull clone ls-remote fetch-pack request-pull");

    static readonly HashSet<string> Deleters = Set("rm rmdir unlink shred mv truncate tee touch mkdir chmod chown chgrp dd");
    static readonly HashSet<string> Copiers = Set("cp install ln");

    /// <summary>Given a folder, they change or remove all of it, settings and hooks included.</summary>
    static readonly HashSet<string> WholeFolder = Set("rm mv find chmod chown chgrp shred");

    /// <summary>After one of these a package manager runs a script or a build: `npm run add` installs nothing.</summary>
    static readonly HashSet<string> ScriptVerbs = Set("run run-script test t start stop build check bench clippy fmt vet doc list ls");

    static readonly HashSet<string> NetworkCommands = Set(
        "curl wget ssh scp sftp nc ncat netcat telnet ftp socat ping dig nslookup host http https httpie aria2c lynx w3m ssh-copy-id " +
        "rclone lftp skopeo nix nix-shell nix-build npx bunx uvx pipx nuget gem composer apt apt-get dnf yum pacman brew snap apk choco winget " +
        "docker podman kubectl helm terraform aws az gcloud heroku vercel netlify fly flyctl ansible ansible-playbook");

    static readonly HashSet<string> PackageVerbs = Set(
        "install i ci add update up upgrade publish audit outdated view info dlx exec x create init download wheel index search login logout " +
        "whoami sync lock fetch get push yank unpublish deprecate dist-tag owner token tool pip");

    /// <summary>Programs that take a <see cref="PackageVerbs"/> word first and are plain build tools otherwise.</summary>
    static readonly HashSet<string> PackageTools = Set("npm pnpm yarn bun pip uv poetry cargo go bundle conda mamba");

    static readonly HashSet<string> SecretCommands = Set("printenv pass op vault security secret-tool ssh-add gpg gpg2 keyring kinit");
    static readonly HashSet<string> OtherIdentities = Set("sudo su doas pkexec runas claude copilot codex");
    static readonly HashSet<string> Shells = Set("bash sh zsh dash ksh fish pwsh powershell cmd");
    static readonly HashSet<string> Interpreters = Set("python ipython node nodejs ts-node tsx ruby irb perl php osascript lua tclsh Rscript");

    /// <summary>
    /// The options, by interpreter, before the name of a script file that change nothing about where the code comes from. An
    /// interpreter that is not here takes none. The same option can mean another thing elsewhere: `-s`, `-O`, `-E`.
    /// </summary>
    static readonly Dictionary<string, HashSet<string>> ScriptOptions = new(StringComparer.Ordinal)
    {
        ["bash"] = ShellFlags, ["sh"] = ShellFlags, ["zsh"] = ShellFlags, ["dash"] = ShellFlags, ["ksh"] = ShellFlags,
        ["python"] = Set("-u -x -B -O -OO -s -S -E -I -v -q"),
        ["node"] = Set("--test --watch --enable-source-maps"), ["nodejs"] = Set("--test --watch --enable-source-maps"), ["tsx"] = Set("--test --watch"),
        ["ruby"] = Set("-w"), ["perl"] = Set("-w"),
    };

    static HashSet<string> ShellFlags => Set("-e -u -x -v -eu -ex -ux -eux");

    /// <summary>What follows is no file, or commands of their own.</summary>
    static readonly HashSet<string> UnreadShells = Set("cmd powershell");

    /// <summary>Modules of python that run code from their arguments.</summary>
    static readonly HashSet<string> CodeModules = Set("timeit pdb code cProfile profile trace runpy");

    /// <summary>They build or run commands that are not on the line, or change what a later word means.</summary>
    static readonly HashSet<string> UnreadCommands = Set(
        "eval compgen complete bind xargs parallel watch alias unalias trap enable shopt pushd popd unzip patch cpio script expect screen tmux at batch crontab doskey hash fc vi vim nvim ex ed emacs gdb lldb");

    /// <summary>They run the rest of the line: `nice -n 5 make` runs `make`. Only with these options.</summary>
    static readonly Dictionary<string, ShellOptions> Wrappers = new(StringComparer.Ordinal)
    {
        ["nohup"] = new(""), ["busybox"] = new(""), ["toybox"] = new(""), ["builtin"] = new(""),
        ["command"] = new("p v V"), ["exec"] = new("c l a="), ["setsid"] = new("w f c wait fork ctty"),
        ["time"] = new("p a v q append verbose portability quiet f= format= o= output="),
        ["nice"] = new("# n= adjustment="), ["ionice"] = new("c= n= t class= classdata= ignore"),
        ["timeout"] = new("s= k= v signal= kill-after= verbose foreground preserve-status"),
        ["stdbuf"] = new("i= o= e= input= output= error="), ["env"] = new("i u= ignore-environment unset="),
    };

    [GeneratedRegex(@"^[0-9]+(\.[0-9]+)?[smhd]?\z")]
    private static partial Regex Duration();

    /// <summary>Known, and part of the shell: another program cannot run them, and their words are data.</summary>
    static readonly HashSet<string> Builtins = Set(
        "eval compgen complete bind trap enable shopt alias unalias pushd popd fc hash builtin command exec export declare typeset set read mapfile " +
        "readarray local readonly unset source . cd let getopts exit return wait kill sleep : ulimit umask jobs shift");

    /// <summary>They evaluate `a[$(command)]` even when it is quoted.</summary>
    static readonly HashSet<string> Evaluators = Set("test [ read printf unset let declare typeset local readonly export mapfile readarray getopts wait");

    /// <summary>Commands known here that another program could run: `strace git push`.</summary>
    static readonly HashSet<string> Runnable =
    [
        .. Readers.Concat(Deleters).Concat(Copiers).Concat(NetworkCommands).Concat(PackageTools).Concat(SecretCommands).Concat(OtherIdentities)
            .Concat(Shells).Concat(Interpreters).Concat(UnreadCommands).Concat(Wrappers.Keys)
            .Concat(["git", "gh", "tar", "bsdtar", "rsync", "openssl", "dotnet", "deno"]).Except(Builtins),
    ];

    /// <summary>Their first word is a verb or a target of their own, not a command.</summary>
    static readonly HashSet<string> VerbTools = Set("dotnet cargo go npm pnpm yarn bun make gmake mvn gradle gradlew just");

    /// <summary>
    /// Variables that only change how a command talks or which of its own settings it takes. Any other may name a program or
    /// options (`CC`, `GOFLAGS`, `RUSTC_WRAPPER`), so it is unclear.
    /// </summary>
    static readonly HashSet<string> PlainVariables = Set(
        "CI NO_COLOR FORCE_COLOR CLICOLOR CLICOLOR_FORCE TERM COLUMNS LINES LANG LANGUAGE LC_ALL LC_CTYPE LC_MESSAGES LC_NUMERIC LC_COLLATE LC_TIME TZ " +
        "CONFIGURATION VERBOSE DEBUG V PORT NODE_ENV RUST_BACKTRACE RUST_LOG DOTNET_NOLOGO DOTNET_CLI_TELEMETRY_OPTOUT DOTNET_CLI_UI_LANGUAGE " +
        "DOTNET_ENVIRONMENT ASPNETCORE_ENVIRONMENT PYTHONUNBUFFERED PYTHONDONTWRITEBYTECODE");

    [GeneratedRegex(@"[A-Za-z_]\w*")]
    private static partial Regex VariableName();

    /// <summary>`%n` in the format of printf: it puts a number in the variable its argument names.</summary>
    [GeneratedRegex(@"%[-+ #0'*.0-9]*[hjlLtz]*n")]
    private static partial Regex PrintfCount();

    /// <summary>What stands before the path in a pathspec: `:(glob)`, `:!`, `:/`.</summary>
    [GeneratedRegex(@"^:(?:\([^)]*\)|[/!^]+:?)?")]
    private static partial Regex PathspecMagic();

    /// <summary>A parent of a stash: the third one holds the untracked files.</summary>
    [GeneratedRegex(@"\bstash(?:@\{[^}]*\})?[\^~]")]
    private static partial Regex StashParent();

    /// <summary>`python3.12` is python, `pip3` is pip.</summary>
    [GeneratedRegex(@"^(python|ipython|pip|node|perl|ruby|php|lua)[0-9][0-9.]*\z")]
    private static partial Regex VersionedName();

    /// <summary>One command line: every command in it is checked in each folder it could run in.</summary>
    sealed partial class ShellClassifier(Classifier owner, string cwd)
    {
        const int MaxFolders = 32;

        readonly List<Finding> _found = [];
        readonly HashSet<string> _folders = [cwd];
        List<string> _here = [cwd];
        string _shown = "";
        string? _raw;
        bool _piped, _nested, _ignoreChanged;

        /// <summary>Words that are text by their place: a commit message, the pattern of a search.</summary>
        readonly HashSet<ShellWord> _text = new(ReferenceEqualityComparer.Instance);

        /// <summary>Every command is a known read, in the plainest form: no wrapper, variable, script or folder read as a whole.</summary>
        public bool OnlyReads { get; private set; } = true;

        public List<Finding> Run(string text)
        {
            if (ShellReader.Read(text, out var problem) is not { } commands)
            {
                return [new(Unclear, problem)];
            }
            // What runs in the background, or in a pipe, can come after what is written later: all that the line changes counts
            // from its start. The first round only finds out what that is.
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
            Round(commands);
            return _found;
        }

        void Round(IReadOnlyList<ShellCommand> commands)
        {
            var either = false;
            for (var i = 0; i < commands.Count; i++)
            {
                var command = commands[i];
                if (command.Before != "&&")
                {
                    _here = [.. _folders];
                }
                either = command.Before == "||" || (either && command.Before is "&&" or "|");
                var next = i + 1 < commands.Count ? commands[i + 1].Before : "";
                _shown = string.Join(' ', command.Assignments.Select(a => $"{a.Key}={a.Value}").Concat(command.Words.Select(w => w.Text)));
                _raw = command.Words.Count > 0 ? command.Words[0].Text : null;
                _piped = command.Before == "|";
                Command(command);
                _wrote |= !OnlyReads || _changed;
                if (command.Words.Count > 0 && command.Words[0].Text == "cd")
                {
                    ChangeFolder(command.Words, certain: !either && command.Before != "|" && next != "|");
                }
            }
        }

        void Add(string category, string? what = null) => _found.Add(new(category, what ?? _shown));

        void AddUnknown(string what) => _found.Add(new(Unclear, what, Unknown: true));

        void Command(ShellCommand command)
        {
            var words = command.Words.ToList();
            if (_changed && (command.Redirects.Count > 0 || !Covered(words)))
            {
                // It is not there yet, so nobody can say where the name of a link leads.
                Add(Unclear, "a link or a variable made in the same line");
            }
            foreach (var (name, value) in command.Assignments)
            {
                Variable(name, value);
            }
            foreach (var redirect in command.Redirects)
            {
                Redirect(redirect);
            }
            OnlyReads &= command.Assignments.Count == 0;
            if (words.Count == 0)
            {
                return;
            }
            if (Covered(words))
            {
                _wrote = true;
                Aftermath(words);
                return;
            }
            var given = words.Count;
            var clear = Unwrap(words);
            OnlyReads &= clear && words.Count == given;
            if (!clear || words.Count == 0)
            {
                return;
            }
            if (Covered(words))
            {
                _wrote = true;
                Aftermath(words);
                return;
            }
            Brings(words.Skip(1), '-', "an option", IsPlainName(words[0].Text) && HarmlessOptions.Contains(Name(words[0].Text)));
            Invoke(words);
            Literal(words.Where(_text.Contains), "a pattern or a text");
            if (words.Skip(1).Any(w => HasUrl(w.Text) && !_text.Contains(w)))
            {
                Add(Network);
            }
        }

        /// <summary>The program and its words, wrappers removed.</summary>
        void Invoke(List<ShellWord> words)
        {
            if (words[0].Glob || words[0].Tilde)
            {
                Add(Unclear, "the name of the command");
                return;
            }
            var (word, name) = (words[0].Text, Name(words[0].Text));
            if (!IsPlainName(word))
            {
                // A file, not a program of the system: inside the worktree it is a script of the project.
                OnlyReads = false;
                Paths([words[0]], reads: true, deletes: false, _here);
                if (!Runnable.Contains(name) && !Builtins.Contains(name))
                {
                    var args = words[1..];
                    Own(words, name);
                    Other(name, [.. args.Select(a => a.Text)]);
                    var tool = name == "mvnw" ? "mvn" : name;
                    if (ProjectTools.TryGetValue(tool, out var known))
                    {
                        Tool(tool, known, args);
                    }
                    Later(args, 0);
                    Paths(args, reads: false, deletes: false, _here);
                    return;
                }
                if (!Shells.Contains(name) && !Interpreters.Contains(name))
                {
                    AddUnknown($"{word}, a file with the name of another command");
                }
            }
            Program(name, words);
        }

        /// <summary>A variable set for a command; <paramref name="value"/> null when nobody can read it here.</summary>
        void Variable(string name, string? value)
        {
            // make expands what the environment gives it: `CI='$(shell x)'` runs x.
            if (!PlainVariables.Contains(name) || value is null
                || !value.All(c => char.IsAsciiLetterOrDigit(c) || "._-:,+@=".Contains(c) || (c == '/' && name == "TZ")))
            {
                Add(Unclear, $"it sets {name}, which may change what commands do");
            }
        }

        static string Name(string word)
        {
            var name = word[(word.LastIndexOfAny(['/', '\\']) + 1)..];
            name = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4].ToLowerInvariant() : name;
            return VersionedName().Match(name) is { Success: true } versioned ? versioned.Groups[1].Value : name;
        }

        /// <summary>Removes `nohup`, `env X=1`, `timeout 60` and the like. False when nothing is left to look at.</summary>
        bool Unwrap(List<ShellWord> words)
        {
            while (words.Count > 0 && IsPlainName(words[0].Text) && Wrappers.TryGetValue(Name(words[0].Text), out var options))
            {
                var wrapper = Name(words[0].Text);
                if (options.Parse(words[1..], leading: true) is not { } parsed || parsed.Options.Exists(o => o.Value is { Glob: true }))
                {
                    Add(Unclear, $"an option of {wrapper}");
                    return false;
                }
                if (wrapper == "command" && parsed.Has("v", "V"))
                {
                    return false;
                }
                if (wrapper == "time")
                {
                    foreach (var output in parsed.Values("o", "output"))
                    {
                        Write(output);
                    }
                }
                words.Clear();
                words.AddRange(parsed.Operands);
                while (wrapper == "time" && words.Count > 0 && ShellReader.Assignment(words[0].Text) is { } timed)
                {
                    // Variables for the keyword of Bash; the program /usr/bin/time would run a file with this name.
                    Variable(timed.Key, timed.Value.Contains('/') ? null : timed.Value);
                    words.RemoveAt(0);
                }
                if (wrapper == "env")
                {
                    if (words is [{ Text: "-" }, ..])
                    {
                        words.RemoveAt(0);
                    }
                    // For env any word with `=` is a variable, whatever its name.
                    while (words.Count > 0 && words[0].Text.Split('=', 2) is [var set, var value])
                    {
                        Variable(set, value);
                        words.RemoveAt(0);
                    }
                    if (words.Count == 0)
                    {
                        Add(Secrets);
                        return false;
                    }
                }
                if (wrapper == "timeout" && words.Count > 0)
                {
                    if (!Duration().IsMatch(words[0].Text))
                    {
                        Add(Unclear, "the time limit of timeout");
                        return false;
                    }
                    words.RemoveAt(0);
                }
            }
            return true;
        }

        void Redirect(ShellRedirect redirect)
        {
            var target = redirect.Target.Text;
            if (target is "/dev/null" or "/dev/stdout" or "/dev/stderr" or "/dev/stdin" or "/dev/tty")
            {
                return;
            }
            var what = $"{redirect.Operator} {target}";
            if (target.StartsWith("/dev/tcp/", StringComparison.Ordinal) || target.StartsWith("/dev/udp/", StringComparison.Ordinal))
            {
                Add(Network, what);
                return;
            }
            OnlyReads &= !redirect.Writes;
            if (redirect.Writes)
            {
                Made(target, operand: true);
            }
            if (redirect.Target.Glob || UnknownHome(redirect.Target))
            {
                Add(Unclear, what);
                return;
            }
            foreach (var folder in _here)
            {
                var file = SensitivePaths.Resolve(target, folder);
                owner.AddPath(_found, file, what, redirect.Writes, redirect.Writes);
                _ignoreChanged |= redirect.Writes && Path.GetFileName(file) == ".gitignore";
                Named(file, what, reads: !redirect.Writes, deletes: redirect.Writes);
            }
        }

        /// <summary>`~name`, `~+`: somebody else's folder, or one only the shell knows.</summary>
        static bool UnknownHome(ShellWord word) => word.Tilde && word.Text.Length > 1 && word.Text[1] != '/';

        void Program(string name, List<ShellWord> words)
        {
            var args = words.Skip(1).ToList();
            var texts = args.Select(a => a.Text).ToList();
            Own(words, name);
            SpecialWords(name, args);
            if (UnreadCommands.Contains(name))
            {
                Add(Unclear);
            }
            if (OtherIdentities.Contains(name))
            {
                Add(Wider);
            }
            if (SecretCommands.Contains(name) || (name == "set" && texts.Count == 0)
                || (name is "export" or "declare" or "typeset" or "readonly" or "local" && (texts.TrueForAll(t => t.StartsWith('-')) || texts.Exists(t => ShortOptions(t).Contains('p')))))
            {
                Add(Secrets);
            }
            if (name is "export" or "declare" or "typeset" or "readonly" or "local" or "unset")
            {
                foreach (var text in texts.Where(t => !t.StartsWith('-')))
                {
                    var set = text.Split('=', 2);
                    Variable(set[0].TrimEnd('+'), set.ElementAtOrDefault(1) ?? "");
                }
                // `declare -n CI=PATH` gives PATH a second name. For export `-n` only undoes the export.
                var harmless = name switch { "export" => "npx", "unset" => "v", _ => "gprx" };
                if (texts.Exists(t => t.StartsWith('-') && t.Skip(1).Any(c => !harmless.Contains(c))))
                {
                    Add(Unclear, $"an option of {name}");
                }
            }
            else if (name is "read" or "mapfile" or "readarray"
                || (name == "printf" && (texts.Exists(t => t.StartsWith("-v", StringComparison.Ordinal)) || PrintfCount().IsMatch(texts.Find(t => t != "--")?.Replace("%%", "") ?? "")))
                || (name == "wait" && texts.Exists(t => ShortOptions(t).Contains('p'))))
            {
                Add(Unclear, "a variable with a value that cannot be read here");
            }
            else if (name == "getopts")
            {
                Variable(texts.ElementAtOrDefault(1) ?? "", "");
            }
            else if (name == "let")
            {
                foreach (Match variable in texts.SelectMany(t => VariableName().Matches(t)))
                {
                    Variable(variable.Value, "");
                }
            }
            else if (name == "set" && texts.TakeWhile(t => t != "--").Any(t => t is ['-' or '+', ..] && t.Skip(1).Any(c => !"euvxo".Contains(c))
                || t is "allexport" or "keyword" or "posix" or "history" or "histexpand" or "privileged"))
            {
                // `set -k`: any word like `CC=x` is a variable for the command.
                Add(Unclear, "an option of set");
            }
            if (name == "jobs" && texts.Exists(t => ShortOptions(t).Contains('x')))
            {
                Add(Unclear, "a command run by jobs");
            }
            if (name == "cd" && texts.TrueForAll(t => t.StartsWith('-')))
            {
                Named(SensitivePaths.Resolve("~", cwd), "the home folder", reads: true, deletes: false);
            }
            if (name == "cd" && _raw != "cd")
            {
                // `builtin cd ..`: the folders are followed only for a plain cd.
                Add(Unclear, "the folder it runs in");
            }

            if ((Evaluators.Contains(name) && texts.Exists(t => t.Contains('`') || t.Contains("$(", StringComparison.Ordinal)))
                || (name is "mapfile" or "readarray" && texts.Exists(t => t.StartsWith('-') && t.Contains('C'))))
            {
                Add(Unclear, $"a command inside an argument of {name}");
            }
            OnlyReads &= name is "git" or "team" or "cd" or "test" or "[" or "find" or "jq" || Readers.Contains(name) || TextCommands.Contains(name);
            if (Reader(name, args))
            {
                return;
            }
            Options(name, args);

            var reads = Readers.Contains(name) || TextCommands.Contains(name);
            var deletes = Deleters.Contains(name);
            switch (name)
            {
                case "git":
                    Git(args, out reads, out var folders, out var verb);
                    Paths(args, reads, deletes: !reads, folders, whole: verb is "rm" or "mv");
                    Other(name, texts);
                    return;
                case "gh":
                    Gh(texts);
                    break;
                case "team":
                    Team(texts);
                    // What it says to the team is text.
                    Paths(args, reads: true, deletes: false, _here, text: true);
                    return;
                case "find":
                    if (texts.Any(t => t is "-exec" or "-execdir" or "-ok" or "-okdir"))
                    {
                        Add(Unclear);
                    }
                    deletes = texts.Any(t => t == "-delete" || t.StartsWith("-fprint", StringComparison.Ordinal) || t == "-fls");
                    reads = !deletes;
                    if (deletes && (args.Count == 0 || args[0].Text.StartsWith('-')))
                    {
                        args.Insert(0, new ShellWord("."));
                    }
                    break;
                case "tar" or "bsdtar" when texts.Count > 0
                    && ((texts[0].StartsWith('-') ? "" : texts[0]).Contains('x') || texts.Any(t => t is "--extract" or "--get" || ShortOptions(t).Contains('x'))):
                    Add(Unclear, "the files an archive writes");
                    break;
                case "tar" or "bsdtar":
                    Tar(args);
                    return;
                case "rsync":
                    if (texts.Any(t => t.Contains(':')))
                    {
                        Add(Network);
                    }
                    deletes = true;
                    if (texts.Exists(t => t.StartsWith("--del", StringComparison.Ordinal)) && Operands(name, args).LastOrDefault() is { } target)
                    {
                        // It empties the target of all that is not in the source.
                        Paths([target], reads: false, deletes: true, _here, whole: true);
                    }
                    break;
            }
            _changed |= MakesLinks(name, args);
            if (name is "cp" or "mv" or "rsync")
            {
                Moved(Sources(name, args));
            }
            if (Shells.Contains(name) || Interpreters.Contains(name) || name is "source" or ".")
            {
                Script(name, args);
            }
            var before = _found.Count;
            Other(name, texts);
            // A package manager that fetches takes names of packages; with `run` or `exec` it takes a command.
            if (!(Runnable.Contains(name) || Builtins.Contains(name)) || VerbTools.Contains(name)
                || (PackageTools.Contains(name) && (_found.Count == before || texts.Exists(t => t is "run" or "exec" or "x" or "dlx"))))
            {
                Later(args, VerbTools.Contains(name) ? AfterVerb(name, args) : 0);
            }
            if (Copiers.Contains(name) || name is "rsync" or "mv")
            {
                Contents([.. args.Where(a => !a.Text.StartsWith('-')).Union(Operands(name, args))]);
            }
            if (name == "rsync" || (name == "cp" && texts.Exists(t => t is "--recursive" or "--archive" || ShortOptions(t).IndexOfAny(['r', 'R', 'a']) >= 0)))
            {
                Search(Sources(name, args), hidden: true, links: name == "cp" && texts.Exists(t => t == "--dereference" || ShortOptions(t).Contains('L')));
            }
            if (Copiers.Contains(name))
            {
                Paths(args, reads: false, deletes: false, _here);
                Destination(name, args);
                return;
            }
            Paths(args, reads, deletes, _here, WholeFolder.Contains(name) && !reads, text: TextCommands.Contains(name));
        }

        /// <summary>The words that are no value of an option; all that are no option when one is not known.</summary>
        static List<ShellWord> Operands(string name, List<ShellWord> args) =>
            FileWriters[name].Parse(args)?.Operands ?? args.FindAll(a => !a.Text.StartsWith('-'));

        /// <summary>`cp -r pack/. .` writes what is in the folder, whatever its own name.</summary>
        void Contents(List<ShellWord> args)
        {
            foreach (var folder in args.SelectMany(a => _here.Select(h => SensitivePaths.Resolve(a.Text, h))))
            {
                if (folder != owner._paths.Root && SensitivePaths.HoldsSettings(folder))
                {
                    Add(Wider, $"{_shown} (the folder holds settings of agents)");
                }
            }
        }

        /// <summary>The letters of `-abc`; empty for anything else.</summary>
        static string ShortOptions(string text) => text.Length > 1 && text[0] == '-' && text[1] != '-' ? text[1..] : "";

        static int AfterVerb(string name, List<ShellWord> args)
        {
            var verb = args.FindIndex(a => !a.Text.StartsWith('-'));
            if (verb >= 0 && name is "npm" or "pnpm" or "yarn" or "bun" && args[verb].Text is "run" or "run-script")
            {
                verb = args.FindIndex(verb + 1, a => !a.Text.StartsWith('-'));
            }
            return verb < 0 ? args.Count : verb + 1;
        }

        /// <summary>
        /// The words given to a program that is not known here: any of them may start a command it runs (`flock x git push`),
        /// or be a whole one (`flock x -c 'git push'`). Every known command among them counts, not only the first.
        /// </summary>
        void Later(List<ShellWord> args, int from)
        {
            if (_nested)
            {
                return;
            }
            _nested = true;
            for (var i = from; i < args.Count; i++)
            {
                var text = args[i].Text;
                Own(args[i..], Name(text));
                var first = text.Split([' ', '\t', '\n'], 2, StringSplitOptions.RemoveEmptyEntries);
                if (first.Length == 2)
                {
                    // Prose starts with other words; after `-c` it is a command line whatever it starts with.
                    if (Runs(first[0]) || Builtins.Contains(first[0]) || ShellReader.Assignment(first[0]) is not null
                        || (i > 0 && args[i - 1].Text is "-c" or "--command"))
                    {
                        foreach (var folder in _here)
                        {
                            var inner = new ShellClassifier(owner, folder);
                            _found.AddRange(inner.Run(text));
                            _changed |= inner._changed;
                            _odd.UnionWith(inner._odd);
                            _moved |= inner._moved;
                        }
                    }
                }
                else if (Runs(text))
                {
                    var words = args[i..];
                    if (Unwrap(words) && words.Count > 0)
                    {
                        Program(Name(words[0].Text), words);
                    }
                }
            }
            _nested = false;
        }

        /// <summary>A known command by its name or whole path; `tests/node` is just a folder.</summary>
        static bool Runs(string word) => (word.IndexOfAny(['/', '\\']) < 0 || Path.IsPathRooted(word)) && Runnable.Contains(Name(word));

        /// <summary>Clear only when it runs a script file: inline code and code read from a pipe are not.</summary>
        void Script(string name, List<ShellWord> args)
        {
            if (args.Count == 1 && !UnreadShells.Contains(name) && (args[0].Text is "--version" or "--help" || (name == "python" && args[0].Text == "-V")))
            {
                return;
            }
            for (var i = 0; i < args.Count && !UnreadShells.Contains(name); i++)
            {
                var arg = args[i].Text;
                if (name == "python" && arg == "-m" && i + 1 < args.Count)
                {
                    var module = args[(i + 1)..];
                    if (module[0].Glob || CodeModules.Contains(module[0].Text))
                    {
                        break;
                    }
                    Program(Name(module[0].Text), module);
                    return;
                }
                if (!arg.StartsWith('-'))
                {
                    // /dev/stdin and /proc/self/fd/0: the script is whatever the pipe brings.
                    if (args[i].Glob || arg.StartsWith("/dev/", StringComparison.Ordinal) || arg.StartsWith("/proc/", StringComparison.Ordinal)
                        || (name is "node" or "nodejs" && arg == "inspect"))
                    {
                        break;
                    }
                    Own(args[i..], Name(arg));
                    Later(args, i + 1);
                    return;
                }
                if (!ScriptOptions.TryGetValue(name, out var known) || !known.Contains(arg))
                {
                    break;
                }
            }
            Add(Unclear, $"code passed to {name}");
        }

        void Own(List<ShellWord> words, string name)
        {
            static string Plain(string word) => word.StartsWith("./", StringComparison.Ordinal) ? word[2..] : word;
            foreach (var (category, prefixes) in owner._agent.Delegation.Categories)
            {
                foreach (var prefix in prefixes)
                {
                    var wanted = prefix.Split(' ');
                    if (words.Count >= wanted.Length
                        && (Plain(wanted[0]) == Plain(words[0].Text) || (!wanted[0].Contains('/') && (wanted[0] == name || wanted[0] == words[0].Text[(words[0].Text.LastIndexOf('/') + 1)..])))
                        && wanted.Skip(1).SequenceEqual(words.Skip(1).Take(wanted.Length - 1).Select(w => w.Text)))
                    {
                        Add(category);
                    }
                }
            }
        }

        void Git(List<ShellWord> args, out bool reads, out List<string> folders, out string verb)
        {
            verb = "";
            folders = _here;
            reads = true;
            var i = 0;
            for (; i < args.Count && args[i].Text.StartsWith('-'); i++)
            {
                switch (args[i].Text)
                {
                    case "-C" when i + 1 < args.Count:
                        i++;
                        var to = args[i].Text;
                        if (args[i].Glob || UnknownHome(args[i]))
                        {
                            Add(Unclear, "the folder git runs in");
                        }
                        folders = [.. folders.Select(f => SensitivePaths.Resolve(to, f))];
                        break;
                    case "-c" or "--config-env":
                        Add(Wider);
                        i++;
                        break;
                    case "--no-pager" or "-P" or "-p" or "--paginate" or "--version" or "--help" or "--no-optional-locks":
                        break;
                    default:
                        Add(Unclear, $"git {args[i].Text}");
                        return;
                }
            }
            if (i >= args.Count)
            {
                return;
            }
            verb = args[i].Text;
            GitOptions(verb, args[(i + 1)..]);
            var rest = args[(i + 1)..].Select(a => a.Text).ToList();
            var first = rest.FirstOrDefault(r => !r.StartsWith('-'));
            // git takes long options cut short: `--outp=x`.
            reads = (GitReaders.Contains(verb) && !rest.Any(r => r.StartsWith("--ou", StringComparison.Ordinal))) || GitLists(verb, rest);
            if (verb == "add")
            {
                GitAdd(args[(i + 1)..], folders);
            }
            else if (verb == "commit")
            {
                GitCommit(args[(i + 1)..], folders);
            }
            else if (verb == "mv")
            {
                List<ShellWord> moved = [.. args[(i + 1)..].Where(a => !a.Text.StartsWith('-')).SkipLast(1)];
                _changed |= HoldLinks(moved);
                Moved(moved);
            }
            else if (!reads && GitMoves.Contains(verb))
            {
                // Files of another commit, with any name.
                _moved = true;
            }
            if ((!reads || verb is "add" or "commit") && folders.Exists(f => !owner._paths.IsInside(f)))
            {
                Add(DeleteOutside);
            }
            else if (folders.Exists(f => !owner._paths.IsInside(f)))
            {
                AddUnknown($"{_shown} (in a folder outside the worktree)");
            }
            // Elsewhere than in the root, a repository that is not the project's may answer, with settings that run programs.
            OnlyReads &= reads && verb is not ("add" or "commit" or "grep" or "remote") && folders.TrueForAll(f => f == owner._paths.Root);
            if (folders.Exists(owner._paths.InPlantedRepository))
            {
                Add(Unclear, "a git repository in an ordinary folder, whose settings can run programs");
            }
            if ((reads && verb is not ("branch" or "tag")) || verb == "archive")
            {
                foreach (var word in args[(i + 1)..].Where(a => !a.Text.StartsWith('-') && !_text.Contains(a)
                    && (a.Text.StartsWith(':') || a.Text.IndexOfAny(['*', '?', '[', '\\']) >= 0)))
                {
                    // git expands these itself: `git show ':(glob).env'`, `git diff -- '.e*'`. Nothing is written in the files, so
                    // `git add '*.md'` is ordinary; a pattern that is one plain name counts as that name.
                    var pattern = PathspecMagic().Replace(word.Text, "");
                    Filter(pattern, folders, writes: false, settings: pattern.IndexOfAny(['*', '?', '[']) < 0);
                }
            }
            // Only the first word is a subcommand: in `git stash -a -m list` it is the message.
            if (verb == "stash" && rest is not ["show" or "list", ..] && rest.Exists(r => r is "--include-untracked" or "--all" || ShortOptions(r).Split('m')[0].IndexOfAny(['u', 'a']) >= 0))
            {
                // Later any `git log -p --all` shows what it takes, ignored files too, and names none of them.
                foreach (var folder in folders.Select(f => owner._paths.IsInside(f) ? owner._paths.Root : f).Distinct())
                {
                    owner.Search(_found, folder, _shown, hidden: true, links: false, _ => false);
                }
            }
            if ((verb == "stash" && first == "show" && rest.Exists(r => r == "--include-untracked" || ShortOptions(r).Contains('u')))
                || (reads && rest.Exists(r => StashParent().IsMatch(r))))
            {
                Add(Unclear, "the untracked files of a stash");
            }
            if (!reads && GitOverwrites.Contains(verb)
                && args[(i + 1)..].Exists(a => !a.Text.StartsWith('-') && !_text.Contains(a) && (a.Text.StartsWith(':') || a.Text.IndexOfAny(['*', '?', '[', '\\']) >= 0)))
            {
                // git expands these itself, in all its folders: `git rm '*.md'`, `git restore ':(top)x'`.
                Add(Unclear, $"the files git {verb} changes");
            }
            if (verb == "lfs" && !rest.Contains("push") && first is not ("ls-files" or "status" or "env" or "version"))
            {
                Add(Unclear, "what git lfs changes");
            }
            if (GitPush.Contains(verb) || (verb is "lfs" or "subtree" && rest.Contains("push"))
                || (verb == "remote" && first is not (null or "show" or "get-url")))
            {
                Add(Push);
            }
            else if (GitNetwork.Contains(verb) || (verb is "lfs" or "subtree" && rest.Exists(r => r is "fetch" or "pull" or "add"))
                || (verb == "archive" && rest.Exists(r => r.StartsWith("--rem", StringComparison.Ordinal))) || (verb == "submodule" && first is "update" or "add")
                || (verb == "remote" && first == "show"))
            {
                Add(Network);
            }
            else if (verb.StartsWith("credential", StringComparison.Ordinal) || (verb == "var" && rest.Exists(r => ShortOptions(r).Contains('l'))))
            {
                Add(Secrets);
            }
            else if (verb == "config")
            {
                var lists = first == "list" || rest.Exists(r => r is "--list" or "--get-regexp" || ShortOptions(r).Contains('l'));
                if (!lists && first != "get" && !rest.Exists(r => r.StartsWith("--get", StringComparison.Ordinal)))
                {
                    Add(Wider);
                }
                else if (lists || rest.Exists(r => r.StartsWith("http.", StringComparison.OrdinalIgnoreCase) || r.StartsWith("credential.", StringComparison.OrdinalIgnoreCase)))
                {
                    // Headers with a token, helpers, addresses with a password.
                    Add(Secrets);
                }
            }
            else if (verb is "apply" or "am" or "filter-branch")
            {
                Add(Unclear, $"what git {verb} changes");
            }
            else if (!GitReaders.Contains(verb) && !GitKnown.Contains(verb))
            {
                Add(Unclear, $"git {verb}, which may be an alias");
            }
            if (verb == "diff" && rest.Exists(r => r.StartsWith("--no-i", StringComparison.Ordinal)))
            {
                Search([.. args[(i + 1)..].Where(a => !a.Text.StartsWith('-'))], hidden: true, links: false);
            }
            if (verb == "grep" && rest.Any(r => r.StartsWith("--no-index", StringComparison.Ordinal) || r.StartsWith("--unt", StringComparison.Ordinal)))
            {
                folders.ForEach(f => owner.Search(_found, f, _shown, hidden: true, links: false, _ => false));
            }
            if ((verb == "rebase" && rest.Any(r => ShortOptions(r).Contains('x') || r.StartsWith("--ex", StringComparison.Ordinal)))
                || (verb == "bisect" && first == "run") || (verb == "submodule" && first == "foreach")
                || (verb == "grep" && rest.Any(r => ShortOptions(r).Contains('O') || r.StartsWith("--op", StringComparison.Ordinal))))
            {
                Add(Unclear, $"commands run by git {verb}");
            }
        }

        /// <summary>Commands that can change things, in the forms that only list them.</summary>
        static bool GitLists(string verb, List<string> rest) => (verb, rest) switch
        {
            // With --list the other words are patterns.
            ("branch" or "tag", _) when rest.Exists(r => r is "-l" or "--list") => rest.TrueForAll(r => !r.StartsWith('-') || r is "-l" or "--list" or "-a" or "-r" or "-n"),
            ("branch", _) => rest.TrueForAll(r => r is "--show-current" or "--list" or "-l" or "-a" or "--all" or "-r" or "--remotes" or "-v" or "-vv"),
            ("tag", _) => rest.TrueForAll(r => r is "-l" or "--list" or "-n"),
            ("remote", _) => rest.TrueForAll(r => r is "-v" or "--verbose"),
            ("worktree" or "stash", ["list", ..]) => true,
            ("stash", ["show", ..]) => true,
            _ => false,
        };

        void Gh(List<string> args)
        {
            var words = new List<string>();
            for (var i = 0; i < args.Count; i++)
            {
                if (args[i] is "-R" or "--repo")
                {
                    i++;
                }
                else if (!args[i].StartsWith('-'))
                {
                    words.Add(args[i]);
                }
            }
            var area = words.ElementAtOrDefault(0);
            if (area is null or "help" or "version")
            {
                return;
            }
            var reads = area is "search" or "status" or "browse"
                || (area == "api" && !args.Any(a => a is "--input" or "--field" or "--raw-field" || a.StartsWith("--method", StringComparison.Ordinal)
                    || a.StartsWith("--field=", StringComparison.Ordinal) || a.StartsWith("--raw-field=", StringComparison.Ordinal) || a.StartsWith("--input=", StringComparison.Ordinal)
                    || ShortOptions(a) is ['X' or 'f' or 'F', ..]))
                || words.ElementAtOrDefault(1) is "view" or "list" or "ls" or "status" or "diff" or "checks" or "watch" or "download";
            Add(area == "auth" ? Secrets : reads ? Network : Push);
            Add(Network);
        }

        /// <summary>The agent's own protocol commands only: without `--as` the command acts as the human.</summary>
        void Team(List<string> args)
        {
            var names = new List<string>();
            var rest = new List<string>();
            for (var i = 0; i < args.Count; i++)
            {
                if (args[i] == "--as")
                {
                    names.Add(args.ElementAtOrDefault(++i) ?? "");
                }
                else if (args[i].StartsWith("--as=", StringComparison.Ordinal) || args[i].StartsWith("--as:", StringComparison.Ordinal))
                {
                    names.Add(args[i][5..]);
                }
                else
                {
                    rest.Add(args[i]);
                }
            }
            var own = names.Count > 0 && names.All(n => n == owner._agent.Name)
                && ClaudeAdapter.ProtocolCommands.Any(c => c.Split(' ') is var p && p.SequenceEqual(rest.Take(p.Length)));
            if (!own)
            {
                Add(Wider);
            }
        }

        /// <summary>Package managers, remote tools, and commands that show or use credentials.</summary>
        void Other(string name, List<string> args)
        {
            var words = args.Where(a => !a.StartsWith('-')).Take(3).ToList();
            var first = words.ElementAtOrDefault(0);
            var second = words.ElementAtOrDefault(1);
            if (name switch
                {
                    "gcloud" or "az" => args.Any(a => a.Contains("token", StringComparison.OrdinalIgnoreCase) || a.Contains("secret", StringComparison.OrdinalIgnoreCase)),
                    "aws" => first is "configure" or "secretsmanager" or "sso" or "sts" || second == "get-login-password",
                    "npm" or "pnpm" or "yarn" => first is "token" or "login" or "adduser",
                    "dotnet" => first == "user-secrets",
                    "docker" or "podman" => first == "login",
                    "kubectl" => (first, second) is ("config", "view") or ("get", "secret" or "secrets"),
                    _ => false,
                })
            {
                Add(Secrets);
            }
            if (NetworkCommands.Contains(name)
                || (PackageTools.Contains(name) && args.TakeWhile(a => !ScriptVerbs.Contains(a) && !(name == "bundle" && a == "exec")).Any(PackageVerbs.Contains))
                || (name == "yarn" && first is null)
                || (name == "go" && (first == "mod" || (first == "run" && args.Exists(a => a.Contains('@')))))
                || (name == "dotnet" && (first is "restore" or "nuget" or "tool" or "workload" or "package" || (first is "add" or "new" && (args.Contains("package") || args.Contains("install")))))
                || (name is "mvn" or "gradle" or "gradlew" && args.Any(a => a.Contains("deploy", StringComparison.Ordinal) || a.Contains("publish", StringComparison.OrdinalIgnoreCase)))
                || (name == "openssl" && first == "s_client"))
            {
                Add(Network);
            }
            if (name is "bun" or "deno" && (first == "eval" || args.Any(a => a is "-e" or "--eval" or "-p" or "--print")))
            {
                Add(Unclear, $"code passed to {name}");
            }
        }

        /// <summary>`cp a b dir`: only the last one is written, or the folder of `-t`.</summary>
        void Destination(string name, List<ShellWord> args)
        {
            // `-rt dir`: the letters may also be the value of another option, so the last word counts too.
            foreach (var (cluster, at) in args.Select((a, n) => (ShortOptions(a.Text), n)).Where(a => a.Item1.IndexOf('t') > 0).ToList())
            {
                var joined = cluster[(cluster.IndexOf('t') + 1)..];
                var given = joined.Length > 0 ? args[at] with { Text = joined } : args.ElementAtOrDefault(at + 1);
                if (given is { } folder)
                {
                    Write(folder);
                }
            }
            var i = args.FindIndex(a => a.Text == "-t" || a.Text.StartsWith("--t", StringComparison.Ordinal)
                || (a.Text.StartsWith("-t", StringComparison.Ordinal) && a.Text.Length > 2));
            var target = i < 0 ? args.LastOrDefault(a => !a.Text.StartsWith('-'))
                : args[i].Text.Contains('=') ? new ShellWord(args[i].Text[(args[i].Text.IndexOf('=') + 1)..], args[i].Glob)
                : args[i].Text == "-t" || args[i].Text.StartsWith("--", StringComparison.Ordinal) ? args.ElementAtOrDefault(i + 1)
                : new ShellWord(args[i].Text[2..], args[i].Glob);
            if (target is not null)
            {
                Paths([target], reads: false, deletes: true, _here);
            }
            if (i < 0 && Operands(name, args).LastOrDefault() is { } last && last != target)
            {
                // `cp a -- -l`
                Paths([last], reads: false, deletes: true, _here);
            }
        }

        /// <summary>Every argument may name a file, also after `=`, `:`, `@` or a short option.</summary>
        void Paths(List<ShellWord> args, bool reads, bool deletes, List<string> folders, bool whole = false, bool text = false)
        {
            OnlyReads &= reads;
            var end = args.FindIndex(a => a.Text == "--");
            foreach (var (at, arg) in args.Index().Where(a => !_text.Contains(a.Item)))
            {
                if (!reads)
                {
                    Made(arg.Text, operand: end >= 0 && at > end);
                }
                if (UnknownHome(arg))
                {
                    Add(Unclear, $"the folder {arg.Text}");
                    continue;
                }
                foreach (var candidate in Candidates(arg.Text))
                {
                    if (candidate != arg.Text && candidate is ['~', not '/', ..])
                    {
                        // `of=~name/x`: the shell may read it as a home folder.
                        Add(Unclear, $"the folder {candidate}");
                        continue;
                    }
                    foreach (var folder in folders)
                    {
                        if (owner._paths.Expand(candidate, arg.Glob, folder) is not { } files)
                        {
                            Add(Unclear, $"the files {arg.Text} matches");
                            continue;
                        }
                        foreach (var file in files)
                        {
                            owner.AddPath(_found, file, _shown, writes: !reads, mayDelete: deletes && file != "/dev/null");
                            _ignoreChanged |= !reads && Path.GetFileName(file) == ".gitignore";
                            if (!text)
                            {
                                Named(file, _shown, reads, deletes);
                            }
                            if (whole && owner._paths.IsRootOrAbove(file))
                            {
                                Add(Wider);
                            }
                        }
                    }
                }
            }
        }

        /// <summary>A word that names a file of the rules of agents, or one outside the worktree, even only to read it.</summary>
        void Named(string file, string what, bool reads, bool deletes)
        {
            if (file.StartsWith("/dev/", StringComparison.Ordinal) && file[5..] is "null" or "zero" or "stdin" or "stdout" or "stderr" or "tty" or "urandom")
            {
                return;
            }
            if (!deletes && !owner._paths.IsInside(file))
            {
                AddUnknown($"{what} (it names a path outside the worktree)");
            }
            else if (reads && owner._paths.IsProtected(file))
            {
                AddUnknown($"{what} (it names settings or rules of agents)");
            }
        }

        static IEnumerable<string> Candidates(string text)
        {
            if (text.Length > 0)
            {
                // Also `-l`: after `--` it is a name.
                yield return text;
            }
            if (!text.StartsWith('-'))
            {
                if (text.StartsWith('@') && text.Length > 1)
                {
                    yield return text[1..];
                }
            }
            else if (text.Length > 2 && text[1] != '-')
            {
                yield return text[2..];
                if (text.IndexOfAny(['/', '.', '~'], 2) is > 2 and var start)
                {
                    // `-ft../x`: letters before the value.
                    yield return text[start..];
                }
            }
            // After the first `=`, and after every `:`: git has `:0:.env`.
            var equals = text.IndexOf('=');
            for (var at = 0; at + 1 < text.Length; at++)
            {
                if (at == equals || text[at] == ':')
                {
                    yield return text[(at + 1)..].TrimStart('@') is { Length: > 0 } value ? value : "@";
                }
            }
        }
    }
}
