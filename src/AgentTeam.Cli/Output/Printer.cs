using System.Text.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Output;

/// <summary>CLI output: human-readable text (default) or JSON (--json) for agents and scripts.</summary>
public sealed class Printer(CliEnvironment env, bool json)
{
    public bool IsJson { get; } = json;

    public void Line(string text = "") => env.Out.WriteLine(text);

    /// <summary>Prints <paramref name="value"/> as JSON with --json, otherwise runs <paramref name="human"/>.</summary>
    public void Result<T>(T value, Action human)
    {
        if (IsJson)
        {
            env.Out.WriteLine(JsonSerializer.Serialize(value, TeamJson.Options));
        }
        else
        {
            human();
        }
    }

    /// <summary>Error: `error[code]: message` on stderr, or the error's JSON on stdout. Returns the exit code.</summary>
    public int Error(CliException error)
    {
        if (IsJson)
        {
            env.Out.WriteLine(SecretRedaction.Clean(JsonSerializer.Serialize(error.ToDto(), TeamJson.Options)));
        }
        else
        {
            env.Error.WriteLine(SecretRedaction.Clean($"error[{error.Code}]: {error.Message}"));
        }
        return error.ExitCode;
    }

    public void Messages(IReadOnlyList<MessageDto> messages, string emptyText)
    {
        Result(messages, () =>
        {
            if (messages.Count == 0)
            {
                Line(emptyText);
                return;
            }
            foreach (var message in messages)
            {
                env.Out.Write(Format(message));
            }
        });
    }

    /// <summary>
    /// Format from contracts/cli.md: header, body, any refs. Every body line is indented by 4 spaces (PR #15 review 7),
    /// so only the header starts a line with `[id]` and no body line looks like a header or like the refs line (2).
    /// </summary>
    public static string Format(MessageDto m)
    {
        var text = new System.Text.StringBuilder();
        text.Append($"[{m.Id}] {Lower(m.Type)}  {m.From} → {string.Join(", ", m.To)}  thread={m.Thread}  priority={Lower(m.Priority)}");
        if (m.ReplyTo is not null)
        {
            text.Append($"  reply-to={m.ReplyTo}");
        }
        text.Append('\n').Append(Indented(m.Body)).Append('\n');
        if (m.Refs.Count > 0)
        {
            text.Append("  refs: ").Append(string.Join(" · ", m.Refs.Select(FormatRef))).Append('\n');
        }
        return text.ToString();
    }

    public const string BodyIndent = "    ";

    /// <summary>
    /// Each line of <paramref name="text"/> after <paramref name="skip"/> lines, prefixed by <see cref="BodyIndent"/> (T-16);
    /// an empty line stays empty, with no trailing spaces (T-18).
    /// </summary>
    public static string Indented(string text, int skip = 0) =>
        string.Join("\n", text.TrimEnd('\n').Split('\n').Select((line, i) => i < skip || line.Length == 0 ? line : BodyIndent + line));

    /// <summary>
    /// A single-line field (task title, status reason, contract summary, reservation pattern and reason, ref value) on
    /// one line: data stored before 0.4 may still hold line breaks (T-22). Same rule as the runner's log text (<see cref="Cli.Runner.AdapterText.Flatten"/>).
    /// </summary>
    public static string OneLine(string text) => Cli.Runner.AdapterText.Flatten(text);

    public static string FormatRef(RefDto r) => $"{Lower(r.Kind)}:{OneLine(r.Value)}" + (r.Pushed == true ? " (pushed)" : "");

    public static string Lower<T>(T value) where T : struct, Enum => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());
}
