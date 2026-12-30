using AgentTeam.Cli.Runner;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>The lines with which the CLIs name their session and end a turn, and how the runner asked for the session.</summary>
internal static class SessionOutput
{
    public static string ClaudeInit(string session) => $$"""{"type":"system","subtype":"init","session_id":"{{session}}"}""";

    public static string ClaudeResult(string session) =>
        $$"""{"type":"result","subtype":"success","is_error":false,"result":"done","session_id":"{{session}}","total_cost_usd":0.01}""";

    public static string CodexStarted(string thread) => $$"""{"type":"thread.started","thread_id":"{{thread}}"}""";

    public static string CodexCompleted() =>
        """{"type":"turn.completed","usage":{"input_tokens":10,"cached_input_tokens":5,"output_tokens":2,"reasoning_output_tokens":0}}""";

    /// <summary>The session id the runner gave to Claude, to create or to resume.</summary>
    public static string SessionOf(CliInvocation invocation)
    {
        var args = invocation.Arguments.ToList();
        var i = args.IndexOf("--session-id");
        return args[(i >= 0 ? i : args.IndexOf("--resume")) + 1];
    }

    /// <summary>The turn continues an existing session: `claude --resume`, `codex exec resume`.</summary>
    public static bool Resumes(CliInvocation invocation) =>
        invocation.Arguments.Contains("--resume") || invocation.Arguments.Take(2).SequenceEqual(["exec", "resume"]);
}
