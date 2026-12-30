using AgentTeam.Contracts;
using static AgentTeam.Core.Tests.Services.PermissionScenario;

namespace AgentTeam.Core.Tests.Services;

/// <summary>
/// 010, data-model.md "States": every state of a permission request with everything that can happen to it. These tests record
/// what the service does today, so that its transition policy can move elsewhere without a change of behaviour.
/// </summary>
public class PermissionTransitionTests
{
    /// <summary>
    /// One row: the state before, what has happened meanwhile, then the state after each trigger, in the order of the header.
    /// "human!invalid_transition": the caller gets that error, and the request is then in state human.
    /// </summary>
    private const string Table = """
        state   | meanwhile  | Poll | Sweep | HumanReads | LeadApproves | LeadDenies | LeadEscalates | HumanApproves | HumanDenies | HumanBlocks | Cancel
        Lead    | Nothing    | lead | lead | lead | undo | denied | human | allowed | denied | lead!invalid_transition | denied
        Lead    | Deadline   | human | human | human | human!invalid_transition | human!invalid_transition | human!invalid_transition | allowed | denied | human!invalid_transition | denied
        Lead    | LeadsGone  | human | human | human | human!invalid_transition | human!invalid_transition | human!invalid_transition | allowed | denied | human!invalid_transition | denied
        Lead    | AgentGone  | lead | denied | denied | denied!already_answered | denied!already_answered | denied!already_answered | denied!already_answered | denied!already_answered | denied!already_answered | denied
        Lead    | Restart    | denied | denied | denied | denied!already_answered | denied!already_answered | denied!already_answered | denied!already_answered | denied!already_answered | denied!already_answered | denied
        Undo    | Nothing    | undo | undo | undo | undo!invalid_transition | undo!invalid_transition | undo!invalid_transition | allowed | blocked | blocked | denied
        Undo    | Deadline   | allowed | undo | undo | undo!invalid_transition | undo!invalid_transition | undo!invalid_transition | allowed | blocked | blocked | denied
        Undo    | LeadsGone  | undo | undo | undo | undo!invalid_transition | undo!invalid_transition | undo!invalid_transition | allowed | blocked | blocked | denied
        Undo    | AgentGone  | allowed | denied | denied | denied!already_answered | denied!already_answered | denied!already_answered | denied!already_answered | denied!already_answered | denied!already_answered | denied
        Undo    | Restart    | denied | denied | denied | denied!already_answered | denied!already_answered | denied!already_answered | denied!already_answered | denied!already_answered | denied!already_answered | denied
        Human   | Nothing    | human | human | human | human!invalid_transition | human!invalid_transition | human!invalid_transition | allowed | denied | human!invalid_transition | denied
        Human   | Deadline   | denied | denied | denied | denied!already_answered | denied!already_answered | denied!already_answered | denied!already_answered | denied!already_answered | denied!already_answered | denied
        Human   | LeadsGone  | human | human | human | human!invalid_transition | human!invalid_transition | human!invalid_transition | allowed | denied | human!invalid_transition | denied
        Human   | AgentGone  | human | denied | denied | denied!already_answered | denied!already_answered | denied!already_answered | denied!already_answered | denied!already_answered | denied!already_answered | denied
        Human   | Restart    | denied | denied | denied | denied!already_answered | denied!already_answered | denied!already_answered | denied!already_answered | denied!already_answered | denied!already_answered | denied
        """;

    public enum Meanwhile
    {
        Nothing,

        /// <summary>The time limit of the state has just passed; the agent kept polling and the leads are at work.</summary>
        Deadline,

        /// <summary>The leads stopped and their grace is over; the agent kept polling.</summary>
        LeadsGone,

        /// <summary>The agent has not polled for more than 30 s; the leads are at work.</summary>
        AgentGone,

        /// <summary>Another run of the server on the same store.</summary>
        Restart,
    }

    public static TheoryData<PermissionState, Meanwhile, string, string> OpenRequests()
    {
        var rows = Table.ReplaceLineEndings("\n").Split('\n').Select(l => l.Split('|', StringSplitOptions.TrimEntries)).ToList();
        var data = new TheoryData<PermissionState, Meanwhile, string, string>();
        foreach (var row in rows.Skip(1))
        {
            for (var i = 2; i < row.Length; i++)
            {
                data.Add(Enum.Parse<PermissionState>(row[0]), Enum.Parse<Meanwhile>(row[1]), rows[0][i], row[i]);
            }
        }
        return data;
    }

    /// <summary>A final request never changes again, whatever happened meanwhile; answers are refused and reads show it.</summary>
    public static TheoryData<PermissionState, Meanwhile, string, string> ClosedRequests()
    {
        var data = new TheoryData<PermissionState, Meanwhile, string, string>();
        foreach (var state in new[] { PermissionState.Allowed, PermissionState.Denied, PermissionState.Blocked })
        {
            var same = state.ToString().ToLowerInvariant();
            foreach (var meanwhile in Enum.GetValues<Meanwhile>())
            {
                foreach (var trigger in new[] { "Poll", "Sweep", "HumanReads", "Cancel" })
                {
                    data.Add(state, meanwhile, trigger, same);
                }
                foreach (var trigger in new[] { "LeadApproves", "LeadDenies", "LeadEscalates", "HumanApproves", "HumanDenies", "HumanBlocks" })
                {
                    data.Add(state, meanwhile, trigger, $"{same}!{ErrorCodes.AlreadyAnswered}");
                }
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(OpenRequests))]
    [MemberData(nameof(ClosedRequests))]
    public async Task Each_trigger_leaves_the_request_in_the_state_of_the_table(PermissionState state, Meanwhile meanwhile, string trigger, string expected)
    {
        var t = await TeamAsync();
        var p = await InStateAsync(t, state);
        var core = await LetHappenAsync(t, p, meanwhile);

        var error = await TriggerAsync(core, t, trigger, p.Id);

        // The list does not bring a request up to date, so it shows what the trigger left in the store.
        var after = Assert.Single(await core.Permissions.ListAsync(t["human"], openOnly: false));
        var name = after.State.ToString().ToLowerInvariant();
        Assert.Equal(expected, error is null ? name : $"{name}!{error}");
    }

    [Theory]
    [InlineData(PermissionState.Lead, Meanwhile.Deadline, "the lead did not answer in 5 minutes")]
    [InlineData(PermissionState.Lead, Meanwhile.LeadsGone, "no lead is available")]
    public async Task A_request_passed_on_by_the_clock_says_why(PermissionState state, Meanwhile meanwhile, string why)
    {
        var t = await TeamAsync();
        var p = await InStateAsync(t, state);
        await LetHappenAsync(t, p, meanwhile);

        var passed = await PollAsync(t, p.Id);

        Assert.Equal((PermissionState.Human, why), (passed.State, passed.RouteReason));
    }

    [Theory]
    [InlineData(Meanwhile.Deadline, "no answer from human in 15 minutes")]
    [InlineData(Meanwhile.AgentGone, "the agent stopped waiting")]
    [InlineData(Meanwhile.Restart, "the server restarted while the request was open")]
    public async Task A_request_denied_by_the_clock_says_why_and_closes_the_humans_question_once(Meanwhile meanwhile, string why)
    {
        var t = await TeamAsync();
        var p = await InStateAsync(t, PermissionState.Human);
        var core = await LetHappenAsync(t, p, meanwhile);

        await core.Permissions.SweepAsync();
        await core.Permissions.SweepAsync();

        var after = await core.Permissions.GetAsync(t["dev"], p.Id);
        Assert.Equal((PermissionState.Denied, why), (after.State, after.Message));
        Assert.Empty(after.Answers);
        Assert.Single(await ExpiryNoticesAsync(t, p));
    }

    /// <summary>The agent is asked to poll every few seconds; 30 s of silence is still an agent that waits.</summary>
    [Fact]
    public async Task Exactly_thirty_seconds_without_a_poll_is_not_yet_an_agent_that_left()
    {
        var t = await TeamAsync();
        await InStateAsync(t, PermissionState.Human);
        t.H.Time.Advance(TimeSpan.FromSeconds(30));

        Assert.Equal(0, await t.Core.Permissions.SweepAsync());

        t.H.Time.Advance(TimeSpan.FromTicks(1));
        Assert.Equal(1, await t.Core.Permissions.SweepAsync());
    }

    [Fact]
    public async Task Repeated_sweeps_ask_the_human_only_once()
    {
        var t = await TeamAsync();
        var p = await InStateAsync(t, PermissionState.Lead);
        await LetHappenAsync(t, p, Meanwhile.LeadsGone);

        Assert.Equal(1, await t.Core.Permissions.SweepAsync());
        Assert.Equal(0, await t.Core.Permissions.SweepAsync());

        Assert.Equal((await PollAsync(t, p.Id)).QuestionId, (await HumanQuestionAsync(t)).Id);
    }

    /// <summary>The human can also answer the question itself; the request learns it from whatever looks at it next.</summary>
    [Theory]
    [InlineData("Poll", "yes", PermissionState.Allowed)]
    [InlineData("Poll", "no", PermissionState.Denied)]
    [InlineData("Sweep", "yes", PermissionState.Allowed)]
    [InlineData("Sweep", "no", PermissionState.Denied)]
    [InlineData("HumanReads", "yes", PermissionState.Allowed)]
    [InlineData("HumanReads", "no", PermissionState.Denied)]
    public async Task An_answer_to_the_question_takes_effect_at_the_next_look(string trigger, string answer, PermissionState expected)
    {
        var t = await TeamAsync();
        var p = await InStateAsync(t, PermissionState.Human);
        await t.Core.Questions.AnswerAsync(t["human"], p.QuestionId!, answer);
        Assert.Equal(PermissionState.Human, Assert.Single(await t.Core.Permissions.ListAsync(t["human"])).State);

        Assert.Null(await TriggerAsync(t.Core, t, trigger, p.Id));

        Assert.Equal(expected, Assert.Single(await t.Core.Permissions.ListAsync(t["human"], openOnly: false)).State);
        Assert.Empty(await ExpiryNoticesAsync(t, p));
    }

    /// <summary>The answer itself closes the question: the human is not told as well that it expired.</summary>
    [Theory]
    [InlineData("HumanApproves")]
    [InlineData("HumanDenies")]
    public async Task A_question_the_human_answers_does_not_expire(string trigger)
    {
        var t = await TeamAsync();
        var p = await InStateAsync(t, PermissionState.Human);

        Assert.Null(await TriggerAsync(t.Core, t, trigger, p.Id));

        Assert.Empty(await ExpiryNoticesAsync(t, p));
    }

    /// <summary>An answer given in time counts even when the request is looked at only after the limit.</summary>
    [Fact]
    public async Task A_yes_given_in_time_still_counts_when_the_agent_polls_after_the_limit()
    {
        var t = await TeamAsync();
        var p = await InStateAsync(t, PermissionState.Human);
        t.H.Time.Advance(TimeSpan.FromMinutes(15) - TimeSpan.FromSeconds(1));
        await t.Core.Questions.AnswerAsync(t["human"], p.QuestionId!, "yes");
        t.H.Time.Advance(TimeSpan.FromSeconds(2));

        Assert.Equal(PermissionState.Allowed, (await PollAsync(t, p.Id)).State);
    }

    [Theory]
    [InlineData(Meanwhile.AgentGone)]
    [InlineData(Meanwhile.Restart)]
    public async Task A_yes_to_the_question_is_lost_when_nobody_waits_for_it_any_more(Meanwhile meanwhile)
    {
        var t = await TeamAsync();
        var p = await InStateAsync(t, PermissionState.Human);
        await t.Core.Questions.AnswerAsync(t["human"], p.QuestionId!, "yes");
        var core = await LetHappenAsync(t, p, meanwhile);

        await core.Permissions.SweepAsync();

        Assert.Equal(PermissionState.Denied, (await core.Permissions.GetAsync(t["dev"], p.Id)).State);
    }

    // ---- setup --------------------------------------------------------------------------------------------------------

    private static async Task<PermissionDto> InStateAsync(Team1 t, PermissionState state)
    {
        var p = await AskAsync(t, state == PermissionState.Human ? PermissionRoute.Human : PermissionRoute.Lead);
        (string By, PermissionVerdict Verdict)[] answers = state switch
        {
            PermissionState.Undo => [("tl", PermissionVerdict.Approve)],
            PermissionState.Allowed => [("human", PermissionVerdict.Approve)],
            PermissionState.Denied => [("tl", PermissionVerdict.Deny)],
            PermissionState.Blocked => [("tl", PermissionVerdict.Approve), ("human", PermissionVerdict.Block)],
            _ => [],
        };
        foreach (var (by, verdict) in answers)
        {
            p = await AnswerAsync(t, by, p.Id, verdict);
        }
        Assert.Equal(state, p.State);
        return p;
    }

    /// <summary>Returns the core to use from here on: a new one after a restart.</summary>
    private static async Task<TeamCore> LetHappenAsync(Team1 t, PermissionDto p, Meanwhile meanwhile)
    {
        switch (meanwhile)
        {
            case Meanwhile.Deadline:
                var limit = p.State switch
                {
                    PermissionState.Lead => p.LeadUntil,
                    PermissionState.Undo => p.UndoUntil,
                    PermissionState.Human => p.HumanUntil,
                    _ => t.H.Time.GetUtcNow().AddHours(1),
                };
                await WaitWithEveryoneAtWorkAsync(t, p.Id, limit!.Value);
                break;
            case Meanwhile.LeadsGone:
                await SetLeadsAsync(t, AgentStatus.Idle, "tl", "tl-2");
                t.H.Time.Advance(TimeSpan.FromSeconds(11));
                break;
            case Meanwhile.AgentGone:
                t.H.Time.Advance(TimeSpan.FromSeconds(31));
                await SetLeadsAsync(t, AgentStatus.Busy, "tl", "tl-2");
                break;
            case Meanwhile.Restart:
                return new TeamCore(t.H.Store, t.H.Time);
        }
        return t.Core;
    }

    /// <summary>Until <paramref name="end"/>, which nobody has looked at yet: the agent polls and the leads show signs of life.</summary>
    private static async Task WaitWithEveryoneAtWorkAsync(Team1 t, string id, DateTimeOffset end)
    {
        var step = TimeSpan.FromSeconds(20);
        while (end - t.H.Time.GetUtcNow() > step)
        {
            t.H.Time.Advance(step);
            await SetLeadsAsync(t, AgentStatus.Busy, "tl", "tl-2");
            await PollAsync(t, id);
        }
        t.H.Time.Advance(end - t.H.Time.GetUtcNow());
        await SetLeadsAsync(t, AgentStatus.Busy, "tl", "tl-2");
    }

    /// <summary>The error code when the call was refused, else null.</summary>
    private static async Task<string?> TriggerAsync(TeamCore core, Team1 t, string trigger, string id)
    {
        Task Answer(string by, PermissionVerdict verdict) => core.Permissions.AnswerAsync(t[by], id, verdict, "a reason");
        Task call = trigger switch
        {
            "Poll" => core.Permissions.GetAsync(t["dev"], id),
            "Sweep" => core.Permissions.SweepAsync(),
            "HumanReads" => core.Permissions.GetAsync(t["human"], id),
            "LeadApproves" => Answer("tl", PermissionVerdict.Approve),
            "LeadDenies" => Answer("tl", PermissionVerdict.Deny),
            "LeadEscalates" => Answer("tl", PermissionVerdict.Escalate),
            "HumanApproves" => Answer("human", PermissionVerdict.Approve),
            "HumanDenies" => Answer("human", PermissionVerdict.Deny),
            "HumanBlocks" => Answer("human", PermissionVerdict.Block),
            "Cancel" => core.Permissions.CancelAsync(t["dev"], id),
            _ => throw new ArgumentOutOfRangeException(nameof(trigger), trigger, null),
        };
        try
        {
            await call;
            return null;
        }
        catch (AgentTeam.Core.Domain.TeamException e)
        {
            return e.Code;
        }
    }
}
