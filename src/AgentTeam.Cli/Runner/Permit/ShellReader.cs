using System.Text;

namespace AgentTeam.Cli.Runner.Permit;

/// <summary>One word of a command, quotes and backslashes already applied. <c>Glob</c>: it has an unquoted wildcard.</summary>
public sealed record ShellWord(string Text, bool Glob = false, bool Tilde = false);

/// <summary>A redirection to or from a file (`2&gt;&amp;1` and the like name no file and are left out).</summary>
public sealed record ShellRedirect(string Operator, ShellWord Target)
{
    public bool Writes => Operator != "<";
}

/// <summary>A command without operators. <c>Before</c>: the operator that joins it to the previous one, "" for the first.</summary>
public sealed record ShellCommand(
    string Before, IReadOnlyList<KeyValuePair<string, string>> Assignments, IReadOnlyList<ShellWord> Words, IReadOnlyList<ShellRedirect> Redirects);

/// <summary>
/// Splits a Bash command line into its commands (010, contracts/delegation.md §2). It understands plain commands joined by
/// operators; for anything that is only known while the command runs (substitutions, variables, blocks, here-documents) it
/// says why it cannot read it. It never guesses.
/// </summary>
public sealed class ShellReader
{
    static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "if", "then", "else", "elif", "fi", "for", "while", "until", "do", "done", "case", "esac", "select", "function", "{", "}", "!", "[[", "coproc",
    };

    sealed class Unreadable(string problem) : Exception(problem);

    readonly string _text;
    readonly List<ShellCommand> _commands = [];
    readonly StringBuilder _word = new();
    int _at;
    bool _inWord, _quoted, _glob, _tilde;
    List<KeyValuePair<string, string>> _assignments = [];
    List<ShellWord> _words = [];
    List<ShellRedirect> _redirects = [];
    string _before = "";
    string? _redirect;

    ShellReader(string text) => _text = text;

    /// <summary>The commands of <paramref name="text"/>, or null and the <paramref name="problem"/>.</summary>
    public static IReadOnlyList<ShellCommand>? Read(string text, out string problem)
    {
        try
        {
            problem = "";
            var reader = new ShellReader(text);
            reader.Run();
            return reader._commands;
        }
        catch (Unreadable ex)
        {
            problem = ex.Message;
            return null;
        }
    }

    char Peek(int ahead = 1) => _at + ahead < _text.Length ? _text[_at + ahead] : '\0';

    void Run()
    {
        foreach (var c in _text)
        {
            if (char.IsControl(c) && c is not ('\n' or '\t'))
            {
                throw new Unreadable("control characters");
            }
        }
        for (; _at < _text.Length; _at++)
        {
            var c = _text[_at];
            switch (c)
            {
                case ' ' or '\t':
                    EndWord();
                    break;
                case '\n':
                    EndWord();
                    if (_words.Count + _assignments.Count + _redirects.Count > 0 || _redirect is not null)
                    {
                        EndCommand("\n");
                    }
                    break;
                case '#' when !_inWord:
                    while (_at + 1 < _text.Length && Peek() != '\n')
                    {
                        _at++;
                    }
                    break;
                case ';':
                    if (Peek() is ';' or '&')
                    {
                        throw new Unreadable("a case block");
                    }
                    EndWord();
                    EndCommand(";");
                    break;
                case '|':
                    EndWord();
                    if (Peek() == '|')
                    {
                        _at++;
                        EndCommand("||");
                    }
                    else
                    {
                        if (Peek() == '&')
                        {
                            _at++;
                        }
                        EndCommand("|");
                    }
                    break;
                case '&':
                    EndWord();
                    if (Peek() == '>')
                    {
                        _at++;
                        if (Peek() == '>')
                        {
                            _at++;
                        }
                        StartRedirect("&>");
                    }
                    else if (Peek() == '&')
                    {
                        _at++;
                        EndCommand("&&");
                    }
                    else
                    {
                        EndCommand("&");
                    }
                    break;
                case '<' or '>':
                    Redirect(c);
                    break;
                case '(' or ')':
                    throw new Unreadable("a subshell or a function");
                case '`':
                    throw new Unreadable("command substitution");
                case '\\':
                    if (_at + 1 >= _text.Length)
                    {
                        throw new Unreadable("it ends in the middle of a word");
                    }
                    if (Peek() == '\n')
                    {
                        Continuation();
                        break;
                    }
                    _at++;
                    _quoted = true;
                    Append(_text[_at]);
                    break;
                case '\'':
                    var close = _text.IndexOf('\'', _at + 1);
                    if (close < 0)
                    {
                        throw new Unreadable("a quote that is never closed");
                    }
                    _inWord = _quoted = true;
                    _word.Append(_text, _at + 1, close - _at - 1);
                    _at = close;
                    break;
                case '"':
                    DoubleQuoted();
                    break;
                case '$':
                    Dollar(inQuotes: false);
                    break;
                case '{':
                    RejectBraces();
                    Append(c);
                    break;
                case '[' when _inWord || !(Peek() is '\0' or ' ' or '\t' or '\n' or ';'):
                    RejectSets();
                    _glob = true;
                    Append(c);
                    break;
                case '~' when !_inWord:
                    _tilde = true;
                    Append(c);
                    break;
                default:
                    _glob |= c is '*' or '?' or '[';
                    Append(c);
                    break;
            }
        }
        EndWord();
        if (_words.Count + _assignments.Count + _redirects.Count > 0 || _redirect is not null)
        {
            EndCommand("");
        }
        else if (_before is "&&" or "||" or "|" || _commands.Count == 0)
        {
            throw new Unreadable(_commands.Count == 0 ? "there is no command" : "a command is missing after an operator");
        }
    }

    const string JoinedLines = "a line joined to the next one inside a word, a quote or an operator";

    /// <summary>
    /// Bash removes a backslash-newline before it reads the line, so `$` and `(…)` on its two sides are a substitution, and
    /// `&gt;` and `&amp;` one operator (T-79). Everything here that looks at the next character would miss that: it is read only
    /// after a blank between two words, where there is nothing to join.
    /// </summary>
    void Continuation()
    {
        if (_inWord || _at == 0 || _text[_at - 1] is not (' ' or '\t' or '\n'))
        {
            throw new Unreadable(JoinedLines);
        }
        _at++;
    }

    void Append(char c)
    {
        _inWord = true;
        _word.Append(c);
    }

    void DoubleQuoted()
    {
        _inWord = _quoted = true;
        for (_at++; _at < _text.Length; _at++)
        {
            var c = _text[_at];
            switch (c)
            {
                case '"':
                    return;
                case '`':
                    throw new Unreadable("command substitution");
                case '$':
                    Dollar(inQuotes: true);
                    break;
                case '\\' when Peek() is '\n':
                    throw new Unreadable(JoinedLines);
                case '\\' when Peek() is '$' or '`' or '"' or '\\':
                    _word.Append(_text[++_at]);
                    break;
                default:
                    _word.Append(c);
                    break;
            }
        }
        throw new Unreadable("a quote that is never closed");
    }

    /// <summary>Only `$?` (a number) and a `$` that starts nothing are read as they are.</summary>
    void Dollar(bool inQuotes)
    {
        var next = Peek();
        if (next == '(')
        {
            throw new Unreadable("command substitution");
        }
        if (next == '?')
        {
            _at++;
            Append('0');
            return;
        }
        // Outside quotes `$'…'` and `$"…"` are strings with their own escapes.
        if (char.IsAsciiLetterOrDigit(next) || "_{*@#$!-[".Contains(next) || (!inQuotes && next is '\'' or '"'))
        {
            throw new Unreadable("a variable");
        }
        Append('$');
    }

    /// <summary>
    /// `{a,b}` and `{1..3}` become several words when the command runs. Only `{}` and one plain word, as in `HEAD@{1}`, are
    /// surely no expansion.
    /// </summary>
    void RejectBraces()
    {
        var end = _at + 1;
        while (end < _text.Length && char.IsAsciiLetterOrDigit(_text[end]))
        {
            end++;
        }
        if (end >= _text.Length || _text[end] != '}')
        {
            throw new Unreadable("a brace expansion");
        }
    }

    /// <summary>`[a-z]` is read; a class (`[[:alpha:]]`), a `]` inside the set or a quote is not.</summary>
    void RejectSets()
    {
        var end = _at + (Peek() is '!' or '^' ? 2 : 1);
        var start = end;
        while (end < _text.Length && (char.IsAsciiLetterOrDigit(_text[end]) || _text[end] is '_' or '.' or '-'))
        {
            end++;
        }
        if (end == start || end >= _text.Length || _text[end] != ']')
        {
            throw new Unreadable("a wildcard set");
        }
    }

    void Redirect(char c)
    {
        if (_inWord && !_quoted && _word.ToString().All(char.IsAsciiDigit))
        {
            // `2>`: the number is the stream, not an argument.
            _word.Clear();
            _inWord = false;
        }
        if (_word is { Length: > 2 } && _word[0] == '{' && _word[^1] == '}')
        {
            // `{PATH}>x`: Bash opens the file and puts the number of the stream in PATH.
            throw new Unreadable("a variable set by a redirection");
        }
        EndWord();
        var next = Peek();
        if (c == '<' && next == '<')
        {
            throw new Unreadable("text passed inline (<<)");
        }
        if (next == '&')
        {
            _at++;
            var end = _at + 1;
            while (end < _text.Length && (char.IsAsciiDigit(_text[end]) || _text[end] == '-'))
            {
                end++;
            }
            if (end > _at + 1 && (end == _text.Length || char.IsWhiteSpace(_text[end]) || _text[end] is ';' or '&' or '|' or '<' or '>'))
            {
                _at = end - 1;
                return;
            }
            StartRedirect(c == '<' ? "<" : "&>");
            return;
        }
        if (next is '>' or '|' && c == '>' || (c == '<' && next == '>'))
        {
            _at++;
            StartRedirect(">");
            return;
        }
        StartRedirect(c.ToString());
    }

    void StartRedirect(string op)
    {
        if (_redirect is not null)
        {
            throw new Unreadable("a redirection without a file");
        }
        _redirect = op;
    }

    void EndWord()
    {
        if (!_inWord)
        {
            return;
        }
        var text = _word.ToString();
        var word = new ShellWord(text, _glob && (text.AsSpan().IndexOfAny('*', '?') >= 0 || text.IndexOf(']', text.IndexOf('[') + 1) > 0), _tilde);
        var plain = !_quoted;
        _word.Clear();
        _inWord = _quoted = _glob = _tilde = false;
        if (_redirect is { } op)
        {
            _redirects.Add(new ShellRedirect(op, word));
            _redirect = null;
            return;
        }
        if (_words.Count == 0)
        {
            if (Assignment(text) is { } assignment)
            {
                _assignments.Add(assignment);
                return;
            }
            if (plain && Keywords.Contains(text))
            {
                throw new Unreadable($"a block ({text})");
            }
        }
        _words.Add(word);
    }

    /// <summary>`NAME=value` or `NAME+=value`.</summary>
    public static KeyValuePair<string, string>? Assignment(string text)
    {
        var equals = text.IndexOf('=');
        var name = equals > 0 ? text[..equals].TrimEnd('+') : "";
        return name.Length > 0 && !char.IsAsciiDigit(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
            ? KeyValuePair.Create(name, text[(equals + 1)..])
            : null;
    }

    void EndCommand(string next)
    {
        if (_redirect is not null)
        {
            throw new Unreadable("a redirection without a file");
        }
        if (_words.Count + _assignments.Count + _redirects.Count == 0)
        {
            throw new Unreadable("a command is missing before an operator");
        }
        _commands.Add(new ShellCommand(_before, _assignments, _words, _redirects));
        (_assignments, _words, _redirects) = ([], [], []);
        _before = next;
    }
}
