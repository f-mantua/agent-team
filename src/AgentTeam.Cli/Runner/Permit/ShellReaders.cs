using System.Text.RegularExpressions;

namespace AgentTeam.Cli.Runner.Permit;

/// <summary>
/// Commands that read files but can also write or run something, and programs that run the rest of their line (010,
/// contracts/delegation.md §2). Both are read by lists of what is safe: anything else is unclear. An option whose value is
/// optional somewhere (GNU or macOS) is `?`: the next word is then checked as a file; one with no common reading is not listed.
/// </summary>
public sealed partial class Classifier
{
    static readonly ShellOptions GrepOptions = new(
        "# E F G P i v w x c L l q s b H h n o z a U r R T I y e= f= m= A= B= C= d= D= extended-regexp fixed-strings basic-regexp perl-regexp " +
        "ignore-case no-ignore-case invert-match word-regexp line-regexp count files-with-matches files-without-match quiet silent no-messages " +
        "byte-offset with-filename no-filename line-number only-matching null null-data text recursive dereference-recursive initial-tab " +
        "line-buffered version help color? colour? regexp= file= max-count= after-context= before-context= context? directories= devices= " +
        "include= exclude= exclude-dir= exclude-from= label= binary-files=");

    static readonly ShellOptions RgOptions = new(
        "# n N i s S l c w x v F P U o H I h q a b p L z 0 V e= f= g= t= T= m= A= B= C= M= d= j= r= E= files files-with-matches " +
        "files-without-match count count-matches line-number no-line-number ignore-case case-sensitive smart-case fixed-strings word-regexp " +
        "line-regexp invert-match multiline multiline-dotall pcre2 heading no-heading json vimgrep with-filename " +
        "no-filename only-matching quiet stats trim text column byte-offset follow null no-messages pretty passthru no-config " +
        "type-list version help crlf regexp= file= glob= iglob= type= type-not= max-count= max-depth= max-columns= max-filesize= replace= " +
        "after-context= before-context= context= sort= sortr= color= colors= threads= encoding= engine=");

    static readonly ShellOptions SortOptions = new(
        "b d f g i M h n R r V c C m s u z k= t= o= S= T= parallel= key= field-separator= output= buffer-size= temporary-directory= unique " +
        "reverse numeric-sort human-numeric-sort version-sort general-numeric-sort ignore-case stable zero-terminated random-sort month-sort " +
        "merge dictionary-order ignore-leading-blanks version help");

    static readonly ShellOptions UniqOptions = new(
        "c d D u i z f= s= w= count repeated unique ignore-case zero-terminated all-repeated? skip-fields= skip-chars= check-chars= version help");

    static readonly ShellOptions SedOptions = new(
        "n E r s u z i? e= quiet silent regexp-extended separate unbuffered null-data posix in-place? expression= line-length= version help");

    static readonly ShellOptions AwkOptions = new("F= v= field-separator= assign= version help");

    // In a set the delimiter does not end the expression: only plain sets without it are read (`[a-z]`, no `[]x]`, no class).
    // `(?>…)`: the `^` is never given back as a member, or `[^]` would pass for a whole set.
    const string SedAddress = @"(?:\d+(?:~\d+)?|\$|/(?:[^/\\\n\[]|\\.|\[(?>\^?)[^\]\[/\\\n]+\])+/I?)";
    const string SedCommand = @"(?:[pdq=]|s(?<d>[/|#,:])(?:(?!\k<d>)[^\\\n\[]|\\.|\[(?>\^?)(?:(?!\k<d>)[^\]\[\\\n])+\])*\k<d>(?:(?!\k<d>)[^\\\n]|\\.)*\k<d>[gpIi0-9]*)";

    /// <summary>Only print, delete, quit and `s` without the flags that run or write, each with its lines.</summary>
    [GeneratedRegex($@"^(?:\s*(?:{SedAddress}(?:,(?:{SedAddress}|\+\d+))?\s*!?\s*)?{SedCommand}\s*(?:;|\n|\z))+\s*\z", RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex SafeSed();

    const string AwkRegex = @"/(?:[^/\\\n\[]|\\.|\[(?>\^?)[^\]\[/\\\n]+\])+/";
    const string AwkString = @"""(?:[^""\\\n]|\\.)*""";
    const string AwkValue = @"(?:length(?:\(\$\d+\))?|NR|NF|FNR|\$(?:\d+|NF))";
    const string AwkTest = $@"(?:![a-z]+\[\$\d+\]\+\+|!?\s*(?:{AwkRegex}|{AwkValue}(?:\s*(?:==|!=|<=|>=|<|>|!?~)\s*(?:{AwkString}|{AwkRegex}|{AwkValue}|\d+(?:\.\d+)?))?))";
    const string AwkPattern = $@"(?:BEGIN|END|{AwkTest}(?:\s*(?:&&|\|\||,)\s*{AwkTest})*)";
    const string AwkName = @"(?!(?:getline|ENVIRON|PROCINFO|SYMTAB|FUNCTAB)\b)[A-Za-z_]\w*(?!\w)";
    const string AwkAction = $@"\{{(?:{AwkString}|\$(?:\d+|NF)(?!\w)|{AwkName}|\d+(?:\.\d+)?(?![\w.])|[,;+*%=?: \t-])*\}}";

    /// <summary>
    /// Patterns, and actions made of names, fields, strings and sums: no call, no `|` or `>` that is not a comparison. A
    /// `/` stands only where a regular expression must start, so that strings are read as awk reads them.
    /// </summary>
    [GeneratedRegex($@"^\s*(?:(?:{AwkPattern}\s*)?{AwkAction}[\s;]*|{AwkPattern}[ \t]*(?:[;\n][\s;]*|\z))+\z", RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex SafeAwk();

    /// <summary>The end of the name of a backup copy, not a path.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9._~-]*\z")]
    private static partial Regex BackupSuffix();

    /// <summary>jq shows the variables of the environment.</summary>
    [GeneratedRegex(@"(?<![.\w""])env\b|\$\s*ENV\b")]
    private static partial Regex JqEnvironment();

    /// <summary>jq reads the files these name, wherever they are.</summary>
    [GeneratedRegex(@"(?<![.\w])(import|include)\b")]
    private static partial Regex JqModules();

    sealed partial class ShellClassifier
    {
        /// <summary>False when the command is none of these, or needs the general checks too.</summary>
        bool Reader(string name, List<ShellWord> args)
        {
            if (name == "jq" && args.Exists(a => JqModules().IsMatch(a.Text)))
            {
                Add(Unclear, "a file that jq loads");
            }
            switch (name)
            {
                case "awk" or "gawk" or "mawk":
                    Awk(args);
                    return true;
                case "sed":
                    Sed(args);
                    return true;
                case "grep" or "egrep" or "fgrep":
                    Grep(args);
                    return true;
                case "rg":
                    Ripgrep(args);
                    return true;
                case "sort" when Known(SortOptions, args) is { } sort:
                    foreach (var output in sort.Values("o", "output"))
                    {
                        Write(output);
                    }
                    Read(sort.Operands);
                    return true;
                case "uniq" when Known(UniqOptions, args) is { } uniq:
                    if (uniq.Operands.Exists(o => o.Glob))
                    {
                        Add(Unclear, "the file uniq writes");
                    }
                    Read(uniq.Operands.Take(1));
                    foreach (var output in uniq.Operands.Skip(1))
                    {
                        Write(output);
                    }
                    return true;
                case "sort" or "uniq":
                    return true;
                case "jq" when args.Exists(a => JqEnvironment().IsMatch(a.Text)):
                    Add(Secrets);
                    return false;
            }
            if (!FileReaders.TryGetValue(name, out var options))
            {
                return false;
            }
            if (Known(options, args) is { } plain)
            {
                if (name is "less" or "more" && plain.Operands.Exists(o => o.Text.StartsWith('+')))
                {
                    Add(Unclear, $"a command given to {name}");
                }
                if (name == "diff")
                {
                    // It reads all the files of two folders.
                    Search(plain.Operands, hidden: true, links: true);
                }
                if (name is not ("which" or "type"))
                {
                    Read(plain.Operands);
                }
            }
            return true;
        }

        /// <summary>Null, and unclear, when an option is not in the list.</summary>
        ShellOptions.Parsed? Known(ShellOptions options, List<ShellWord> args, bool leading = false)
        {
            var parsed = options.Parse(args, leading);
            if (parsed is null)
            {
                Add(Unclear, $"an option of {_shown}");
            }
            Values(parsed, args);
            return parsed;
        }

        void Read(IEnumerable<ShellWord> files) => Paths([.. files], reads: true, deletes: false, _here);

        void Write(ShellWord file)
        {
            Made(file.Text, operand: true);
            Paths([file], reads: false, deletes: true, _here);
        }

        void Awk(List<ShellWord> args)
        {
            if (Known(AwkOptions, args, leading: true) is not { Operands: [var program, .. var files] })
            {
                return;
            }
            Literal([program], "a program");
            if (!SafeAwk().IsMatch(program.Text))
            {
                Add(Unclear, "an awk program that may run commands or write files");
            }
            Read(files);
        }

        void Sed(List<ShellWord> args)
        {
            if (Known(SedOptions, args) is not { } parsed)
            {
                return;
            }
            var edits = parsed.Has("i", "in-place");
            var files = parsed.Operands;
            if (edits && files is [{ Text: "" }, ..])
            {
                // The sed of macOS: `-i ''`.
                files.RemoveAt(0);
            }
            var programs = parsed.Values("e", "expression").ToList();
            if (programs.Count == 0 && files.Count > 0)
            {
                programs.Add(files[0]);
                files.RemoveAt(0);
            }
            Literal(programs, "a program");
            if (!programs.TrueForAll(p => SafeSed().IsMatch(p.Text)))
            {
                Add(Unclear, "a sed program that may run commands or write files");
            }
            if (!parsed.Values("i", "in-place").All(s => BackupSuffix().IsMatch(s.Text)))
            {
                Add(Unclear, "the backup files of sed");
            }
            Paths(files, reads: !edits, deletes: edits, _here);
            foreach (var suffix in parsed.Values("i", "in-place").Where(s => s.Text.Length > 0))
            {
                // `sed -i.md p TEAM` keeps a copy in TEAM.md; so does `sed -i.md p TEA?`, for every name that it matches.
                var names = files.Where(f => f.Glob).SelectMany(f => _here.SelectMany(h => owner._paths.Expand(f.Text, glob: true, h) ?? []));
                Paths([.. files.Select(f => f.Text).Concat(names).Select(n => new ShellWord(n + suffix.Text))], reads: false, deletes: true, _here);
            }
        }

        void Grep(List<ShellWord> args)
        {
            if (Known(GrepOptions, args) is not { } parsed)
            {
                return;
            }
            var targets = Targets(parsed);
            if (parsed.Has("r", "R", "recursive", "dereference-recursive") || parsed.Values("d", "directories").Any(d => d.Text == "recurse"))
            {
                Search(targets, hidden: true, links: parsed.Has("R", "dereference-recursive"));
            }
            Read(targets.Concat(parsed.Values("f", "file", "exclude-from")));
            Filters(parsed.Values("include", "exclude"), targets);
        }

        void Ripgrep(List<ShellWord> args)
        {
            if (Known(RgOptions, args) is not { } parsed)
            {
                return;
            }
            var lists = parsed.Has("files", "type-list", "version", "V", "help", "h");
            var targets = lists ? parsed.Operands : Targets(parsed);
            // Without a path it reads the pipe when there is one, else the folder. A type also takes hidden files.
            if (!lists && (targets.Count > 0 || !_piped))
            {
                Search(targets, hidden: parsed.Has("t", "type"), links: parsed.Has("L", "follow"));
            }
            Read(targets.Concat(parsed.Values("f", "file")));
            Filters(parsed.Values("g", "glob", "iglob"), targets);
        }

        /// <summary>Filters by name of a search: for `rg` one that takes a file wins over "hidden" and `.gitignore`.</summary>
        void Filters(IEnumerable<ShellWord> filters, List<ShellWord> targets)
        {
            foreach (var filter in filters)
            {
                foreach (var target in targets.DefaultIfEmpty(new ShellWord(".")))
                {
                    var folders = _here.SelectMany(h => owner._paths.Expand(target.Text, target.Glob, h) ?? []);
                    Filter(filter.Text.TrimStart('!'), folders, writes: false);
                }
            }
        }

        /// <summary>A pattern the program expands itself, below <paramref name="folders"/>.</summary>
        void Filter(string pattern, IEnumerable<string> folders, bool writes, bool settings = true)
        {
            foreach (var folder in folders.Distinct())
            {
                if (owner._paths.Reached(pattern, folder, writes) is not { } reached)
                {
                    Add(Unclear, $"the files {pattern} matches");
                    continue;
                }
                if (reached.Secrets)
                {
                    Add(Secrets, $"{_shown} ({pattern} can match a credential file)");
                }
                if (reached.Settings && writes)
                {
                    Add(Wider, $"{_shown} ({pattern} can match settings or rules of agents)");
                }
                else if (reached.Settings && settings)
                {
                    AddUnknown($"{_shown} ({pattern} can match settings or rules of agents)");
                }
            }
        }

        /// <summary>The words after the pattern, which is the first one unless an option gives it.</summary>
        List<ShellWord> Targets(ShellOptions.Parsed parsed)
        {
            var given = parsed.Has("e", "f", "regexp", "file") ? 0 : 1;
            _text.UnionWith(parsed.Operands.Take(given).Concat(parsed.Values("e", "regexp")));
            return [.. parsed.Operands.Skip(given)];
        }

        void Search(List<ShellWord> targets, bool hidden, bool links)
        {
            foreach (var folder in _here)
            {
                foreach (var target in targets.DefaultIfEmpty(new ShellWord(".")))
                {
                    if (owner._paths.Expand(target.Text, target.Glob, folder) is not { } files)
                    {
                        Add(Unclear, $"the files {target.Text} matches");
                        continue;
                    }
                    foreach (var file in files)
                    {
                        OnlyReads &= !Directory.Exists(file);
                        owner.Search(_found, file, _shown, hidden, links, _ => false);
                    }
                }
            }
        }
    }
}
