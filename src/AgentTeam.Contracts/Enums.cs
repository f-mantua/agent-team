namespace AgentTeam.Contracts;

/// <summary>Versione del protocollo trasportata in ogni messaggio (docs/protocol/v1.md §9).</summary>
public static class Protocol
{
    public const string Version = "1.0";
}

public enum MessageType { Task, Status, Handoff, Bug, Question, Answer, Contract, Directive, Ack, Info }

public enum Priority { Low, Normal, High, Urgent }

public enum CliKind { Copilot, Claude, Codex, Human, Other }

public enum AgentStatus { Idle, Busy, Waiting, Offline }

/// <summary>Stato di un task della board (data-model.md Task.status).</summary>
public enum TaskState { Todo, Doing, Review, Done, Blocked }

public enum RefKind { File, Branch, Commit, Pr, Url, Task, Contract }

public enum BoardProvider { Local, Github }

/// <summary>Ruoli predefiniti. Sono ammessi anche ruoli custom (docs/protocol/v1.md §2).</summary>
public static class Roles
{
    public const string Lead = "lead";
    public const string Dev = "dev";
    public const string Tester = "tester";
    public const string Reviewer = "reviewer";
    public const string Human = "human";
}
