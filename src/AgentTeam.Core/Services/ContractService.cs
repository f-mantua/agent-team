using System.Text;
using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>Shared contracts with versions and subscribers (data-model.md Contract, FR-021/022).</summary>
public sealed class ContractService(ITeamStore store, TimeProvider time, MessagingService messaging, EventService events)
{
    public const int MaxContentBytes = 256 * 1024;

    public async Task<ContractVersionDto> PublishAsync(Agent caller, string name, PublishContractRequest request, CancellationToken ct = default)
    {
        var contractName = ValidateName(name);
        if (Encoding.UTF8.GetByteCount(request.Content ?? "") > MaxContentBytes)
        {
            throw TeamException.Of(ErrorCodes.MessageTooLarge, "The contract exceeds 256 KB.", ("field", "content"));
        }
        if (string.IsNullOrWhiteSpace(request.Content))
        {
            throw TeamException.Validation("The contract's content is empty.", ("field", "content"));
        }
        SingleLine.Check(request.Summary, "summary");
        var now = time.GetUtcNow();
        var (version, subscribers, recorded) = await store.WriteAsync(async s =>
        {
            var current = await s.Contracts.GetAsync(caller.ProjectId, contractName);
            var next = (current?.LatestVersion ?? 0) + 1;
            if (current is null)
            {
                await s.Contracts.InsertAsync(new Contract(caller.ProjectId, contractName, caller.Name, request.Description, 1, now));
            }
            else
            {
                await s.Contracts.UpdateAsync(current with { LatestVersion = next, Description = request.Description ?? current.Description });
            }
            var v = new ContractVersion(caller.ProjectId, contractName, next, request.Content!, request.Summary, caller.Name, now);
            await s.Contracts.InsertVersionAsync(v);
            var e = await events.RecordAsync(s, caller.ProjectId, caller.Name, EventKinds.ContractPublished, $"{contractName}@{next}",
                new { name = contractName, version = next, summary = request.Summary });
            return (v, await s.Contracts.ListSubscribersAsync(caller.ProjectId, contractName), e);
        }, ct);
        events.Publish([recorded]);

        var targets = subscribers.Where(x => x != caller.Name).ToList();
        if (targets.Count > 0 && version.Version > 1)
        {
            var summary = string.IsNullOrWhiteSpace(version.Summary) ? "" : $" · {version.Summary}";
            await messaging.SendAsync(caller, new SendMessageRequest
            {
                To = targets,
                Type = MessageType.Contract,
                Body = $"New version of contract {contractName}: v{version.Version - 1} → v{version.Version}{summary}",
                Thread = $"contract-{contractName}",
                Refs = [new RefDto { Kind = RefKind.Contract, Value = $"{contractName}@{version.Version}" }],
            }, ct);
        }
        return ToDto(version);
    }

    public async Task<ContractVersionDto> GetAsync(Agent caller, string name, int? version = null, CancellationToken ct = default)
    {
        var contractName = ValidateName(name);
        var found = await store.ReadAsync(async s =>
        {
            var c = await s.Contracts.GetAsync(caller.ProjectId, contractName);
            return c is null ? null : await s.Contracts.GetVersionAsync(caller.ProjectId, contractName, version ?? c.LatestVersion);
        }, ct);
        return found is null ? throw NotFound(contractName, version) : ToDto(found);
    }

    public async Task<IReadOnlyList<ContractDto>> ListAsync(Agent caller, CancellationToken ct = default)
    {
        return await store.ReadAsync(async s =>
        {
            var result = new List<ContractDto>();
            foreach (var c in await s.Contracts.ListAsync(caller.ProjectId))
            {
                result.Add(new ContractDto
                {
                    Name = c.Name,
                    Owner = c.Owner,
                    Description = c.Description,
                    LatestVersion = c.LatestVersion,
                    CreatedAt = c.CreatedAt,
                    Subscribers = await s.Contracts.ListSubscribersAsync(caller.ProjectId, c.Name),
                });
            }
            return (IReadOnlyList<ContractDto>)result;
        }, ct);
    }

    public Task SubscribeAsync(Agent caller, string name, CancellationToken ct = default) =>
        store.WriteAsync(async s =>
        {
            var contractName = ValidateName(name);
            _ = await s.Contracts.GetAsync(caller.ProjectId, contractName) ?? throw NotFound(contractName, null);
            await s.Contracts.SubscribeAsync(caller.ProjectId, contractName, caller.Name, time.GetUtcNow());
            return 0;
        }, ct);

    public Task UnsubscribeAsync(Agent caller, string name, CancellationToken ct = default) =>
        store.WriteAsync(async s =>
        {
            await s.Contracts.UnsubscribeAsync(caller.ProjectId, ValidateName(name), caller.Name);
            return 0;
        }, ct);

    private static string ValidateName(string name)
    {
        var n = (name ?? "").Trim();
        if (!Names.IsValidTeamSegment(n))
        {
            throw TeamException.Validation($"Invalid contract name: '{name}'. Use 2-63 lowercase letters, digits or '-'.", ("field", "name"));
        }
        return n;
    }

    private static ContractVersionDto ToDto(ContractVersion v) => new()
    {
        Name = v.Name,
        Version = v.Version,
        Content = v.Content,
        Summary = v.Summary,
        PublishedBy = v.PublishedBy,
        PublishedAt = v.PublishedAt,
    };

    private static TeamException NotFound(string name, int? version) => TeamException.NotFound(ErrorCodes.ContractNotFound,
        version is null ? $"Contract '{name}' does not exist." : $"Contract '{name}' has no version {version}.",
        ("name", name), ("version", version));
}
