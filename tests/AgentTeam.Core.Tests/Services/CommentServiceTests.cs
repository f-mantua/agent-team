using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Services;

namespace AgentTeam.Core.Tests.Services;

/// <summary>Task comments (data-model.md TaskComment and "Comment delivery", protocol 1.1 §5a).</summary>
public class CommentServiceTests
{
    // tl leads the default team; T-1 "Login" is assigned to dev-1.
    private static async Task<Team1> TeamWithTaskAsync(CoreHarness? h = null)
    {
        var members = new[] { ("tl", "lead", "default"), ("dev-1", "dev", "default"), ("tester", "tester", "default") };
        var t = h is null ? await Team1.CreateAsync(members) : await Team1.CreateAsync(h, members);
        await t.Core.Teams.SetLeadAsync(t["human"], "default", "tl");
        await t.Core.Tasks.CreateAsync(t["tl"], new CreateTaskRequest { Title = "Login", Assignee = "dev-1" });
        await AckAllAsync(t, "dev-1", "tl", "human");
        return t;
    }

    private static async Task AckAllAsync(Team1 t, params string[] agents)
    {
        foreach (var a in agents)
        {
            await t.Core.Messaging.InboxAsync(t[a], ack: true);
        }
    }

    private static Task<TaskCommentDto> CommentAsync(Team1 t, string who, string task, string body) =>
        t.Core.Comments.AddAsync(t[who], task, new AddCommentRequest { Body = body });

    // ---------- AddAsync (T034) ----------

    [Fact]
    public async Task Human_comment_is_stored_and_delivered_to_assignee_and_lead_as_one_comment_message()
    {
        var t = await TeamWithTaskAsync();

        var comment = await CommentAsync(t, "human", "T-1", "  please cover the empty ISBN case  ");

        Assert.Equal("T-1", comment.TaskNumber);
        Assert.Equal("human", comment.Author);
        Assert.Equal("please cover the empty ISBN case", comment.Body);
        Assert.Equal(t.H.Time.GetUtcNow(), comment.CreatedAt);
        Assert.Equal(["dev-1@default", "tl@default"], comment.Recipients);
        Assert.NotNull(comment.MessageId);

        foreach (var agent in new[] { "dev-1", "tl" })
        {
            var msg = Assert.Single(await t.Core.Messaging.InboxAsync(t[agent]));
            Assert.Equal(comment.MessageId, msg.Id);
            Assert.Equal(MessageType.Comment, msg.Type);
            Assert.Equal("human", msg.From);
            Assert.Equal("task-T-1", msg.Thread);
            Assert.Equal("[T-1 Login] please cover the empty ISBN case", msg.Body);
            Assert.Equal(Priority.Normal, msg.Priority);
            Assert.Equal(Protocol.Version, msg.ProtocolVersion);
            var r = Assert.Single(msg.Refs);
            Assert.Equal(RefKind.Task, r.Kind);
            Assert.Equal("T-1", r.Value);
        }
        Assert.Empty(await t.Core.Messaging.InboxAsync(t["human"]));
        Assert.Empty(await t.Core.Messaging.InboxAsync(t["tester"]));

        var events = await t.Core.Events.ListAsync(t.ProjectId, null, 1000);
        var commented = Assert.Single(events, e => e.Kind == EventKinds.TaskCommented);
        Assert.Equal(comment.TaskId, commented.SubjectId);
        Assert.Equal("human", commented.Actor);
        Assert.Equal(comment.TaskId, commented.Data!["taskId"]!.GetValue<string>());
        Assert.Equal("T-1", commented.Data["number"]!.GetValue<string>());
        Assert.Equal(comment.Id, commented.Data["commentId"]!.GetValue<string>());
        Assert.Equal(comment.MessageId, commented.Data["messageId"]!.GetValue<string>());
        Assert.Equal("human", commented.Data["author"]!.GetValue<string>());
        Assert.Contains(events, e => e.Kind == EventKinds.MessageSent && e.SubjectId == comment.MessageId);
    }

    [Fact]
    public async Task Reply_reaches_lead_and_earlier_commenters_but_not_its_author()
    {
        var t = await TeamWithTaskAsync();
        await CommentAsync(t, "human", "T-1", "cover empty ISBN");
        await CommentAsync(t, "tester", "T-1", "I will test it");
        await AckAllAsync(t, "dev-1", "tl", "human", "tester");

        var reply = await CommentAsync(t, "dev-1", "T-1", "done, see branch feat/isbn");

        Assert.Equal(["tl@default", "human", "tester@default"], reply.Recipients);
        Assert.Empty(await t.Core.Messaging.InboxAsync(t["dev-1"]));
        foreach (var agent in new[] { "tl", "human", "tester" })
        {
            Assert.Equal(reply.MessageId, Assert.Single(await t.Core.Messaging.InboxAsync(t[agent])).Id);
        }
    }

    [Fact]
    public async Task Lead_commenting_on_its_own_task_does_not_receive_its_comment()
    {
        var t = await TeamWithTaskAsync();
        await t.Core.Tasks.AssignAsync(t["human"], "T-1", "tl");
        await AckAllAsync(t, "tl");

        var comment = await CommentAsync(t, "tl", "T-1", "note to self");

        Assert.Equal(["human"], comment.Recipients); // nobody else concerned: the human
        Assert.Empty(await t.Core.Messaging.InboxAsync(t["tl"]));
        Assert.Single(await t.Core.Messaging.InboxAsync(t["human"]));
    }

    [Fact]
    public async Task Agent_comment_on_a_task_without_assignee_or_lead_goes_to_the_human()
    {
        var t = await Team1.CreateAsync(("dev-1", "dev", "default"));
        await t.Core.Tasks.CreateAsync(t["human"], new CreateTaskRequest { Title = "Login" });

        var comment = await CommentAsync(t, "dev-1", "T-1", "is this still needed?");

        Assert.Equal(["human"], comment.Recipients);
        var msg = Assert.Single(await t.Core.Messaging.InboxAsync(t["human"]));
        Assert.Equal(MessageType.Comment, msg.Type);
        Assert.Equal("dev-1@default", msg.From);
    }

    [Fact]
    public async Task Human_commenting_alone_stores_the_comment_without_a_message()
    {
        var t = await Team1.CreateAsync(("dev-1", "dev", "default"));
        var task = await t.Core.Tasks.CreateAsync(t["human"], new CreateTaskRequest { Title = "Login" });
        var before = (await t.Core.Events.ListAsync(t.ProjectId, null, 1000)).Count;

        var comment = await CommentAsync(t, "human", "T-1", "reminder for later");

        Assert.Null(comment.MessageId);
        Assert.Empty(comment.Recipients);
        Assert.Empty(await t.Core.Messaging.InboxAsync(t["human"]));
        Assert.Empty(await t.Core.Messaging.InboxAsync(t["dev-1"]));
        var events = (await t.Core.Events.ListAsync(t.ProjectId, null, 1000)).Skip(before).ToList();
        var e = Assert.Single(events);
        Assert.Equal(EventKinds.TaskCommented, e.Kind);
        Assert.Null(e.Data!["messageId"]);
        Assert.Equal(task.Id, Assert.Single(await t.Core.Comments.ListAsync(t["human"], "T-1")).TaskId);
    }

    [Fact]
    public async Task Waiting_assignee_is_woken_up_by_the_comment()
    {
        var t = await TeamWithTaskAsync();
        var wait = t.Core.Messaging.WaitAsync(t["dev-1"], TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        var comment = await CommentAsync(t, "human", "T-1", "please hurry");

        var woken = Assert.Single(await wait.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Equal(comment.MessageId, woken.Id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Empty_comment_is_a_validation_error(string body)
    {
        var t = await TeamWithTaskAsync();

        var ex = await Assert.ThrowsAsync<TeamException>(() => CommentAsync(t, "human", "T-1", body));

        Assert.Equal(ErrorCodes.ValidationError, ex.Code);
        Assert.Empty(await t.Core.Comments.ListAsync(t["human"], "T-1"));
    }

    [Fact]
    public async Task Comment_size_limit_is_the_message_body_limit()
    {
        var t = await TeamWithTaskAsync();

        var ex = await Assert.ThrowsAsync<TeamException>(() =>
            CommentAsync(t, "human", "T-1", new string('x', MessageRules.MaxBodyBytes + 1)));
        Assert.Equal(ErrorCodes.MessageTooLarge, ex.Code);
        Assert.Empty(await t.Core.Comments.ListAsync(t["human"], "T-1"));

        // Exactly at the limit is accepted, although the delivered message also carries the "[T-1 Login] " prefix.
        var max = await CommentAsync(t, "human", "T-1", new string('x', MessageRules.MaxBodyBytes));
        Assert.Equal(MessageRules.MaxBodyBytes, max.Body.Length);
    }

    [Fact]
    public async Task Unknown_task_is_task_not_found()
    {
        var t = await TeamWithTaskAsync();

        var ex = await Assert.ThrowsAsync<TeamException>(() => CommentAsync(t, "human", "T-99", "hello"));

        Assert.Equal(ErrorCodes.TaskNotFound, ex.Code);
        Assert.Equal(ErrorCodes.TaskNotFound,
            (await Assert.ThrowsAsync<TeamException>(() => t.Core.Comments.ListAsync(t["human"], "T-99"))).Code);
    }

    [Fact]
    public async Task A_failing_write_stores_neither_comment_nor_message()
    {
        FailingStore? failing = null;
        var h = new CoreHarness(inner => failing = new FailingStore(inner));
        var t = await TeamWithTaskAsync(h);
        var eventsBefore = (await t.Core.Events.ListAsync(t.ProjectId, null, 1000)).Count;
        failing!.FailOnEventKind = EventKinds.TaskCommented;

        await Assert.ThrowsAsync<InvalidOperationException>(() => CommentAsync(t, "human", "T-1", "lost"));

        failing.FailOnEventKind = null;
        Assert.Empty(await t.Core.Comments.ListAsync(t["human"], "T-1"));
        Assert.Empty(await t.Core.Messaging.InboxAsync(t["dev-1"]));
        Assert.Empty(await t.Core.Messaging.InboxAsync(t["tl"]));
        Assert.Equal(eventsBefore, (await t.Core.Events.ListAsync(t.ProjectId, null, 1000)).Count);
    }

    // ---------- ListAsync (T035) ----------

    [Fact]
    public async Task List_is_chronological_and_accepts_number_or_id()
    {
        var t = await TeamWithTaskAsync();
        var task = await t.Core.Tasks.GetAsync(t["human"], "T-1");
        await CommentAsync(t, "human", "T-1", "first");
        t.H.Time.Advance(TimeSpan.FromMinutes(1));
        await CommentAsync(t, "dev-1", task.Id, "second");
        t.H.Time.Advance(TimeSpan.FromMinutes(1));
        await CommentAsync(t, "tl", "t-1", "third");
        await t.Core.Tasks.CreateAsync(t["tl"], new CreateTaskRequest { Title = "Other" });
        await CommentAsync(t, "tl", "T-2", "elsewhere");

        var byNumber = await t.Core.Comments.ListAsync(t["tester"], "T-1");
        var byId = await t.Core.Comments.ListAsync(t["dev-1"], task.Id);

        Assert.Equal(["first", "second", "third"], byNumber.Select(c => c.Body));
        Assert.Equal(["human", "dev-1", "tl"], byNumber.Select(c => c.Author));
        Assert.True(byNumber[0].CreatedAt < byNumber[1].CreatedAt);
        Assert.All(byNumber, c => Assert.Equal("T-1", c.TaskNumber));
        Assert.Equal(byNumber.Select(c => c.Id), byId.Select(c => c.Id));
        Assert.Equal(["dev-1@default", "tl@default"], byNumber[0].Recipients);
    }

    [Fact]
    public void Comments_are_immutable_no_update_or_delete_operation()
    {
        var mutators = typeof(CommentService).GetMethods()
            .Concat(typeof(ICommentRepository).GetMethods())
            .Select(m => m.Name)
            .Where(n => n.Contains("Update", StringComparison.Ordinal) || n.Contains("Delete", StringComparison.Ordinal)
                || n.Contains("Edit", StringComparison.Ordinal) || n.Contains("Remove", StringComparison.Ordinal));

        Assert.Empty(mutators);
    }

    /// <summary>Delegates to the inner store; makes a write fail when it records an event of the given kind.</summary>
    private sealed class FailingStore(ITeamStore inner) : ITeamStore
    {
        public string? FailOnEventKind { get; set; }

        public Task<T> ReadAsync<T>(Func<IStoreSession, Task<T>> work, CancellationToken ct = default) => inner.ReadAsync(work, ct);

        public Task<T> WriteAsync<T>(Func<IStoreSession, Task<T>> work, CancellationToken ct = default) =>
            inner.WriteAsync(s => work(new Session(s, this)), ct);

        private sealed class Session(IStoreSession s, FailingStore owner) : IStoreSession, IEventRepository
        {
            public ISessionRepository Sessions => s.Sessions;
            public IAdmissionRepository Admission => s.Admission;
            public IProjectRepository Projects => s.Projects;
            public ITeamRepository Teams => s.Teams;
            public IAgentRepository Agents => s.Agents;
            public IMessageRepository Messages => s.Messages;
            public IQuestionRepository Questions => s.Questions;
            public ITaskRepository Tasks => s.Tasks;
            public IContractRepository Contracts => s.Contracts;
            public IReservationRepository Reservations => s.Reservations;
            public ICommentRepository Comments => s.Comments;
            public IUsageRepository Usage => s.Usage;
            public IRunnerLogRepository RunnerLog => s.RunnerLog;
            public IPermissionRepository Permissions => s.Permissions;
            public IPullRequestRepository PullRequests => s.PullRequests;
            public IEventRepository Events => this;

            public Task InsertAsync(TeamEvent teamEvent) =>
                teamEvent.Kind == owner.FailOnEventKind
                    ? throw new InvalidOperationException("injected failure")
                    : s.Events.InsertAsync(teamEvent);

            public Task<IReadOnlyList<TeamEvent>> ListAsync(string projectId, string? afterId, int limit) =>
                s.Events.ListAsync(projectId, afterId, limit);

            public Task<string?> LastIdAsync(string projectId) => s.Events.LastIdAsync(projectId);
        }
    }
}
