using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Output;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>
/// `team init` (contracts/cli.md): creates the project on the server and writes `.team/config.json`,
/// `.mcp.json` (merging the agent-team entry), `TEAM.md`; saves human's token.
/// </summary>
public static partial class InitCommand
{
    public const string McpServerName = "agent-team";
    public const string McpFileName = ".mcp.json";
    public const string TeamFileName = "TEAM.md";

    public static Command Build(CommandFactory f)
    {
        var name = new Option<string?>("--name") { Description = "Project name (default: the folder name)" };
        var board = new Option<string>("--board") { Description = "Task board: local or github (default local)", DefaultValueFactory = _ => "local" };
        var command = f.Create("init", "Initialize the project in the current folder", async (ctx, ct) =>
        {
            ctx.RefuseInsideAgentSession("init", "only the human creates projects");
            var root = ctx.Env.CurrentDirectory;
            if (File.Exists(ProjectConfig.PathIn(root)))
            {
                var existing = ProjectConfig.Find(root)!.Value.Config;
                ctx.RememberProject(existing, root);
                ctx.Printer.Result(existing, () => ctx.Printer.Line(
                    $"Project already initialized in {root} ({existing.Name}, id {existing.ProjectId}): nothing to do. " +
                    "To start over, delete .team/config.json."));
                return 0;
            }

            var provider = Parsing.Enum<BoardProvider>(ctx.Parse.GetValue(board)!, "--board");
            var projectName = ctx.Parse.GetValue(name) ?? NormalizeName(Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar)));
            using var api = ctx.Administrator();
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
                throw new CliException(ex.Code, $"{ex.Message} Suggestion: `team init --name {suggestion}`.", ex.Details);
            }

            var project = res.Project;
            var config = new ProjectConfig { ProjectId = project.Id, Name = project.Name, Server = api.ServerUrl, Board = new BoardConfigDto { Provider = project.Board.Provider } };
            config.Save(root);
            ctx.Credentials.Save(project.Id, Identity.Human, res.HumanToken, api.ServerUrl);
            ctx.RememberProject(config, root);
            MergeMcpJson(Path.Combine(root, McpFileName), $"{api.ServerUrl}{Routes.Fill(Routes.Mcp, ("projectId", project.Id))}");
            var teamMd = Path.Combine(root, TeamFileName);
            var wroteTeamMd = !File.Exists(teamMd);
            if (wroteTeamMd)
            {
                File.WriteAllText(teamMd, RenderTemplate(config));
            }

            ctx.Printer.Result(project, () =>
            {
                ctx.Printer.Line($"Project {project.Name} created (id {project.Id}, board {Printer.Lower(project.Board.Provider)}).");
                ctx.Printer.Line($"  written: .team/config.json, {McpFileName} ({McpServerName} entry)" + (wroteTeamMd ? $", {TeamFileName}" : $"; {TeamFileName} already exists, left unchanged"));
                ctx.Printer.Line($"  human's token saved to {ctx.Credentials.FilePath}");
                ctx.Printer.Line("For manual enrollment use `team invite <name> --role <role>` and deliver the invitation privately.");
            });
            return 0;
        });
        command.Add(name);
        command.Add(board);
        return command;
    }

    /// <summary>Folder name → valid project name (lowercase letters, digits, '-').</summary>
    public static string NormalizeName(string folder)
    {
        var name = NonNameChars().Replace(folder.ToLowerInvariant(), "-").Trim('-');
        if (name.Length > 63)
        {
            name = name[..63].TrimEnd('-');
        }
        return name.Length >= 2 ? name : "project";
    }

    /// <summary>Adds or updates only mcpServers.agent-team, keeping everything else.</summary>
    public static void MergeMcpJson(string path, string url)
    {
        JsonObject root;
        if (File.Exists(path))
        {
            try
            {
                root = JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                    ?? throw new JsonException("not a JSON object");
            }
            catch (JsonException ex)
            {
                throw new CliException(ErrorCodes.ValidationError, $"{path} is not valid JSON ({ex.Message}): fix it and run `team init` again.");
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
        if (servers[McpServerName] is not JsonObject entry)
            servers[McpServerName] = entry = [];
        entry["type"] = "http";
        entry["url"] = url;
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
