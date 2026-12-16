using AgentTeam.Core.Abstractions;
using AgentTeam.TestSupport;

using AgentTeam.Core.Tests.RepositoryContracts;

namespace AgentTeam.Core.Tests.Storage;

public sealed class InMemoryStoreContractTests : StoreContractTests
{
    protected override ITeamStore CreateStore() => new InMemoryTeamStore();
}
