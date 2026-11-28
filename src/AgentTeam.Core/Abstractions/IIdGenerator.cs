namespace AgentTeam.Core.Abstractions;

/// <summary>Generates time-sortable ULID identifiers (26-character strings).</summary>
public interface IIdGenerator
{
    string NewId();
}
