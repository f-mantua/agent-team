namespace AgentTeam.Cli.Runner.Permit;

/// <summary>
/// The options of a command that are known to be harmless, so that its operands can be told from the values of options
/// (010, contracts/delegation.md §2). An option that is not listed makes the whole command unclear: the list says what is
/// safe, never what is dangerous.
/// </summary>
/// <param name="spec">
/// Names without dashes: `n` takes nothing, `n=` takes a value (joined or the next word), `n?` takes only a joined one,
/// `#` stands for a number (`-5`), and `-name` for a word with a single dash (`find -name`).
/// </param>
public sealed class ShellOptions(string spec)
{
    readonly Dictionary<string, char> _known = spec.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .ToDictionary(s => s.Length > 1 ? s.TrimEnd('=', '?') : s, s => s.Length > 1 && s[^1] is '=' or '?' ? s[^1] : ' ', StringComparer.Ordinal);

    /// <summary>What was given: options by name (a value only if they have one) and the other words.</summary>
    public sealed record Parsed(List<(string Name, ShellWord? Value)> Options, List<ShellWord> Operands)
    {
        public bool Has(params ReadOnlySpan<string> names)
        {
            foreach (var (name, _) in Options)
            {
                if (names.Contains(name))
                {
                    return true;
                }
            }
            return false;
        }

        public IEnumerable<ShellWord> Values(params string[] names) => Options.Where(o => names.Contains(o.Name)).Select(o => o.Value).OfType<ShellWord>();
    }

    /// <summary>
    /// Null when an option is not known. <paramref name="leading"/>: options end at the first operand, as for a command that
    /// runs another one.
    /// </summary>
    public Parsed? Parse(IReadOnlyList<ShellWord> args, bool leading = false)
    {
        var parsed = new Parsed([], []);
        for (var i = 0; i < args.Count; i++)
        {
            var text = args[i].Text;
            if (text == "--")
            {
                parsed.Operands.AddRange(args.Skip(i + 1));
                break;
            }
            if (text.Length < 2 || text[0] != '-')
            {
                if (leading)
                {
                    parsed.Operands.AddRange(args.Skip(i));
                    break;
                }
                parsed.Operands.Add(args[i]);
            }
            else if (!(text[1] == '-' ? Long(text[2..], args, ref i, parsed) : Short(text[1..], args, ref i, parsed)))
            {
                return null;
            }
        }
        return parsed;
    }

    bool Long(string text, IReadOnlyList<ShellWord> args, ref int i, Parsed parsed)
    {
        var equals = text.IndexOf('=');
        var name = equals < 0 ? text : text[..equals];
        if (name.Length < 2 || !_known.TryGetValue(name, out var kind) || (equals >= 0 && kind == ' '))
        {
            return false;
        }
        return Add(name, kind, equals < 0 ? null : text[(equals + 1)..], args, ref i, parsed);
    }

    bool Short(string letters, IReadOnlyList<ShellWord> args, ref int i, Parsed parsed)
    {
        if (letters.All(char.IsAsciiDigit) && _known.ContainsKey("#"))
        {
            return true;
        }
        // `-name x`, `-v:quiet`, `-run=x`: one word, not a group of letters.
        var end = letters.IndexOfAny([':', '=']);
        var word = "-" + (end < 0 ? letters : letters[..end]);
        if (_known.TryGetValue(word, out var whole) && (end < 0 || whole != ' '))
        {
            return Add(word, whole, end < 0 ? null : letters[(end + 1)..], args, ref i, parsed);
        }
        for (var j = 0; j < letters.Length; j++)
        {
            var name = letters[j].ToString();
            if (name == "#" || !_known.TryGetValue(name, out var kind))
            {
                return false;
            }
            if (kind != ' ')
            {
                return Add(name, kind, j + 1 < letters.Length ? letters[(j + 1)..] : null, args, ref i, parsed);
            }
            parsed.Options.Add((name, null));
        }
        return true;
    }

    static bool Add(string name, char kind, string? joined, IReadOnlyList<ShellWord> args, ref int i, Parsed parsed)
    {
        ShellWord? value = joined is null ? null : args[i] with { Text = joined, Tilde = false };
        if (value is null && kind == '=')
        {
            if (++i >= args.Count)
            {
                return false;
            }
            value = args[i];
        }
        parsed.Options.Add((name, value));
        return true;
    }
}
