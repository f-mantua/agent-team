using AgentTeam.Storage.Sqlite.Repositories;
using static AgentTeam.Storage.Sqlite.Tests.RawSql;

namespace AgentTeam.Storage.Sqlite.Tests;

/// <summary>
/// 012: "is this the question of a permission request?" is asked for every candidate question, every 10 seconds, inside a
/// write. Without its index each answer reads the JSON of every permission request of the project.
/// </summary>
public sealed class LeadQuestionIndexTests : IDisposable
{
    private readonly TempDataDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Theory]
    [InlineData(SqliteQuestionRepository.ExpiredToAnnounce)]
    [InlineData("SELECT m.id " + SqliteQuestionRepository.OpenBetweenAgents)]
    [InlineData(SqlitePermissionRepository.ByLeadQuestion)]
    public async Task Permission_requests_are_found_through_the_index(string sql)
    {
        await using (new SqliteTeamStore(_dir.Path))
        {
        }
        using var c = OpenRaw(_dir);

        var plan = QueryPlan(c, sql, "$p", "$now", "$since", "$human", "$prefix", "$suffix", "$closed", "$question");

        var steps = string.Join("\n", plan);
        Assert.True(steps.Contains("INDEX ix_permissions_lead_question (project_id=? AND <expr>=?)", StringComparison.Ordinal), steps);
    }
}
