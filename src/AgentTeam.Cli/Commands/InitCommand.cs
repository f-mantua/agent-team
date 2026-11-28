using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Output;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>
/// `team init` (contracts/cli.md): crea il progetto sul server e scrive `.team/config.json`,
/// `.mcp.json` (merge della voce agent-team), `TEAM.md`; salva il token di human.
/// </summary>
public static partial class InitCommand
{
    public const string McpServerName = "agent-team";
    public const string McpFileName = ".mcp.json";
    public const string TeamFileName = "TEAM.md";

    public static Command Build(CommandFactory f)
    {
        var name = new Option<string?>("--name") { Description = "Nome del progetto (default: nome della cartella)" };
        var board = new Option<string>("--board") { Description = "Board dei task: local o github (default local)", DefaultValueFactory = _ => "local" };
        var command = f.Create("init", "Inizializza il progetto nella cartella corrente", async (ctx, ct) =>
        {
            var root = ctx.Env.CurrentDirectory;
            if (File.Exists(ProjectConfig.PathIn(root)))
            {
                var existing = ProjectConfig.Find(root)!.Value.Config;
                ctx.Printer.Result(existing, () => ctx.Printer.Line(
                    $"Progetto già inizializzato in {root} ({existing.Name}, id {existing.ProjectId}): niente da fare. " +
                    "Per ricominciare elimina .team/config.json."));
                return 0;
            }

            var provider = Parsing.Enum<BoardProvider>(ctx.Parse.GetValue(board)!, "--board");
            var projectName = ctx.Parse.GetValue(name) ?? NormalizeName(Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar)));
            using var api = ctx.Anonymous();
            InitProjectResponse res;
            try
            {
                res = await api.InitProjectAsync(new InitProjectRequest
                {
                    Name = projectName,
                    RootPath = root,
                    Board = new BoardConfigDto { Provider = provider },
                }, ct);
            }
            catch (CliException ex) when (ex.Code == ErrorCodes.ProjectNameConflict
                && ex.Details?["suggestion"]?.GetValue<string>() is { } suggestion)
            {
                throw new CliException(ex.Code, $"{ex.Message} Suggerimento: `team init --name {suggestion}`.", ex.Details);
            }

            var project = res.Project;
            var config = new ProjectConfig { ProjectId = project.Id, Name = project.Name, Server = api.ServerUrl, Board = new BoardConfigDto { Provider = project.Board.Provider } };
            config.Save(root);
            ctx.Credentials.Save(project.Id, Identity.Human, res.HumanToken);
            MergeMcpJson(Path.Combine(root, McpFileName), $"{api.ServerUrl}{Routes.Fill(Routes.Mcp, ("projectId", project.Id))}");
            var teamMd = Path.Combine(root, TeamFileName);
            var wroteTeamMd = !File.Exists(teamMd);
            if (wroteTeamMd)
            {
                File.WriteAllText(teamMd, RenderTemplate(config));
            }

            ctx.Printer.Result(project, () =>
            {
                ctx.Printer.Line($"Progetto {project.Name} creato (id {project.Id}, board {Printer.Lower(project.Board.Provider)}).");
                ctx.Printer.Line($"  scritti: .team/config.json, {McpFileName} (voce {McpServerName})" + (wroteTeamMd ? $", {TeamFileName}" : $"; {TeamFileName} esistente lasciato invariato"));
                ctx.Printer.Line($"  token di human salvato in {ctx.Credentials.FilePath}");
                ctx.Printer.Line("Prossimi passi: fai leggere TEAM.md agli agenti; ognuno esegue `team join <nome> --role <ruolo> --cli <cli>`.");
            });
            return 0;
        });
        command.Add(name);
        command.Add(board);
        return command;
    }

    /// <summary>Nome della cartella → nome di progetto valido (minuscole, cifre, '-').</summary>
    public static string NormalizeName(string folder)
    {
        var name = NonNameChars().Replace(folder.ToLowerInvariant(), "-").Trim('-');
        if (name.Length > 63)
        {
            name = name[..63].TrimEnd('-');
        }
        return name.Length >= 2 ? name : "project";
    }

    /// <summary>Aggiunge o aggiorna solo mcpServers.agent-team, conservando tutto il resto.</summary>
    public static void MergeMcpJson(string path, string url)
    {
        JsonObject root;
        if (File.Exists(path))
        {
            try
            {
                root = JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                    ?? throw new JsonException("non è un oggetto JSON");
            }
            catch (JsonException ex)
            {
                throw new CliException(ErrorCodes.ValidationError, $"{path} non è JSON valido ({ex.Message}): correggilo e rilancia `team init`.");
            }
        }
        else
        {
            root = [];
        }
        if (root["mcpServers"] is not JsonObject servers)
        {
            root["mcpServers"] = servers = [];
        }
        servers[McpServerName] = new JsonObject { ["type"] = "http", ["url"] = url };
        File.WriteAllText(path, root.ToJsonString(JsonFiles.Options) + "\n");
    }

    public static string RenderTemplate(ProjectConfig config)
    {
        var assembly = typeof(InitCommand).Assembly;
        var resource = assembly.GetManifestResourceNames().Single(n => n.EndsWith("Templates.TEAM.md", StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd()
            .Replace("{{PROJECT_NAME}}", config.Name, StringComparison.Ordinal)
            .Replace("{{PROJECT_ID}}", config.ProjectId, StringComparison.Ordinal)
            .Replace("{{SERVER}}", config.Server, StringComparison.Ordinal)
            .Replace("{{BOARD}}", Printer.Lower(config.Board.Provider), StringComparison.Ordinal);
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonNameChars();
}
