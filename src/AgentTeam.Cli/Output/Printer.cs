using System.Text.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Output;

/// <summary>Output della CLI: testo per umani (default) oppure JSON (--json) per agenti e script.</summary>
public sealed class Printer(CliEnvironment env, bool json)
{
    public bool IsJson { get; } = json;

    public void Line(string text = "") => env.Out.WriteLine(text);

    /// <summary>Stampa <paramref name="value"/> come JSON con --json, altrimenti esegue <paramref name="human"/>.</summary>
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

    /// <summary>Errore: `error[code]: message` su stderr, oppure il JSON dell'errore su stdout. Restituisce l'exit code.</summary>
    public int Error(CliException error)
    {
        if (IsJson)
        {
            env.Out.WriteLine(JsonSerializer.Serialize(error.ToDto(), TeamJson.Options));
        }
        else
        {
            env.Error.WriteLine($"error[{error.Code}]: {error.Message}");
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

    /// <summary>Formato di contracts/cli.md: intestazione, corpo, eventuali refs.</summary>
    public static string Format(MessageDto m)
    {
        var text = new System.Text.StringBuilder();
        text.Append($"[{m.Id}] {Lower(m.Type)}  {m.From} → {string.Join(", ", m.To)}  thread={m.Thread}  priority={Lower(m.Priority)}");
        if (m.ReplyTo is not null)
        {
            text.Append($"  reply-to={m.ReplyTo}");
        }
        text.Append('\n').Append(m.Body.TrimEnd('\n')).Append('\n');
        if (m.Refs.Count > 0)
        {
            text.Append("  refs: ").Append(string.Join(" · ", m.Refs.Select(FormatRef))).Append('\n');
        }
        return text.ToString();
    }

    public static string FormatRef(RefDto r) => $"{Lower(r.Kind)}:{r.Value}" + (r.Pushed == true ? " (pushed)" : "");

    public static string Lower<T>(T value) where T : struct, Enum => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());
}
