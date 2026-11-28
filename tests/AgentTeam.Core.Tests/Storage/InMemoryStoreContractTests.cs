using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Testing;

using AgentTeam.Core.Tests.RepositoryContracts;

namespace AgentTeam.Core.Tests.Storage;

public sealed class InMemoryStoreContractTests : StoreContractTests
{
    protected override ITeamStore CreateStore() => new InMemoryTeamStore();
}
