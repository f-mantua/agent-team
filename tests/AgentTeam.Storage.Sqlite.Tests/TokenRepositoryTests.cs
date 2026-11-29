using AgentTeam.Contracts;
using AgentTeam.Core.Domain;
using Microsoft.Data.Sqlite;

namespace AgentTeam.Storage.Sqlite.Tests;

/// <summary>agent_tokens.kind on SQLite (migration 0003, data-model.md AgentToken).</summary>
public sealed class TokenRepositoryTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);
    private const string P = "01JDQ000000000000000000001";
    private readonly TempDataDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Token_kind_is_stored_and_survives_a_restart()
    {
        await using (var store = new SqliteTeamStore(_dir.Path))
        {
            await store.WriteAsync(async s =>
            {
                await s.Projects.InsertAsync(new Project(P, "shop", null, BoardProvider.Local, new Dictionary<string, string>(), T0));
                await s.Teams.InsertAsync(new Team(P, "default", null, T0));
                await s.Agents.InsertAsync(new Agent(P, "human", "default", Roles.Human, CliKind.Human, "tok-session",
                    AgentStatus.Idle, T0, T0, null));
                await s.Agents.AddTokenAsync(P, "human", "tok-board", T0, TokenKind.Board);
                return 0;
            });
        }

        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _dir.DatabasePath, Pooling = false }.ToString()))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT token_hash || '=' || kind FROM agent_tokens ORDER BY token_hash";
            using var r = cmd.ExecuteReader();
            var rows = new List<string>();
            while (r.Read())
            {
                rows.Add(r.GetString(0));
            }
            Assert.Equal(["tok-board=board", "tok-session=session"], rows);
        }

        await using var reopened = new SqliteTeamStore(_dir.Path);
        var board = (await reopened.ReadAsync(s => s.Agents.FindByTokenHashAsync(P, "tok-board")))!;
        Assert.Equal("human", board.Agent.Name);
        Assert.Equal(AgentTeam.Core.Domain.TokenKind.Board, board.Kind);
    }
}
