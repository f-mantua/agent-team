using AgentTeam.Cli.Runner;
using AgentTeam.Cli.Runner.Permit;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>`team permit --copilot-hook` around the decision: what it prints and when (PR #14 second review).</summary>
public class CopilotHookTests
{
    static string Recorded(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Runner", "Recorded", name));

    static readonly AgentSpec Agent = new() { Name = "be-dev", Role = "dev", Cli = "copilot", Workdir = "/work/shop" };

    [Fact]
    public async Task The_deny_is_printed_before_the_expired_notice_is_sent_and_the_session_closed_after_it()
    {
        var steps = new List<string>();
        var verdict = new PermitVerdict(false, "no answer from human in 15 minutes", "01Q")
        {
            AfterReply = () =>
            {
                steps.Add("notice");
                return Task.CompletedTask;
            },
        };
        var session = new PermitSession(Agent, (_, _) => Task.FromResult(verdict), new Disposed(() => steps.Add("closed")));

        await CopilotHook.RunAsync(Recorded("copilot-permission-request.json"), _ => Task.FromResult(session),
            line =>
            {
                steps.Add("print");
                return Task.CompletedTask;
            }, CancellationToken.None);

        Assert.Equal(["print", "notice", "closed"], steps);
    }

    sealed class Disposed(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }
}
