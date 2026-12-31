using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests.RepositoryContracts;

/// <summary>What the store contract suites share: the store under test, two projects and a message.</summary>
public abstract class StoreContractBase
{
    protected static readonly DateTimeOffset T0 = new(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);
    private int _seq;

    protected abstract ITeamStore CreateStore();

    protected string Id() => $"01JDQ{Interlocked.Increment(ref _seq):D21}";

    protected Project NewProject(string name) =>
        new(Id(), name, "/tmp/" + name, BoardProvider.Local, new Dictionary<string, string>(), T0);

    protected Message NewMessage(string projectId, string from, string[] recipients, string thread = "t", string? key = null, string? replyTo = null) =>
        new(Id(), projectId, from, recipients, recipients, MessageType.Info, thread, replyTo, Priority.Normal, "body",
            [new MessageRef(RefKind.Branch, "feat/x", true, null)], key, T0);

    protected async Task<(ITeamStore Store, Project A, Project B)> TwoProjectsAsync()
    {
        var store = CreateStore();
        var a = NewProject("alpha");
        var b = NewProject("beta");
        await store.WriteAsync(async s =>
        {
            await s.Projects.InsertAsync(a);
            await s.Projects.InsertAsync(b);
            foreach (var p in new[] { a, b })
            {
                await s.Teams.InsertAsync(new Team(p.Id, "default", null, T0));
            }
            return 0;
        });
        return (store, a, b);
    }
}
