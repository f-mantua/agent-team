namespace AgentTeam.Cli.Runner.Permit;

public sealed partial class Classifier
{
    static readonly ShellOptions TarOptions = new("c t z j J v p h a f= create list file= gzip bzip2 xz verbose exclude= totals");

    static readonly HashSet<string> MavenGoals = Set("clean validate compile test-compile test package integration-test verify");

    sealed partial class ShellClassifier
    {
        /// <summary>The options of a program that is not only a reader, and whether it is known at all.</summary>
        void Options(string name, List<ShellWord> args)
        {
            if (FileWriters.TryGetValue(name, out var writer))
            {
                Check(name, writer, args);
            }
            else if (name is "find" or "jq")
            {
                Check(name, name == "find" ? FindOptions : JqOptions, args);
            }
            else if (ToolRunners.TryGetValue(name, out var runner))
            {
                if (args.Count > 1 && args[0].Text == runner.Verb && runner.Options.Parse(args[1..], leading: true) is { Operands: { Count: > 0 } command })
                {
                    if (Unwrap(command) && command.Count > 0)
                    {
                        Invoke(command);
                    }
                }
                else
                {
                    AddUnknown($"{_shown}, which is not a known form of {name}");
                }
            }
            else if (ProjectTools.TryGetValue(name, out var tool))
            {
                Tool(name, tool, args);
            }
            else if (!TextCommands.Contains(name) && !Builtins.Contains(name) && !UnreadCommands.Contains(name) && !NetworkCommands.Contains(name)
                && !SecretCommands.Contains(name) && !OtherIdentities.Contains(name) && !Shells.Contains(name) && !Interpreters.Contains(name)
                && name is not ("git" or "gh" or "team" or "tar" or "bsdtar" or "test" or "["))
            {
                AddUnknown($"{name}, which is not a known program");
            }
        }

        ShellOptions.Parsed? Check(string name, ShellOptions options, List<ShellWord> args, bool leading = false)
        {
            var parsed = options.Parse(args, leading);
            if (parsed is null)
            {
                AddUnknown($"an option of {name} in {_shown}");
            }
            if (name != "find")
            {
                // find reads no word after its folders as a file: `find . -name *.cs` only fails.
                Values(parsed, args);
            }
            return parsed;
        }

        void Tool(string name, ShellOptions options, List<ShellWord> args)
        {
            // These pass what follows the name of a script to the script; the others read their options anywhere before `--`.
            var scripts = name is "pnpm" or "yarn" or "bun";
            if (Check(name, options, args, scripts) is not { } parsed)
            {
                return;
            }
            Formats(name, parsed);
            var operands = parsed.Operands;
            if (operands.Count == 0)
            {
                return;
            }
            var verb = operands[0].Text;
            if (ToolVerbs.TryGetValue(name, out var verbs) && !verbs.Contains(verb))
            {
                AddUnknown($"{name} {verb}, which is not a known command");
            }
            if (name == "mvn")
            {
                // `exec:java`, and any plugin by its name, can run a program.
                operands.FindAll(o => !MavenGoals.Contains(o.Text)).ForEach(o => AddUnknown($"mvn {o.Text}, which is not a known goal"));
            }
            if (scripts && verb == "run")
            {
                Check(name, options, operands[1..], leading: true);
            }
            if (name is "make" or "gmake")
            {
                operands.ForEach(o => MakeVariable(o.Text));
            }
        }

        /// <summary>A tool that rewrites all the files of a folder: settings and rules of agents too, when it holds them.</summary>
        void Formats(string name, ShellOptions.Parsed parsed)
        {
            var writes = name switch
            {
                "prettier" => parsed.Has("w", "write"),
                "eslint" => parsed.Has("fix"),
                "gofmt" => parsed.Has("w"),
                "ruff" => parsed.Has("fix") || (parsed.Operands is [{ Text: "format" }, ..] && !parsed.Has("check", "diff")),
                "black" or "isort" => !parsed.Has("check", "diff", "version", "help"),
                _ => false,
            };
            if (!writes)
            {
                return;
            }
            foreach (var target in parsed.Operands.Skip(name == "ruff" ? 1 : 0).DefaultIfEmpty(new ShellWord(".")))
            {
                if (!target.Glob && target.Text.IndexOfAny(['*', '?', '[', '{', '!']) >= 0)
                {
                    // Quoted: the tool expands it.
                    Filter(target.Text.TrimStart('!'), _here, writes: true);
                    continue;
                }
                if (_here.SelectMany(h => owner._paths.Expand(target.Text, target.Glob, h) ?? []).Any(f => owner._paths.IsRootOrAbove(f) || SensitivePaths.HoldsSettings(f)
                    || owner._paths.SettingsIn(f) is null or { Count: > 0 }))
                {
                    Add(Wider, $"{_shown} (it writes in a folder that holds settings of agents)");
                }
            }
        }

        /// <summary>`make X=value`: a plain value of a variable that names no shell and no options.</summary>
        void MakeVariable(string text)
        {
            var at = text.IndexOf('=');
            if (at < 0)
            {
                return;
            }
            var (name, value) = (text[..at], text[(at + 1)..]);
            if (name.Contains("SHELL", StringComparison.Ordinal) || name.Contains("FLAGS", StringComparison.Ordinal)
                || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-') || !value.All(c => char.IsAsciiLetterOrDigit(c) || "._-/+,:".Contains(c)))
            {
                AddUnknown($"a variable of make: {text}");
            }
        }

        /// <summary>Only packing files into an archive, and listing one.</summary>
        void Tar(List<ShellWord> args)
        {
            if (args.Count > 0 && !args[0].Text.StartsWith('-'))
            {
                // `tar czf x`: the same letters without the dash, where only the last may take a value.
                var letters = args[0].Text;
                var file = letters.IndexOf('f');
                args = [args[0] with { Text = file >= 0 && file < letters.Length - 1 ? "-?" : "-" + letters }, .. args[1..]];
            }
            if (Check("tar", TarOptions, args) is not { } parsed)
            {
                Paths(args, reads: false, deletes: true, _here);
                return;
            }
            var packs = parsed.Has("c", "create");
            foreach (var archive in parsed.Values("f", "file").Where(a => a.Text != "-"))
            {
                if (archive.Text.Contains(':'))
                {
                    Add(Network);
                }
                Paths([archive], reads: !packs, deletes: packs, _here);
            }
            if (packs)
            {
                Search(parsed.Operands, hidden: true, links: parsed.Has("h"));
            }
            Paths(parsed.Operands, reads: true, deletes: false, _here);
        }
    }
}
