using AgentTeam.Contracts;

namespace AgentTeam.Cli.Runner;

/// <summary>The prompts of the runner's turns (specs/005 contracts/runner.md, "Prompts").</summary>
public static class Prompts
{
    public static string First(AgentSpec agent, IReadOnlyList<MessageDto> messages) => throw new NotImplementedException();

    public static string Later(AgentSpec agent, IReadOnlyList<MessageDto> messages) => throw new NotImplementedException();

    public static string Recovery(AgentSpec agent, IReadOnlyList<MessageDto> messages, bool createSession) => throw new NotImplementedException();

    public static string MessagesBlock(IReadOnlyList<MessageDto> messages) => throw new NotImplementedException();
}
