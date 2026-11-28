using System.Text.Json.Nodes;
using AgentTeam.Contracts;

namespace AgentTeam.Cli;

/// <summary>Errore della CLI con codice stabile (contracts/errors.md); l'exit code viene da <see cref="ErrorCatalog"/>.</summary>
public sealed class CliException(string code, string message, JsonObject? details = null) : Exception(message)
{
    public string Code { get; } = code;
    public JsonObject? Details { get; } = details;

    public int ExitCode => ErrorCatalog.ExitCode(Code);

    public TeamErrorDto ToDto() => new() { Code = Code, Message = Message, Details = Details };
}
