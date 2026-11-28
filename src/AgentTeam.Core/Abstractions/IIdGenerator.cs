namespace AgentTeam.Core.Abstractions;

/// <summary>Genera identificativi ULID (stringa di 26 caratteri) ordinabili nel tempo.</summary>
public interface IIdGenerator
{
    string NewId();
}
