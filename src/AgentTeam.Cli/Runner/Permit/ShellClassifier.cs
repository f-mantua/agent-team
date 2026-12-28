using System.Text.RegularExpressions;

namespace AgentTeam.Cli.Runner.Permit;

public sealed partial class Classifier
{
    static HashSet<string> Set(string words) => new(words.Split(' '), StringComparer.Ordinal);

    /// <summary>Commands that only read: naming `TEAM.md` or `.claude` in them changes nothing.</summary>
    static readonly HashSet<string> Readers = Set(
        "cat less more head tail ls grep egrep fgrep rg wc diff cmp stat file find tree echo printf cd pwd test [ true false basename dirname " +
        "realpath readlink cut tr uniq jq which type du md5sum sha1sum sha256sum awk gawk mawk sed nl od hexdump strings column team");

    static readonly HashSet<string> GitReaders = Set(
        "status diff log show add commit blame annotate ls-files ls-tree grep rev-parse rev-list describe cat-file shortlog whatchanged show-ref for-each-ref merge-base name-rev var help version");

    /// <summary>Known git commands that are in no list below. Any other word may be an alias, which can run anything.</summary>
    static readonly HashSet<string> GitKnown = Set(
        "branch tag checkout switch restore reset rebase merge cherry-pick revert stash clean worktree rm mv init gc fsck prune notes bisect reflog " +
        "range-diff format-patch archive bundle remote config submodule lfs subtree sparse-checkout check-ignore rerere pack-refs maintenance");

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
        "npx bunx uvx pipx nuget gem composer apt apt-get dnf yum pacman brew snap apk choco winget " +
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
    static readonly HashSet<string> PlainOptions = Set("-e -u -x -eu -ex -ux -eux -B -O -OO -s -S -E -I -v -q --test --watch");

    /// <summary>They build or run commands that are not on the line, or change what a later word means.</summary>
    static readonly HashSet<string> UnreadCommands = Set(
        "eval xargs parallel watch alias unalias trap enable shopt pushd popd unzip patch cpio script expect screen tmux at batch crontab doskey hash fc vi vim nvim ex ed emacs gdb lldb");

    /// <summary>Their options that take a value, by wrapper: `nice -n 5 make` runs `make`.</summary>
    static readonly Dictionary<string, HashSet<string>> Wrappers = new(StringComparer.Ordinal)
    {
        ["nohup"] = [], ["busybox"] = [], ["toybox"] = [], ["setsid"] = [], ["builtin"] = [], ["command"] = [], ["exec"] = Set("-a"), ["time"] = [],
        ["nice"] = Set("-n"), ["ionice"] = Set("-c -n"), ["timeout"] = Set("-s -k"), ["stdbuf"] = Set("-i -o -e"), ["env"] = Set("-u"),
    };

    static readonly HashSet<string> RiskyVariables = Set("PATH IFS ENV BASH_ENV SHELL HOME CDPATH EDITOR VISUAL PAGER NODE_OPTIONS PROMPT_COMMAND PERL5OPT RUBYOPT");
    static readonly string[] RiskyPrefixes = ["LD_", "DYLD_", "GIT_", "PYTHON", "AGENT_TEAM", "BASH_FUNC", "DOTNET_STARTUP", "NPM_CONFIG", "npm_config"];

    /// <summary>`python3.12` is python, `pip3` is pip.</summary>
    [GeneratedRegex(@"^(python|ipython|pip|node|perl|ruby|php|lua)[0-9][0-9.]*\z")]
    private static partial Regex VersionedName();

    [GeneratedRegex(@"system\s*\(|getline|[|>@]")]
    private static partial Regex AwkRuns();

    /// <summary>The sed commands e (run), r (read) and w (write), and the same flags of `s`.</summary>
    [GeneratedRegex(@"(^|[;{}0-9$/!\s])[erRwW]\s+\S|(^|[;{}0-9$])e\s*($|;)|[/|#,][gpIiMm0-9]*[ew][gpIiMm0-9]*\s*(;|}|$|\s)")]
    private static partial Regex SedRuns();

    /// <summary>One command line: every command in it is checked in each folder it could run in.</summary>
    sealed class ShellClassifier(Classifier owner, string cwd)
    {
        const int MaxFolders = 32;

        readonly List<Finding> _found = [];
        readonly HashSet<string> _folders = [cwd];
        List<string> _here = [cwd];
        string _shown = "";
        string? _raw;

        public List<Finding> Run(string text)
        {
            if (ShellReader.Read(text, out var problem) is not { } commands)
            {
                return [new(Unclear, problem)];
            }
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
                Command(command);
                if (command.Words.Count > 0 && command.Words[0].Text == "cd")
                {
                    ChangeFolder(command.Words, certain: !either && command.Before != "|" && next != "|");
                }
            }
            return _found;
        }

        void Add(string category, string? what = null) => _found.Add(new(category, what ?? _shown));

        void ChangeFolder(IReadOnlyList<ShellWord> words, bool certain)
        {
            var to = words.Skip(1).Where(w => w.Text is not ("-P" or "-L" or "--")).ToList();
            if (to.Count > 1 || to.Any(w => w.Glob || w.Text.StartsWith('-')) || _folders.Count > MaxFolders)
            {
                Add(Unclear, "the folder it runs in");
                return;
            }
            var target = to.Count == 0 ? "~" : to[0].Text;
            var moved = _here.Select(h => SensitivePaths.Resolve(target, h)).Distinct().ToList();
            _folders.UnionWith(moved);
            _here = certain ? moved : [.. _folders];
        }

        void Command(ShellCommand command)
        {
            foreach (var (name, _) in command.Assignments)
            {
                Variable(name);
            }
            foreach (var redirect in command.Redirects)
            {
                Redirect(redirect);
            }
            var words = command.Words.ToList();
            if (words.Count == 0 || owner._allowed.Command([.. words.Select(w => w.Text)]))
            {
                return;
            }
            if (!Unwrap(words) || words.Count == 0 || owner._allowed.Command([.. words.Select(w => w.Text)]))
            {
                return;
            }
            if (words[0].Glob || words[0].Tilde)
            {
                Add(Unclear, "the name of the command");
                return;
            }
            Program(Name(words[0].Text), words);
        }

        void Variable(string name)
        {
            if (RiskyVariables.Contains(name) || RiskyPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal)))
            {
                Add(Unclear, $"it sets {name}, which changes what commands do");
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
            while (words.Count > 0 && Wrappers.TryGetValue(Name(words[0].Text), out var valued))
            {
                var wrapper = Name(words[0].Text);
                words.RemoveAt(0);
                while (words.Count > 0 && words[0].Text.StartsWith('-') && words[0].Text.Length > 1)
                {
                    var option = words[0].Text;
                    words.RemoveAt(0);
                    if (option == "--")
                    {
                        break;
                    }
                    if (wrapper == "command" && option is "-v" or "-V")
                    {
                        return false;
                    }
                    if (wrapper == "env" && !(option is "-i" or "-u" || option.StartsWith("--unset=", StringComparison.Ordinal)))
                    {
                        Add(Unclear, $"env {option}");
                        return false;
                    }
                    if (valued.Contains(option) && words.Count > 0)
                    {
                        words.RemoveAt(0);
                    }
                }
                if (wrapper == "env")
                {
                    while (words.Count > 0 && ShellReader.Assignment(words[0].Text) is { } set)
                    {
                        Variable(set.Key);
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
            if (redirect.Target.Glob || UnknownHome(redirect.Target))
            {
                Add(Unclear, what);
                return;
            }
            foreach (var folder in _here)
            {
                owner.AddPath(_found, SensitivePaths.Resolve(target, folder), what, redirect.Writes, redirect.Writes);
            }
        }

        /// <summary>`~name`, `~+`: somebody else's folder, or one only the shell knows.</summary>
        static bool UnknownHome(ShellWord word) => word.Tilde && word.Text.Length > 1 && word.Text[1] != '/';

        void Program(string name, List<ShellWord> words)
        {
            var args = words.Skip(1).ToList();
            var texts = args.Select(a => a.Text).ToList();
            Own(words, name);
            if (UnreadCommands.Contains(name))
            {
                Add(Unclear);
            }
            if (OtherIdentities.Contains(name))
            {
                Add(Wider);
            }
            if (SecretCommands.Contains(name) || (name is "export" or "declare" or "typeset" or "set" && (texts.Count == 0 || texts[0] == "-p")))
            {
                Add(Secrets);
            }
            if (name is "export" or "declare" or "typeset" or "readonly" or "local" or "unset")
            {
                texts.ForEach(t => Variable(t.Split('=')[0].TrimEnd('+')));
            }

            else if (name is "read" or "mapfile" or "readarray" || (name == "printf" && texts.Contains("-v")))
            {
                texts.ForEach(Variable);
            }
            if (name == "cd" && _raw != "cd")
            {
                // `builtin cd ..`: the folders are followed only for a plain cd.
                Add(Unclear, "the folder it runs in");
            }

            var reads = Readers.Contains(name);
            var deletes = Deleters.Contains(name);
            switch (name)
            {
                case "git":
                    Git(args, out reads, out var folders);
                    Paths(args, reads, deletes: false, folders);
                    Other(name, texts);
                    return;
                case "gh":
                    Gh(texts);
                    break;
                case "team":
                    Team(texts);
                    break;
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
                case "awk" or "gawk" or "mawk":
                    TakeProgram(args, "-f", "-e", AwkRuns());
                    break;
                case "sed":
                    deletes = texts.Any(t => t.StartsWith("--in-place", StringComparison.Ordinal) || ShortOptions(t).Contains('i'));
                    reads = !deletes;
                    TakeProgram(args, "-f", "-e", SedRuns());
                    break;
                case "tar" or "bsdtar" when texts.Count > 0
                    && ((texts[0].StartsWith('-') ? "" : texts[0]).Contains('x') || texts.Any(t => t is "--extract" or "--get" || ShortOptions(t).Contains('x'))):
                    Add(Unclear, "the files an archive writes");
                    break;
                case "grep" or "egrep" or "fgrep" when texts.Any(t => t is "--recursive" or "--dereference-recursive" || ShortOptions(t).IndexOfAny(['r', 'R']) >= 0):
                case "rg" when texts.Any(t => t is "--hidden" or "--unrestricted" or "--no-ignore" || ShortOptions(t).IndexOfAny(['u', '.']) >= 0):
                    Search(args);
                    break;
                case "rsync":
                    if (texts.Any(t => t.Contains(':')))
                    {
                        Add(Network);
                    }
                    deletes = true;
                    break;
            }
            if (Shells.Contains(name) || Interpreters.Contains(name))
            {
                Script(name, args);
            }
            Other(name, texts);
            if (Copiers.Contains(name) || name is "rsync" or "mv")
            {
                Contents(args);
            }
            if (Copiers.Contains(name))
            {
                Paths(args, reads: false, deletes: false, _here);
                Destination(args);
                return;
            }
            Paths(args, reads, deletes, _here, WholeFolder.Contains(name) && !reads);
        }

        /// <summary>`cp -r pack/. .` writes what is in the folder, whatever its own name.</summary>
        void Contents(List<ShellWord> args)
        {
            foreach (var folder in args.Where(a => !a.Text.StartsWith('-')).SelectMany(a => _here.Select(h => SensitivePaths.Resolve(a.Text, h))))
            {
                if (folder != owner._paths.Root && SensitivePaths.HoldsSettings(folder))
                {
                    Add(Wider, $"{_shown} (the folder holds settings of agents)");
                }
            }
        }

        /// <summary>The letters of `-abc`; empty for anything else.</summary>
        static string ShortOptions(string text) => text.Length > 1 && text[0] == '-' && text[1] != '-' ? text[1..] : "";

        /// <summary>The program text of awk and sed is no path: it is checked for commands and removed.</summary>
        void TakeProgram(List<ShellWord> args, string fileOption, string textOption, Regex runs)
        {
            var programs = new List<ShellWord>();
            for (var i = 0; i + 1 < args.Count; i++)
            {
                if (args[i].Text == textOption || args[i].Text == "--expression")
                {
                    programs.Add(args[i + 1]);
                }
            }
            if (programs.Count == 0 && !args.Any(a => a.Text.StartsWith(fileOption, StringComparison.Ordinal) || a.Text.StartsWith("--file", StringComparison.Ordinal)))
            {
                var first = 0;
                while (first < args.Count && args[first].Text.StartsWith('-'))
                {
                    // awk -F: and -v x=1 take a value.
                    first += args[first].Text is "-F" or "-v" ? 2 : 1;
                }
                if (first < args.Count)
                {
                    programs.Add(args[first]);
                }
            }
            if (programs.Any(p => runs.IsMatch(p.Text)) || args.Any(a => a.Text.StartsWith("--expression=", StringComparison.Ordinal)))
            {
                Add(Unclear, "a program that can run commands or write files");
            }
            args.RemoveAll(a => programs.Any(p => ReferenceEquals(p, a)));
        }

        void Search(List<ShellWord> args)
        {
            var named = args.Where(a => !a.Text.StartsWith('-')).Skip(args.Any(a => a.Text is "-e" or "-f") ? 0 : 1).Select(a => a.Text).ToList();
            foreach (var folder in _here)
            {
                foreach (var target in named.DefaultIfEmpty("."))
                {
                    switch (owner._paths.HoldsSecret(SensitivePaths.Resolve(target, folder)))
                    {
                        case true:
                            Add(Secrets, $"{_shown} (it reaches a credential file)");
                            break;
                        case null:
                            Add(Unclear, "a search in too many files");
                            break;
                    }
                }
            }
        }

        /// <summary>Clear only when it runs a script file: inline code and code read from a pipe are not.</summary>
        void Script(string name, List<ShellWord> args)
        {
            for (var i = 0; i < args.Count; i++)
            {
                var arg = args[i].Text;
                if (name.StartsWith("python", StringComparison.Ordinal) && arg == "-m" && i + 1 < args.Count)
                {
                    var module = args[(i + 1)..];
                    Program(Name(module[0].Text), module);
                    return;
                }
                if (arg is "--version" or "--help" or "-V")
                {
                    return;
                }
                if (!arg.StartsWith('-'))
                {
                    // /dev/stdin and /proc/self/fd/0: the script is whatever the pipe brings.
                    if (args[i].Glob || arg.StartsWith("/dev/", StringComparison.Ordinal) || arg.StartsWith("/proc/", StringComparison.Ordinal))
                    {
                        break;
                    }
                    Own(args[i..], Name(arg));
                    return;
                }
                // -e runs text everywhere but in a shell, where it only stops at the first error.
                if (!PlainOptions.Contains(arg) || (arg.Contains('e') && !arg.StartsWith("--", StringComparison.Ordinal) && !Shells.Contains(name)))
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

        void Git(List<ShellWord> args, out bool reads, out List<string> folders)
        {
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
            var verb = args[i].Text;
            var rest = args[(i + 1)..].Select(a => a.Text).ToList();
            var first = rest.FirstOrDefault(r => !r.StartsWith('-'));
            reads = GitReaders.Contains(verb) && !rest.Any(r => r.StartsWith("--output", StringComparison.Ordinal));
            if (GitPush.Contains(verb) || (verb is "lfs" or "subtree" && first == "push")
                || (verb == "remote" && first is not (null or "show" or "get-url")))
            {
                Add(Push);
            }
            else if (GitNetwork.Contains(verb) || (verb is "lfs" or "subtree" && first is "fetch" or "pull" or "add") || (verb == "submodule" && first is "update" or "add")
                || (verb == "remote" && first == "show"))
            {
                Add(Network);
            }
            else if (verb.StartsWith("credential", StringComparison.Ordinal))
            {
                Add(Secrets);
            }
            else if (verb == "config")
            {
                if (first is not ("get" or "list") && !rest.Any(r => r is "-l" or "--list" || r.StartsWith("--get", StringComparison.Ordinal)))
                {
                    Add(Wider);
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
            if (verb is "rebase" or "bisect" && rest.Any(r => r is "run" or "-x" || r.StartsWith("--exec", StringComparison.Ordinal))
                || (verb == "submodule" && first == "foreach") || (verb == "grep" && rest.Any(r => r.StartsWith("-O", StringComparison.Ordinal))))
            {
                Add(Unclear, $"commands run by git {verb}");
            }
        }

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
                || (name == "go" && first == "mod")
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
        void Destination(List<ShellWord> args)
        {
            var i = args.FindIndex(a => a.Text == "-t" || a.Text.StartsWith("--target-directory", StringComparison.Ordinal)
                || (a.Text.StartsWith("-t", StringComparison.Ordinal) && a.Text.Length > 2));
            var target = i < 0 ? args.LastOrDefault(a => !a.Text.StartsWith('-'))
                : args[i].Text.Contains('=') ? new ShellWord(args[i].Text[(args[i].Text.IndexOf('=') + 1)..], args[i].Glob)
                : args[i].Text is "-t" or "--target-directory" ? args.ElementAtOrDefault(i + 1)
                : new ShellWord(args[i].Text[2..], args[i].Glob);
            if (target is not null)
            {
                Paths([target], reads: false, deletes: true, _here);
            }
        }

        /// <summary>Every argument may name a file, also after `=`, `:`, `@` or a short option.</summary>
        void Paths(List<ShellWord> args, bool reads, bool deletes, List<string> folders, bool whole = false)
        {
            foreach (var arg in args)
            {
                if (UnknownHome(arg))
                {
                    Add(Unclear, $"the folder {arg.Text}");
                    continue;
                }
                foreach (var candidate in Candidates(arg.Text))
                {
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
                            if (whole && file == owner._paths.Root)
                            {
                                Add(Wider);
                            }
                        }
                    }
                }
            }
        }

        static IEnumerable<string> Candidates(string text)
        {
            if (!text.StartsWith('-'))
            {
                if (text.Length > 0)
                {
                    yield return text;
                }
                if (text.StartsWith('@') && text.Length > 1)
                {
                    yield return text[1..];
                }
            }
            else if (text.Length > 2 && text[1] != '-')
            {
                yield return text[2..];
            }
            foreach (var mark in "=:")
            {
                if (text.IndexOf(mark) is >= 0 and var at && at + 1 < text.Length)
                {
                    yield return text[(at + 1)..].TrimStart('@') is { Length: > 0 } value ? value : "@";
                }
            }
        }
    }
}
