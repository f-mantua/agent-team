using AgentTeam.Contracts;
using AgentTeam.Core.Testing;
using Microsoft.Extensions.Time.Testing;

namespace AgentTeam.Core.Tests;

/// <summary>Core completo su store in-memory e orologio finto, per i test dei servizi.</summary>
public sealed class CoreHarness
{
    public CoreHarness()
    {
        Time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero));
        Store = new InMemoryTeamStore();
        Core = new TeamCore(Store, Time);
    }

    public FakeTimeProvider Time { get; }
    public InMemoryTeamStore Store { get; }
    public TeamCore Core { get; }

    public async Task<InitProjectResponse> InitProjectAsync(string name = "shop") =>
        await Core.Projects.InitAsync(new InitProjectRequest { Name = name, RootPath = "/tmp/" + name });
}
