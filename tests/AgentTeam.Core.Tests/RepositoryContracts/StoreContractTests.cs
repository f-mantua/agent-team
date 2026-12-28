using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests.RepositoryContracts;

/// <summary>
/// Contract suite for <see cref="ITeamStore"/>: every implementation (in-memory, SQLite, ...)
/// must pass it. Concrete classes only provide <see cref="CreateStore"/>.
/// </summary>
public abstract class StoreContractTests
{
    protected static readonly DateTimeOffset T0 = new(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);
    private int _seq;

    protected abstract ITeamStore CreateStore();

    protected string Id() => $"01JDQ{Interlocked.Increment(ref _seq):D21}";

    protected Project NewProject(string name) =>
        new(Id(), name, "/tmp/" + name, BoardProvider.Local, new Dictionary<string, string>(), T0);

    protected static Agent NewAgent(string projectId, string name, string team = "default", string role = "dev", string token = "") =>
        new(projectId, name, team, role, CliKind.Copilot, token == "" ? "hash-" + projectId + name : token,
            AgentStatus.Idle, T0, T0, null);

    protected Message NewMessage(string projectId, string from, string[] recipients, string thread = "t", string? key = null, string? replyTo = null) =>
        new(Id(), projectId, from, recipients, recipients, MessageType.Info, thread, replyTo, Priority.Normal, "body",
            [new MessageRef(RefKind.Branch, "feat/x", true, null)], key, T0);

    private async Task<(ITeamStore Store, Project A, Project B)> TwoProjectsAsync()
    {
        var store = CreateStore();
        var a = NewProject("alpha");
        var b = NewProject("beta");
        await store.WriteAsync(async s =>
        {
            await s.Projects.InsertAsync(a);
            await s.Projects.InsertAsync(b);
            foreach (var p in new[] { a, b })
            {
                await s.Teams.InsertAsync(new Team(p.Id, "default", null, T0));
            }
            return 0;
        });
        return (store, a, b);
    }

    // ---------- Projects ----------

    [Fact]
    public async Task Projects_insert_get_list_find_by_name_case_insensitive()
    {
        var (store, a, _) = await TwoProjectsAsync();

        var got = await store.ReadAsync(s => s.Projects.GetAsync(a.Id));
        Assert.Equal(a.Name, got!.Name);
        Assert.Equal("/tmp/alpha", got.RootPath);
        Assert.Equal(BoardProvider.Local, got.BoardProvider);

        Assert.Equal(a.Id, (await store.ReadAsync(s => s.Projects.FindByNameAsync("ALPHA")))!.Id);
        Assert.Null(await store.ReadAsync(s => s.Projects.FindByNameAsync("gamma")));
        Assert.Equal(2, (await store.ReadAsync(s => s.Projects.ListAsync())).Count);
    }

    [Fact]
    public async Task Projects_update_board()
    {
        var (store, a, _) = await TwoProjectsAsync();
        var updated = a with { BoardProvider = BoardProvider.Github, BoardSettings = new Dictionary<string, string> { ["owner"] = "fede" } };
        await store.WriteAsync(async s => { await s.Projects.UpdateAsync(updated); return 0; });

        var got = await store.ReadAsync(s => s.Projects.GetAsync(a.Id));
        Assert.Equal(BoardProvider.Github, got!.BoardProvider);
        Assert.Equal("fede", got.BoardSettings["owner"]);
    }

    // ---------- Teams and agents ----------

    [Fact]
    public async Task Teams_are_scoped_by_project()
    {
        var (store, a, b) = await TwoProjectsAsync();
        await store.WriteAsync(async s => { await s.Teams.InsertAsync(new Team(a.Id, "frontend", "fe-lead", T0)); return 0; });

        Assert.Equal("fe-lead", (await store.ReadAsync(s => s.Teams.GetAsync(a.Id, "frontend")))!.Lead);
        Assert.Null(await store.ReadAsync(s => s.Teams.GetAsync(b.Id, "frontend")));
        Assert.Equal(2, (await store.ReadAsync(s => s.Teams.ListAsync(a.Id))).Count);
        Assert.Single(await store.ReadAsync(s => s.Teams.ListAsync(b.Id)));
    }

    [Fact]
    public async Task Agents_with_same_name_in_different_projects_are_distinct()
    {
        var (store, a, b) = await TwoProjectsAsync();
        await store.WriteAsync(async s =>
        {
            await s.Agents.InsertAsync(NewAgent(a.Id, "dev-1", role: "dev"));
            await s.Agents.InsertAsync(NewAgent(b.Id, "dev-1", role: "tester"));
            return 0;
        });

        Assert.Equal("dev", (await store.ReadAsync(s => s.Agents.GetAsync(a.Id, "dev-1")))!.Role);
        Assert.Equal("tester", (await store.ReadAsync(s => s.Agents.GetAsync(b.Id, "dev-1")))!.Role);
        Assert.Single(await store.ReadAsync(s => s.Agents.ListAsync(a.Id)));
    }

    [Fact]
    public async Task Agents_update_list_by_team_and_find_by_token()
    {
        var (store, a, b) = await TwoProjectsAsync();
        await store.WriteAsync(async s =>
        {
            await s.Teams.InsertAsync(new Team(a.Id, "frontend", null, T0));
            await s.Agents.InsertAsync(NewAgent(a.Id, "dev-1", token: "tok-a"));
            await s.Agents.InsertAsync(NewAgent(a.Id, "fe-1", team: "frontend", token: "tok-fe"));
            return 0;
        });
        var dev = (await store.ReadAsync(s => s.Agents.GetAsync(a.Id, "dev-1")))!;
        await store.WriteAsync(async s => { await s.Agents.UpdateAsync(dev with { ManualStatus = AgentStatus.Busy, LastSeenAt = T0.AddMinutes(5) }); return 0; });

        var reloaded = (await store.ReadAsync(s => s.Agents.GetAsync(a.Id, "dev-1")))!;
        Assert.Equal(AgentStatus.Busy, reloaded.ManualStatus);
        Assert.Equal(T0.AddMinutes(5), reloaded.LastSeenAt);
        Assert.Equal(CliKind.Copilot, reloaded.CliKind);
        Assert.Null(reloaded.LeftAt);

        Assert.Equal("fe-1", Assert.Single(await store.ReadAsync(s => s.Agents.ListAsync(a.Id, "frontend"))).Name);
        Assert.Equal("dev-1", (await store.ReadAsync(s => s.Agents.FindByTokenHashAsync(a.Id, "tok-a")))!.Agent.Name);
        Assert.Null(await store.ReadAsync(s => s.Agents.FindByTokenHashAsync(b.Id, "tok-a")));
        Assert.Equal(a.Id, await store.ReadAsync(s => s.Agents.FindProjectOfTokenAsync("tok-a")));
        Assert.Null(await store.ReadAsync(s => s.Agents.FindProjectOfTokenAsync("nope")));
    }

    [Fact]
    public async Task Agents_can_have_several_tokens_and_revoke_them_all()
    {
        var (store, a, b) = await TwoProjectsAsync();
        await store.WriteAsync(async s =>
        {
            await s.Agents.InsertAsync(NewAgent(a.Id, "dev-1", token: "tok-cli"));
            await s.Agents.AddTokenAsync(a.Id, "dev-1", "tok-mcp", T0);
            await s.Agents.InsertAsync(NewAgent(b.Id, "dev-1", token: "tok-b"));
            return 0;
        });

        Assert.Equal("dev-1", (await store.ReadAsync(s => s.Agents.FindByTokenHashAsync(a.Id, "tok-cli")))!.Agent.Name);
        Assert.Equal("dev-1", (await store.ReadAsync(s => s.Agents.FindByTokenHashAsync(a.Id, "tok-mcp")))!.Agent.Name);
        Assert.Null(await store.ReadAsync(s => s.Agents.FindByTokenHashAsync(b.Id, "tok-mcp")));
        Assert.Equal(a.Id, await store.ReadAsync(s => s.Agents.FindProjectOfTokenAsync("tok-mcp")));

        await store.WriteAsync(async s => { await s.Agents.RevokeTokensAsync(a.Id, "dev-1", T0); return 0; });

        Assert.Null(await store.ReadAsync(s => s.Agents.FindByTokenHashAsync(a.Id, "tok-cli")));
        Assert.Null(await store.ReadAsync(s => s.Agents.FindByTokenHashAsync(a.Id, "tok-mcp")));
        Assert.Null(await store.ReadAsync(s => s.Agents.FindProjectOfTokenAsync("tok-mcp")));
        Assert.Equal("dev-1", (await store.ReadAsync(s => s.Agents.FindByTokenHashAsync(b.Id, "tok-b")))!.Agent.Name);
    }

    [Fact]
    public async Task Board_tokens_are_revoked_by_kind_leaving_session_tokens_valid()
    {
        var (store, a, _) = await TwoProjectsAsync();
        await store.WriteAsync(async s =>
        {
            await s.Agents.InsertAsync(NewAgent(a.Id, "human", role: "human", token: "tok-session"));
            await s.Agents.AddTokenAsync(a.Id, "human", "tok-board-1", T0, TokenKind.Board);
            await s.Agents.AddTokenAsync(a.Id, "human", "tok-board-2", T0, TokenKind.Board);
            await s.Agents.AddTokenAsync(a.Id, "human", "tok-cli", T0);
            return 0;
        });
        Assert.Equal("human", (await store.ReadAsync(s => s.Agents.FindByTokenHashAsync(a.Id, "tok-board-1")))!.Agent.Name);

        await store.WriteAsync(async s => { await s.Agents.RevokeTokensAsync(a.Id, "human", T0, TokenKind.Board); return 0; });

        Assert.Null(await store.ReadAsync(s => s.Agents.FindByTokenHashAsync(a.Id, "tok-board-1")));
        Assert.Null(await store.ReadAsync(s => s.Agents.FindByTokenHashAsync(a.Id, "tok-board-2")));
        Assert.Equal("human", (await store.ReadAsync(s => s.Agents.FindByTokenHashAsync(a.Id, "tok-session")))!.Agent.Name);
        Assert.Equal("human", (await store.ReadAsync(s => s.Agents.FindByTokenHashAsync(a.Id, "tok-cli")))!.Agent.Name);

        await store.WriteAsync(async s =>
        {
            await s.Agents.AddTokenAsync(a.Id, "human", "tok-board-3", T0, TokenKind.Board);
            await s.Agents.RevokeTokensAsync(a.Id, "human", T0, TokenKind.Session);
            return 0;
        });

        Assert.Null(await store.ReadAsync(s => s.Agents.FindByTokenHashAsync(a.Id, "tok-session")));
        Assert.Null(await store.ReadAsync(s => s.Agents.FindByTokenHashAsync(a.Id, "tok-cli")));
        Assert.Equal("human", (await store.ReadAsync(s => s.Agents.FindByTokenHashAsync(a.Id, "tok-board-3")))!.Agent.Name);
    }

    [Fact] // T-36 A
    public async Task A_session_is_listed_as_revoked_once_its_last_token_is_and_keeps_the_first_time()
    {
        var (store, a, b) = await TwoProjectsAsync();
        await store.WriteAsync(async s =>
        {
            await s.Agents.InsertAsync(NewAgent(a.Id, "human", role: "human", token: "tok-session"));
            await s.Agents.AddTokenAsync(a.Id, "human", "read", T0, TokenKind.Board, sessionId: "phone");
            await s.Agents.AddTokenAsync(a.Id, "human", "write", T0, TokenKind.Write, sessionId: "phone");
            await s.Agents.AddTokenAsync(a.Id, "human", "old", T0, TokenKind.Board, T0.AddMinutes(1), "expired");
            await s.Agents.RemoveExpiredTokensAsync(T0.AddMinutes(1));
            await s.Agents.RevokeTokensAsync(a.Id, "human", T0.AddMinutes(2), TokenKind.Board);
            return 0;
        });
        var partly = await store.ReadAsync(s => s.Sessions.ListSessionsAsync(a.Id));
        Assert.Null(Assert.Single(partly, x => x.Id == "phone").RevokedAt);
        Assert.DoesNotContain(partly, x => x.Id == "expired");

        await store.WriteAsync(async s =>
        {
            await s.Agents.RevokeTokensAsync(a.Id, "human", T0.AddMinutes(3), TokenKind.Write);
            await s.Sessions.RevokeSessionAsync(a.Id, "phone", T0.AddMinutes(4));
            return 0;
        });

        var list = await store.ReadAsync(s => s.Sessions.ListSessionsAsync(a.Id));
        Assert.Equal(new SessionDto("phone", "board", "human", T0.AddMinutes(3), T0.AddMinutes(3)), Assert.Single(list, x => x.Id == "phone"));
        Assert.Null(Assert.Single(list, x => x.Scope == "human").RevokedAt);
        Assert.Null(await store.ReadAsync(s => s.Agents.FindByTokenHashAsync(a.Id, "write")));
        Assert.Empty(await store.ReadAsync(s => s.Sessions.ListSessionsAsync(b.Id)));
    }

    // ---------- Messages and receipts ----------

    [Fact]
    public async Task Messages_round_trip_with_receipts_per_recipient()
    {
        var (store, a, _) = await TwoProjectsAsync();
        var msg = NewMessage(a.Id, "dev-1@default", ["tester", "lead"], key: "k1");
        await store.WriteAsync(async s => { await s.Messages.InsertAsync(msg); return 0; });

        var got = (await store.ReadAsync(s => s.Messages.GetAsync(a.Id, msg.Id)))!;
        Assert.Equal(msg.Body, got.Body);
        Assert.Equal(["tester", "lead"], got.Recipients);
        Assert.Equal(RefKind.Branch, Assert.Single(got.Refs).Kind);
        Assert.True(got.Refs[0].Pushed);
        Assert.Equal(T0, got.CreatedAt);

        var receipts = await store.ReadAsync(s => s.Messages.GetReceiptsAsync(a.Id, msg.Id));
        Assert.Equal(2, receipts.Count);
        Assert.All(receipts, r => Assert.Null(r.AckedAt));

        Assert.Equal(msg.Id, (await store.ReadAsync(s => s.Messages.FindByIdempotencyKeyAsync(a.Id, "dev-1@default", "k1")))!.Id);
        Assert.Null(await store.ReadAsync(s => s.Messages.FindByIdempotencyKeyAsync(a.Id, "other@default", "k1")));
    }

    [Fact]
    public async Task Messages_keep_the_protocol_version_they_were_stored_with()
    {
        var (store, a, _) = await TwoProjectsAsync();
        var old = NewMessage(a.Id, "dev-1@default", ["tester"]) with { ProtocolVersion = "1.0" };
        var fresh = NewMessage(a.Id, "dev-1@default", ["tester"]);
        await store.WriteAsync(async s =>
        {
            await s.Messages.InsertAsync(old);
            await s.Messages.InsertAsync(fresh);
            return 0;
        });

        Assert.Equal("1.0", (await store.ReadAsync(s => s.Messages.GetAsync(a.Id, old.Id)))!.ProtocolVersion);
        Assert.Equal(Protocol.Version, (await store.ReadAsync(s => s.Messages.GetAsync(a.Id, fresh.Id)))!.ProtocolVersion);
    }

    [Fact]
    public async Task Inbox_delivery_and_ack()
    {
        var (store, a, _) = await TwoProjectsAsync();
        var m1 = NewMessage(a.Id, "dev-1@default", ["tester"]);
        var m2 = NewMessage(a.Id, "dev-1@default", ["tester"]);
        var m3 = NewMessage(a.Id, "dev-1@default", ["lead"]);
        await store.WriteAsync(async s =>
        {
            await s.Messages.InsertAsync(m1);
            await s.Messages.InsertAsync(m2);
            await s.Messages.InsertAsync(m3);
            return 0;
        });

        Assert.Equal(2, await store.ReadAsync(s => s.Messages.CountUnackedAsync(a.Id, "tester")));
        await store.WriteAsync(async s => { await s.Messages.MarkDeliveredAsync(a.Id, "tester", [m1.Id], T0.AddSeconds(1)); return 0; });
        var acked = await store.WriteAsync(s => s.Messages.AckAsync(a.Id, "tester", [m1.Id, m3.Id], T0.AddSeconds(2)));
        Assert.Equal([m1.Id], acked);
        var again = await store.WriteAsync(s => s.Messages.AckAsync(a.Id, "tester", [m1.Id], T0.AddSeconds(3)));
        Assert.Empty(again);

        var unacked = await store.ReadAsync(s => s.Messages.ListForRecipientAsync(a.Id, "tester", unackedOnly: true));
        Assert.Equal(m2.Id, Assert.Single(unacked).Message.Id);
        var all = await store.ReadAsync(s => s.Messages.ListForRecipientAsync(a.Id, "tester", unackedOnly: false));
        var first = all.Single(i => i.Message.Id == m1.Id).Receipt;
        Assert.Equal(T0.AddSeconds(1), first.DeliveredAt);
        Assert.Equal(T0.AddSeconds(2), first.AckedAt);
        Assert.Equal(1, await store.ReadAsync(s => s.Messages.CountUnackedAsync(a.Id, "tester")));
    }

    [Fact]
    public async Task Unacked_counts_per_agent_are_scoped_by_project()
    {
        var (store, a, b) = await TwoProjectsAsync();
        var m1 = NewMessage(a.Id, "dev-1@default", ["tester", "lead"]);
        var m2 = NewMessage(a.Id, "dev-1@default", ["tester"]);
        var m3 = NewMessage(a.Id, "tester@default", ["dev-1"]);
        var other = NewMessage(b.Id, "x@default", ["tester"]);
        await store.WriteAsync(async s =>
        {
            foreach (var m in new[] { m1, m2, m3, other })
            {
                await s.Messages.InsertAsync(m);
            }
            await s.Messages.AckAsync(a.Id, "dev-1", [m3.Id], T0);
            await s.Messages.MarkDeliveredAsync(a.Id, "lead", [m1.Id], T0);
            return 0;
        });

        var counts = await store.ReadAsync(s => s.Messages.CountUnackedByAgentAsync(a.Id));

        Assert.Equal(2, counts.Count);
        Assert.Equal(2, counts["tester"]);
        Assert.Equal(1, counts["lead"]);
        Assert.False(counts.ContainsKey("dev-1"));
    }

    [Fact]
    public async Task Message_query_filters_and_pages_newest_first()
    {
        var (store, a, b) = await TwoProjectsAsync();
        var handoff = NewMessage(a.Id, "dev-1@default", ["tester"], thread: "login") with { Type = MessageType.Handoff };
        var bug = NewMessage(a.Id, "tester@default", ["dev-1"], thread: "login") with { Type = MessageType.Bug };
        var byRef = NewMessage(a.Id, "lead@default", ["dev-1", "tester"], thread: "standup") with
        {
            Refs = [new MessageRef(RefKind.Task, "T-3", null, null)],
        };
        var comment = NewMessage(a.Id, "human", ["dev-1"], thread: "task-T-3") with { Type = MessageType.Comment };
        var otherRef = NewMessage(a.Id, "lead@default", ["dev-1"], thread: "x") with
        {
            Refs = [new MessageRef(RefKind.File, "T-3", null, null), new MessageRef(RefKind.Task, "T-30", null, null)],
        };
        var prefix = NewMessage(a.Id, "dev-10@default", ["dev-10"], thread: "y");
        var otherProject = NewMessage(b.Id, "dev-1@default", ["tester"], thread: "login");
        var all = new[] { handoff, bug, byRef, comment, otherRef, prefix, otherProject };
        await store.WriteAsync(async s =>
        {
            foreach (var m in all)
            {
                await s.Messages.InsertAsync(m);
            }
            return 0;
        });

        async Task<IEnumerable<string>> Q(MessageFilter f) => (await store.ReadAsync(s => s.Messages.QueryAsync(a.Id, f))).Select(m => m.Id);

        Assert.Equal([prefix.Id, otherRef.Id, comment.Id, byRef.Id, bug.Id, handoff.Id], await Q(new MessageFilter()));
        Assert.Equal([otherRef.Id, comment.Id, byRef.Id, bug.Id, handoff.Id], await Q(new MessageFilter(Agent: "dev-1", AgentAddress: "dev-1@default")));
        Assert.Equal([byRef.Id, bug.Id, handoff.Id], await Q(new MessageFilter(Agent: "tester", AgentAddress: "tester@default")));
        Assert.Equal([comment.Id], await Q(new MessageFilter(Agent: "human", AgentAddress: "human")));
        Assert.Equal([bug.Id, handoff.Id], await Q(new MessageFilter(Thread: "login")));
        Assert.Equal([bug.Id], await Q(new MessageFilter(Type: MessageType.Bug)));
        Assert.Equal([comment.Id, byRef.Id], await Q(new MessageFilter(TaskRefs: ["T-3", "01JDQTASK"], TaskThread: "task-T-3")));
        Assert.Equal([byRef.Id], await Q(new MessageFilter(TaskRefs: ["T-3"])));
        Assert.Equal([bug.Id], await Q(new MessageFilter(Agent: "tester", AgentAddress: "tester@default", Thread: "login", Type: MessageType.Bug)));
        Assert.Equal([handoff.Id], await Q(new MessageFilter(Agent: "dev-1", AgentAddress: "dev-1@default", Type: MessageType.Handoff)));
        Assert.Equal([comment.Id, byRef.Id], await Q(new MessageFilter(Before: otherRef.Id, Limit: 2)));
        Assert.Equal([prefix.Id], await Q(new MessageFilter(Limit: 1)));
        Assert.Equal([otherProject.Id], (await store.ReadAsync(s => s.Messages.QueryAsync(b.Id, new MessageFilter()))).Select(m => m.Id));

        // Reading changes no receipt.
        Assert.All(await store.ReadAsync(s => s.Messages.GetReceiptsAsync(a.Id, bug.Id)), r => Assert.Null(r.DeliveredAt));
    }

    [Fact]
    public async Task Threads_and_replies_are_ordered_and_scoped()
    {
        var (store, a, b) = await TwoProjectsAsync();
        var q = NewMessage(a.Id, "human@default", ["tester"], thread: "login");
        var r = NewMessage(a.Id, "tester@default", ["human"], thread: "login", replyTo: q.Id);
        var other = NewMessage(b.Id, "x@default", ["y"], thread: "login");
        await store.WriteAsync(async s =>
        {
            await s.Messages.InsertAsync(q);
            await s.Messages.InsertAsync(r);
            await s.Messages.InsertAsync(other);
            return 0;
        });

        Assert.Equal([q.Id, r.Id], (await store.ReadAsync(s => s.Messages.ListThreadAsync(a.Id, "login"))).Select(m => m.Id));
        Assert.Equal(r.Id, Assert.Single(await store.ReadAsync(s => s.Messages.ListRepliesAsync(a.Id, q.Id))).Id);
        Assert.Null(await store.ReadAsync(s => s.Messages.GetAsync(b.Id, q.Id)));
    }

    // ---------- Questions to the human (007 T003) ----------

    private static readonly DateTimeOffset Now = T0.AddHours(1);

    private Message Question(string projectId, string from = "dev-1@default", string to = "human", DateTimeOffset? expiresAt = null,
        string thread = "perm-dev-1") =>
        NewMessage(projectId, from, [to], thread) with { Type = MessageType.Question, ExpiresAt = expiresAt };

    private Message Reply(Message question, MessageType type, string from, string? body = null) =>
        NewMessage(question.ProjectId, from, [question.From.Split('@')[0]], question.Thread, replyTo: question.Id)
            with { Type = type, Body = body ?? "reply" };

    private async Task<IReadOnlyList<string>> OpenQuestionIdsAsync(ITeamStore store, string projectId) =>
        [.. (await store.ReadAsync(s => s.Messages.OpenQuestionsToHumanAsync(projectId, Now))).Select(m => m.Id)];

    [Fact]
    public async Task Messages_keep_expiresAt_when_stored_and_read()
    {
        var (store, a, _) = await TwoProjectsAsync();
        var expires = T0.AddMinutes(30);
        var question = Question(a.Id, expiresAt: expires);
        var plain = NewMessage(a.Id, "dev-1@default", ["human"]);
        await store.WriteAsync(async s =>
        {
            await s.Messages.InsertAsync(question);
            await s.Messages.InsertAsync(plain);
            return 0;
        });

        Assert.Equal(expires, (await store.ReadAsync(s => s.Messages.GetAsync(a.Id, question.Id)))!.ExpiresAt);
        Assert.Null((await store.ReadAsync(s => s.Messages.GetAsync(a.Id, plain.Id)))!.ExpiresAt);
    }

    [Fact]
    public async Task Open_questions_are_the_questions_to_human_nobody_closed_oldest_first()
    {
        var (store, a, b) = await TwoProjectsAsync();
        var first = Question(a.Id);
        var toDev = Question(a.Id, to: "tester");
        var info = NewMessage(a.Id, "dev-1@default", ["human"]);
        var second = Question(a.Id, from: "tester@default", thread: "perm-tester");
        var otherProject = Question(b.Id);
        await store.WriteAsync(async s =>
        {
            foreach (var m in new[] { first, toDev, info, second, otherProject })
            {
                await s.Messages.InsertAsync(m);
            }
            return 0;
        });

        Assert.Equal([first.Id, second.Id], await OpenQuestionIdsAsync(store, a.Id));
        Assert.Equal([otherProject.Id], await OpenQuestionIdsAsync(store, b.Id));
    }

    [Fact]
    public async Task An_answer_from_human_closes_a_question_but_an_answer_from_an_agent_does_not()
    {
        var (store, a, _) = await TwoProjectsAsync();
        var byHuman = Question(a.Id);
        var byAgent = Question(a.Id);
        await store.WriteAsync(async s =>
        {
            await s.Messages.InsertAsync(byHuman);
            await s.Messages.InsertAsync(byAgent);
            await s.Messages.InsertAsync(Reply(byHuman, MessageType.Answer, "human"));
            await s.Messages.InsertAsync(Reply(byAgent, MessageType.Answer, "tester@default"));
            return 0;
        });

        Assert.Equal([byAgent.Id], await OpenQuestionIdsAsync(store, a.Id));
    }

    [Fact]
    public async Task An_expiry_notice_from_the_asker_closes_a_question_but_another_status_does_not()
    {
        var (store, a, _) = await TwoProjectsAsync();
        var expired = Question(a.Id);
        var chatter = Question(a.Id);
        var forged = Question(a.Id);
        await store.WriteAsync(async s =>
        {
            foreach (var m in new[] { expired, chatter, forged })
            {
                await s.Messages.InsertAsync(m);
            }
            await s.Messages.InsertAsync(Reply(expired, MessageType.Status, "dev-1@default", $"permission question {expired.Id} expired: denied"));
            await s.Messages.InsertAsync(Reply(chatter, MessageType.Status, "dev-1@default", "still working on it"));
            await s.Messages.InsertAsync(Reply(forged, MessageType.Status, "tester@default", $"permission question {forged.Id} expired: denied"));
            return 0;
        });

        Assert.Equal([chatter.Id, forged.Id], await OpenQuestionIdsAsync(store, a.Id));
    }

    [Fact]
    public async Task A_question_whose_expiresAt_has_passed_is_not_open()
    {
        var (store, a, _) = await TwoProjectsAsync();
        var past = Question(a.Id, expiresAt: Now.AddSeconds(-1));
        var exactly = Question(a.Id, expiresAt: Now);
        var future = Question(a.Id, expiresAt: Now.AddSeconds(1));
        var never = Question(a.Id);
        await store.WriteAsync(async s =>
        {
            foreach (var m in new[] { past, exactly, future, never })
            {
                await s.Messages.InsertAsync(m);
            }
            return 0;
        });

        Assert.Equal([future.Id, never.Id], await OpenQuestionIdsAsync(store, a.Id));
    }

    [Fact]
    public async Task Expired_questions_to_announce_are_those_past_expiresAt_nobody_closed_and_no_event_told_about()
    {
        var (store, a, b) = await TwoProjectsAsync();
        var past = Question(a.Id, expiresAt: Now.AddSeconds(-1));
        var exactly = Question(a.Id, expiresAt: Now);
        var future = Question(a.Id, expiresAt: Now.AddSeconds(1));
        var never = Question(a.Id);
        var answered = Question(a.Id, expiresAt: Now.AddMinutes(-5));
        var noticed = Question(a.Id, expiresAt: Now.AddMinutes(-5));
        var announced = Question(a.Id, expiresAt: Now.AddMinutes(-5));
        var otherProject = Question(b.Id, expiresAt: Now.AddMinutes(-5));
        var toAgent = Question(a.Id, to: "tester", expiresAt: Now.AddMinutes(-5));
        await store.WriteAsync(async s =>
        {
            foreach (var m in new[] { past, exactly, future, never, answered, noticed, announced, otherProject, toAgent })
            {
                await s.Messages.InsertAsync(m);
            }
            await s.Messages.InsertAsync(Reply(answered, MessageType.Answer, "human", "yes"));
            await s.Messages.InsertAsync(Reply(noticed, MessageType.Status, "dev-1@default", $"permission question {noticed.Id} expired: denied"));
            await s.Events.InsertAsync(new TeamEvent(Id(), a.Id, T0, "system", EventKinds.QuestionClosed, announced.Id,
                """{"questionId":"x","state":"expired"}"""));
            return 0;
        });

        var due = await store.ReadAsync(s => s.Messages.ExpiredQuestionsToAnnounceAsync(Now));

        Assert.Equal(new[] { past.Id, exactly.Id, otherProject.Id }.Order(StringComparer.Ordinal),
            due.Select(m => m.Id).Order(StringComparer.Ordinal));
    }

    // ---------- Runner log (007 T020) ----------

    private async Task<(ITeamStore Store, Project A, Project B)> WithAgentsAsync()
    {
        var (store, a, b) = await TwoProjectsAsync();
        await store.WriteAsync(async s =>
        {
            await s.Agents.InsertAsync(NewAgent(a.Id, "dev-1"));
            await s.Agents.InsertAsync(NewAgent(a.Id, "dev-2"));
            await s.Agents.InsertAsync(NewAgent(b.Id, "dev-1"));
            return 0;
        });
        return (store, a, b);
    }

    private static Task<int> UpsertAsync(ITeamStore store, string project, string agent, DateTimeOffset life,
        IReadOnlyList<RunnerTurnDto> turns, int keep) =>
        store.WriteAsync(async s =>
        {
            await s.RunnerLog.UpsertTurnsAsync(project, agent, life, turns, keep);
            return 0;
        });

    private static RunnerLogLineDto Line(string text, int? turn = 1, RunnerLogKind kind = RunnerLogKind.Cli) =>
        new() { At = T0, Turn = turn, Kind = kind, Text = text };

    [Fact]
    public async Task Runner_log_lines_get_increasing_seq_per_agent_and_read_after_a_seq()
    {
        var (store, a, b) = await WithAgentsAsync();
        var first = await store.WriteAsync(s => s.RunnerLog.AppendLinesAsync(a.Id, "dev-1", [Line("one"), Line("two", null, RunnerLogKind.Runner)], 2000));
        await store.WriteAsync(s => s.RunnerLog.AppendLinesAsync(a.Id, "dev-1", [Line("three")], 2000));
        await store.WriteAsync(s => s.RunnerLog.AppendLinesAsync(a.Id, "dev-2", [Line("other agent")], 2000));
        await store.WriteAsync(s => s.RunnerLog.AppendLinesAsync(b.Id, "dev-1", [Line("other project")], 2000));

        Assert.Equal([1L, 2L], first.Select(l => l.Seq));
        var all = await store.ReadAsync(s => s.RunnerLog.ListLinesAsync(a.Id, "dev-1", 0, 100));
        Assert.Equal(["one", "two", "three"], all.Select(l => l.Text));
        Assert.Equal([1L, 2L, 3L], all.Select(l => l.Seq));
        Assert.Null(all[1].Turn);
        Assert.Equal(RunnerLogKind.Runner, all[1].Kind);
        Assert.Equal(T0, all[0].At);
        Assert.Equal(["three"], (await store.ReadAsync(s => s.RunnerLog.ListLinesAsync(a.Id, "dev-1", 2, 100))).Select(l => l.Text));
        Assert.Equal(["one"], (await store.ReadAsync(s => s.RunnerLog.ListLinesAsync(a.Id, "dev-1", 0, 1))).Select(l => l.Text));
        Assert.Equal(["other agent"], (await store.ReadAsync(s => s.RunnerLog.ListLinesAsync(a.Id, "dev-2", 0, 100))).Select(l => l.Text));
    }

    [Fact]
    public async Task Runner_log_keeps_only_the_newest_lines_and_seq_is_never_reused()
    {
        var (store, a, _) = await WithAgentsAsync();
        await store.WriteAsync(s => s.RunnerLog.AppendLinesAsync(a.Id, "dev-1", [Line("1"), Line("2"), Line("3")], 3));
        await store.WriteAsync(s => s.RunnerLog.AppendLinesAsync(a.Id, "dev-1", [Line("4"), Line("5")], 3));

        var kept = await store.ReadAsync(s => s.RunnerLog.ListLinesAsync(a.Id, "dev-1", 0, 100));

        Assert.Equal(["3", "4", "5"], kept.Select(l => l.Text));
        Assert.Equal([3L, 4L, 5L], kept.Select(l => l.Seq));
        var more = await store.WriteAsync(s => s.RunnerLog.AppendLinesAsync(a.Id, "dev-1", [Line("6")], 3));
        Assert.Equal(6L, more[0].Seq);
    }

    [Fact]
    public async Task Runner_turns_are_replaced_by_key_listed_newest_first_and_capped()
    {
        var (store, a, _) = await WithAgentsAsync();
        var life1 = T0;
        var life2 = T0.AddHours(1);
        RunnerTurnDto Turn(int n, DateTimeOffset startedAt, string? outcome = null, DateTimeOffset? ended = null) =>
            new() { Turn = n, StartedAt = startedAt, EndedAt = ended, Outcome = outcome, ExitCode = outcome is null ? null : 0, CostUsd = outcome is null ? null : 0.125m };
        await UpsertAsync(store, a.Id, "dev-1", life1, [Turn(1, T0.AddMinutes(1)), Turn(2, T0.AddMinutes(2))], 50);
        await UpsertAsync(store, a.Id, "dev-1", life1, [Turn(2, T0.AddMinutes(2), "ok", T0.AddMinutes(3))], 50);
        await UpsertAsync(store, a.Id, "dev-1", life2, [Turn(1, T0.AddHours(1).AddMinutes(1))], 50);

        var turns = await store.ReadAsync(s => s.RunnerLog.ListTurnsAsync(a.Id, "dev-1", 50));

        Assert.Equal([(life2, 1), (life1, 2), (life1, 1)], turns.Select(t => (t.RunnerStartedAt!.Value, t.Turn)));
        Assert.Equal("ok", turns[1].Outcome);
        Assert.Equal(0.125m, turns[1].CostUsd);
        Assert.Equal(T0.AddMinutes(3), turns[1].EndedAt);
        Assert.Null(turns[2].Outcome);

        await UpsertAsync(store, a.Id, "dev-1", life2, [Turn(2, T0.AddHours(2))], 2);
        Assert.Equal([(life2, 2), (life2, 1)],
            (await store.ReadAsync(s => s.RunnerLog.ListTurnsAsync(a.Id, "dev-1", 50))).Select(t => (t.RunnerStartedAt!.Value, t.Turn)));
    }

    [Fact]
    public async Task Runner_log_has_any_only_for_agents_that_uploaded()
    {
        var (store, a, _) = await WithAgentsAsync();
        await store.WriteAsync(s => s.RunnerLog.AppendLinesAsync(a.Id, "dev-1", [Line("x")], 10));
        await UpsertAsync(store, a.Id, "dev-2", T0, [new RunnerTurnDto { Turn = 1, StartedAt = T0 }], 10);

        Assert.True(await store.ReadAsync(s => s.RunnerLog.HasAnyAsync(a.Id, "dev-1")));
        Assert.True(await store.ReadAsync(s => s.RunnerLog.HasAnyAsync(a.Id, "dev-2")));
        Assert.False(await store.ReadAsync(s => s.RunnerLog.HasAnyAsync(a.Id, "nobody")));
    }

    // ---------- Task ----------

    private BoardTask NewTask(string projectId, int number, string? assignee = null) =>
        new(Id(), projectId, number, "Title " + number, "desc", TaskState.Todo, null, assignee, "default", "lead",
            [], [], "42", "https://github.com/x/y/issues/42", 1, T0, T0);

    [Fact]
    public async Task Task_numbers_are_per_project_and_progressive()
    {
        var (store, a, b) = await TwoProjectsAsync();
        Assert.Equal(1, await store.ReadAsync(s => s.Tasks.NextNumberAsync(a.Id)));
        await store.WriteAsync(async s => { await s.Tasks.InsertAsync(NewTask(a.Id, 1)); return 0; });
        Assert.Equal(2, await store.ReadAsync(s => s.Tasks.NextNumberAsync(a.Id)));
        Assert.Equal(1, await store.ReadAsync(s => s.Tasks.NextNumberAsync(b.Id)));
    }

    [Fact]
    public async Task Task_update_uses_optimistic_version()
    {
        var (store, a, _) = await TwoProjectsAsync();
        var task = NewTask(a.Id, 1);
        await store.WriteAsync(async s => { await s.Tasks.InsertAsync(task); return 0; });

        var ok = await store.WriteAsync(s => s.Tasks.UpdateAsync(task with { Assignee = "dev-1", Version = 2 }, expectedVersion: 1));
        var stale = await store.WriteAsync(s => s.Tasks.UpdateAsync(task with { Assignee = "tester", Version = 2 }, expectedVersion: 1));

        Assert.True(ok);
        Assert.False(stale);
        var got = (await store.ReadAsync(s => s.Tasks.GetByNumberAsync(a.Id, 1)))!;
        Assert.Equal("dev-1", got.Assignee);
        Assert.Equal(2, got.Version);
        Assert.Equal("42", got.ExternalId);
    }

    [Fact]
    public async Task Task_list_filters_and_history()
    {
        var (store, a, _) = await TwoProjectsAsync();
        var t1 = NewTask(a.Id, 1, "dev-1");
        var t2 = NewTask(a.Id, 2) with { Status = TaskState.Doing, DependsOn = [t1.Id] };
        await store.WriteAsync(async s =>
        {
            await s.Tasks.InsertAsync(t1);
            await s.Tasks.InsertAsync(t2);
            await s.Tasks.AddHistoryAsync(new TaskHistoryEntry(a.Id, t1.Id, T0, "lead", null, TaskState.Todo, "dev-1", null));
            await s.Tasks.AddHistoryAsync(new TaskHistoryEntry(a.Id, t1.Id, T0.AddMinutes(1), "dev-1", TaskState.Todo, TaskState.Doing, "dev-1", "starting"));
            return 0;
        });

        Assert.Equal(t1.Id, Assert.Single(await store.ReadAsync(s => s.Tasks.ListAsync(a.Id, new TaskFilter(Assignee: "dev-1")))).Id);
        Assert.Equal(t2.Id, Assert.Single(await store.ReadAsync(s => s.Tasks.ListAsync(a.Id, new TaskFilter(Status: TaskState.Doing)))).Id);
        Assert.Equal([t1.Id], (await store.ReadAsync(s => s.Tasks.GetAsync(a.Id, t2.Id)))!.DependsOn);
        var history = await store.ReadAsync(s => s.Tasks.ListHistoryAsync(a.Id, t1.Id));
        Assert.Equal([TaskState.Todo, TaskState.Doing], history.Select(h => h.ToStatus));
        Assert.Equal("starting", history[1].Reason);
    }

    [Fact]
    public async Task Task_last_status_changes_skip_entries_that_keep_the_status()
    {
        var (store, a, b) = await TwoProjectsAsync();
        var t1 = NewTask(a.Id, 1);
        var t2 = NewTask(a.Id, 2);
        var other = NewTask(b.Id, 1);
        await store.WriteAsync(async s =>
        {
            await s.Tasks.InsertAsync(t1);
            await s.Tasks.InsertAsync(t2);
            await s.Tasks.InsertAsync(other);
            await s.Tasks.AddHistoryAsync(new TaskHistoryEntry(a.Id, t1.Id, T0, "lead", null, TaskState.Todo, null, null));
            await s.Tasks.AddHistoryAsync(new TaskHistoryEntry(a.Id, t1.Id, T0.AddMinutes(1), "dev-1", TaskState.Todo, TaskState.Doing, "dev-1", null));
            await s.Tasks.AddHistoryAsync(new TaskHistoryEntry(a.Id, t1.Id, T0.AddMinutes(2), "dev-1", TaskState.Doing, TaskState.Blocked, "dev-1", "API missing"));
            await s.Tasks.AddHistoryAsync(new TaskHistoryEntry(a.Id, t1.Id, T0.AddMinutes(3), "lead", TaskState.Blocked, TaskState.Blocked, "tester", null));
            await s.Tasks.AddHistoryAsync(new TaskHistoryEntry(a.Id, t2.Id, T0, "lead", null, TaskState.Todo, null, null));
            await s.Tasks.AddHistoryAsync(new TaskHistoryEntry(b.Id, other.Id, T0, "lead", null, TaskState.Todo, null, null));
            return 0;
        });

        var last = await store.ReadAsync(s => s.Tasks.ListLastStatusChangesAsync(a.Id));

        Assert.Equal(2, last.Count);
        Assert.Equal(T0.AddMinutes(2), last[t1.Id].At);
        Assert.Equal(TaskState.Blocked, last[t1.Id].ToStatus);
        Assert.Equal("API missing", last[t1.Id].Reason);
        Assert.Equal(T0, last[t2.Id].At);
    }

    // ---------- Task comments ----------

    [Fact]
    public async Task Comments_are_listed_per_task_in_id_order_and_scoped_by_project()
    {
        var (store, a, b) = await TwoProjectsAsync();
        var t1 = NewTask(a.Id, 1);
        var t2 = NewTask(a.Id, 2);
        var other = NewTask(b.Id, 1) with { Id = t1.Id };
        var c1 = new TaskComment(a.Id, Id(), t1.Id, "human", "first", Id(), T0);
        var c2 = new TaskComment(a.Id, Id(), t1.Id, "dev-1", "second", null, T0.AddMinutes(1));
        var c3 = new TaskComment(a.Id, Id(), t2.Id, "dev-1", "elsewhere", null, T0);
        var c4 = new TaskComment(b.Id, Id(), other.Id, "x", "other project", null, T0);
        await store.WriteAsync(async s =>
        {
            await s.Tasks.InsertAsync(t1);
            await s.Tasks.InsertAsync(t2);
            await s.Tasks.InsertAsync(other);
            // inserted out of order: listing follows the id
            await s.Comments.InsertAsync(c2);
            await s.Comments.InsertAsync(c1);
            await s.Comments.InsertAsync(c3);
            await s.Comments.InsertAsync(c4);
            return 0;
        });

        var list = await store.ReadAsync(s => s.Comments.ListAsync(a.Id, t1.Id));

        Assert.Equal([c1, c2], list);
        Assert.Equal([c4], await store.ReadAsync(s => s.Comments.ListAsync(b.Id, other.Id)));
        Assert.Empty(await store.ReadAsync(s => s.Comments.ListAsync(a.Id, "nope")));
    }

    [Fact]
    public async Task Comment_counts_are_grouped_by_task_and_scoped_by_project()
    {
        var (store, a, b) = await TwoProjectsAsync();
        var t1 = NewTask(a.Id, 1);
        var t2 = NewTask(a.Id, 2);
        var t3 = NewTask(a.Id, 3);
        var other = NewTask(b.Id, 1) with { Id = t1.Id };
        await store.WriteAsync(async s =>
        {
            foreach (var t in new[] { t1, t2, t3, other })
            {
                await s.Tasks.InsertAsync(t);
            }
            await s.Comments.InsertAsync(new TaskComment(a.Id, Id(), t1.Id, "human", "one", null, T0));
            await s.Comments.InsertAsync(new TaskComment(a.Id, Id(), t1.Id, "dev-1", "two", null, T0));
            await s.Comments.InsertAsync(new TaskComment(a.Id, Id(), t1.Id, "human", "three", null, T0));
            await s.Comments.InsertAsync(new TaskComment(a.Id, Id(), t2.Id, "dev-1", "four", null, T0));
            await s.Comments.InsertAsync(new TaskComment(b.Id, Id(), other.Id, "x", "other project", null, T0));
            return 0;
        });

        var counts = await store.ReadAsync(s => s.Comments.CountByTaskAsync(a.Id));

        Assert.Equal(2, counts.Count); // tasks without comments are left out
        Assert.Equal(3, counts[t1.Id]);
        Assert.Equal(1, counts[t2.Id]);
        Assert.Equal(1, (await store.ReadAsync(s => s.Comments.CountByTaskAsync(b.Id)))[other.Id]);
    }

    // ---------- Contracts ----------

    [Fact]
    public async Task Contracts_versions_and_subscribers()
    {
        var (store, a, b) = await TwoProjectsAsync();
        await store.WriteAsync(async s =>
        {
            await s.Contracts.InsertAsync(new Contract(a.Id, "auth-lib", "dev-1", "Auth", 1, T0));
            await s.Contracts.InsertVersionAsync(new ContractVersion(a.Id, "auth-lib", 1, "v1 content", null, "dev-1", T0));
            await s.Contracts.InsertVersionAsync(new ContractVersion(a.Id, "auth-lib", 2, "v2 content", "breaking", "dev-1", T0.AddHours(1)));
            await s.Contracts.UpdateAsync(new Contract(a.Id, "auth-lib", "dev-1", "Auth", 2, T0));
            await s.Contracts.SubscribeAsync(a.Id, "auth-lib", "tester", T0);
            await s.Contracts.SubscribeAsync(a.Id, "auth-lib", "tester", T0);
            await s.Contracts.SubscribeAsync(a.Id, "auth-lib", "fe-1", T0);
            await s.Contracts.UnsubscribeAsync(a.Id, "auth-lib", "fe-1");
            return 0;
        });

        Assert.Equal(2, (await store.ReadAsync(s => s.Contracts.GetAsync(a.Id, "auth-lib")))!.LatestVersion);
        Assert.Equal("v1 content", (await store.ReadAsync(s => s.Contracts.GetVersionAsync(a.Id, "auth-lib", 1)))!.Content);
        Assert.Equal("breaking", (await store.ReadAsync(s => s.Contracts.GetVersionAsync(a.Id, "auth-lib", 2)))!.Summary);
        Assert.Equal(["tester"], await store.ReadAsync(s => s.Contracts.ListSubscribersAsync(a.Id, "auth-lib")));
        Assert.Null(await store.ReadAsync(s => s.Contracts.GetAsync(b.Id, "auth-lib")));
        Assert.Single(await store.ReadAsync(s => s.Contracts.ListAsync(a.Id)));
    }

    // ---------- Reservations ----------

    [Fact]
    public async Task Reservations_active_filter()
    {
        var (store, a, _) = await TwoProjectsAsync();
        var active = new FileReservation(Id(), a.Id, "dev-1", ["src/auth/**"], "login", T0.AddHours(2), null, T0);
        var expired = new FileReservation(Id(), a.Id, "dev-2", ["docs/**"], null, T0.AddMinutes(-1), null, T0.AddHours(-1));
        var released = new FileReservation(Id(), a.Id, "dev-3", ["x/**"], null, T0.AddHours(2), null, T0);
        await store.WriteAsync(async s =>
        {
            await s.Reservations.InsertAsync(active);
            await s.Reservations.InsertAsync(expired);
            await s.Reservations.InsertAsync(released);
            await s.Reservations.UpdateAsync(released with { ReleasedAt = T0.AddMinutes(1) });
            return 0;
        });

        var list = await store.ReadAsync(s => s.Reservations.ListActiveAsync(a.Id, T0.AddMinutes(5)));
        Assert.Equal(active.Id, Assert.Single(list).Id);
        Assert.Equal(["src/auth/**"], list[0].Patterns);
        Assert.NotNull((await store.ReadAsync(s => s.Reservations.GetAsync(a.Id, released.Id)))!.ReleasedAt);
    }

    // ---------- Permissions (010) ----------

    [Fact]
    public async Task Permissions_round_trip_and_list_by_team_agent_and_open()
    {
        var (store, a, b) = await TwoProjectsAsync();
        Permission New(string project, string agent, string team) => new(project, Id(), agent, team, "Bash", "tool \"Bash\", input x=\"é\"", "push",
            "category push", "T-1 Login", PermissionState.Lead, 5, 30, 15, "run-1", T0) { LeadUntil = T0.AddMinutes(5) };
        var first = New(a.Id, "dev-1", "default");
        var second = New(a.Id, "dev-2", "backend");
        var other = New(b.Id, "dev-1", "default");
        var closed = second with
        {
            State = PermissionState.Denied, UndoUntil = T0.AddMinutes(1), HumanUntil = T0.AddMinutes(2), QuestionId = "q", Message = "no", ClosedAt = T0.AddMinutes(3),
            Answers = [new PermissionAnswerDto("tl@backend", PermissionVerdict.Deny, "not needed", T0.AddMinutes(3))],
        };
        await store.WriteAsync(async s =>
        {
            await s.Permissions.InsertAsync(first);
            await s.Permissions.InsertAsync(second);
            await s.Permissions.InsertAsync(other);
            await s.Permissions.UpdateAsync(closed);
            return 0;
        });

        var read = await store.ReadAsync(s => s.Permissions.GetAsync(a.Id, closed.Id));
        Assert.Equal(closed with { Answers = [] }, read! with { Answers = [] });
        Assert.Equal(closed.Answers, read.Answers);
        Assert.Null(await store.ReadAsync(s => s.Permissions.GetAsync(b.Id, closed.Id)));
        Assert.Equal([second.Id, first.Id], (await store.ReadAsync(s => s.Permissions.ListAsync(a.Id, false, null, null, 10))).Select(p => p.Id));
        Assert.Equal([second.Id], (await store.ReadAsync(s => s.Permissions.ListAsync(a.Id, false, null, null, 1))).Select(p => p.Id));
        Assert.Equal([first.Id], (await store.ReadAsync(s => s.Permissions.ListAsync(a.Id, true, null, null, 10))).Select(p => p.Id));
        Assert.Equal([second.Id], (await store.ReadAsync(s => s.Permissions.ListAsync(a.Id, false, "backend", null, 10))).Select(p => p.Id));
        Assert.Equal([first.Id], (await store.ReadAsync(s => s.Permissions.ListAsync(a.Id, false, null, "dev-1", 10))).Select(p => p.Id));
        Assert.Equal([first.Id, other.Id], (await store.ReadAsync(s => s.Permissions.ListOpenAsync())).Select(p => p.Id));
    }

    // ---------- Events ----------

    [Fact]
    public async Task Events_are_listed_after_cursor_in_order()
    {
        var (store, a, b) = await TwoProjectsAsync();
        var e1 = new TeamEvent(Id(), a.Id, T0, "human", EventKinds.ProjectInitialized, a.Id, null);
        var e2 = new TeamEvent(Id(), a.Id, T0, "dev-1", EventKinds.AgentJoined, "dev-1", """{"role":"dev"}""");
        var e3 = new TeamEvent(Id(), b.Id, T0, "x", EventKinds.AgentJoined, "x", null);
        await store.WriteAsync(async s =>
        {
            await s.Events.InsertAsync(e1);
            await s.Events.InsertAsync(e2);
            await s.Events.InsertAsync(e3);
            return 0;
        });

        Assert.Equal([e1.Id, e2.Id], (await store.ReadAsync(s => s.Events.ListAsync(a.Id, null, 100))).Select(e => e.Id));
        var after = await store.ReadAsync(s => s.Events.ListAsync(a.Id, e1.Id, 100));
        Assert.Equal("""{"role":"dev"}""", Assert.Single(after).DataJson);
        Assert.Single(await store.ReadAsync(s => s.Events.ListAsync(a.Id, null, 1)));
        Assert.Equal(e2.Id, await store.ReadAsync(s => s.Events.LastIdAsync(a.Id)));
        Assert.Equal(e3.Id, await store.ReadAsync(s => s.Events.LastIdAsync(b.Id)));
        Assert.Null(await store.ReadAsync(s => s.Events.LastIdAsync("01JDQ000000000000000000000")));
    }

    // ---------- Transactions ----------

    [Fact]
    public async Task Failed_write_applies_nothing()
    {
        var (store, a, _) = await TwoProjectsAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.WriteAsync<int>(async s =>
        {
            await s.Agents.InsertAsync(NewAgent(a.Id, "ghost"));
            await s.Messages.InsertAsync(NewMessage(a.Id, "ghost@default", ["tester"]));
            throw new InvalidOperationException("boom");
        }));

        Assert.Null(await store.ReadAsync(s => s.Agents.GetAsync(a.Id, "ghost")));
        Assert.Equal(0, await store.ReadAsync(s => s.Messages.CountUnackedAsync(a.Id, "tester")));
    }

    [Fact]
    public async Task Concurrent_writes_are_serialized()
    {
        var (store, a, _) = await TwoProjectsAsync();
        // 50 concurrent "read the next number and insert" writes: no duplicate number.
        await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => store.WriteAsync(async s =>
        {
            var n = await s.Tasks.NextNumberAsync(a.Id);
            await s.Tasks.InsertAsync(NewTask(a.Id, n));
            return n;
        })));

        var numbers = (await store.ReadAsync(s => s.Tasks.ListAsync(a.Id, new TaskFilter()))).Select(t => t.Number).ToList();
        Assert.Equal(Enumerable.Range(1, 50), numbers.Order());
    }
}
