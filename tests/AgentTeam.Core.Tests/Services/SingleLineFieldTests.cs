using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests.Services;

/// <summary>
/// T-18 (protocol §2a): single-line fields refuse line breaks and control characters with a validation_error naming the
/// field; multi-line text (message body, task description, contract description) stays allowed.
/// </summary>
public class SingleLineFieldTests
{
    /// <summary>LF, CR, tab, NUL, ESC, DEL, NEL, CSI, LINE SEPARATOR, PARAGRAPH SEPARATOR between "a" and "b".</summary>
    public static TheoryData<string> Breaking => [.. new[] { 0x0A, 0x0D, 0x09, 0x00, 0x1B, 0x7F, 0x85, 0x9B, 0x2028, 0x2029 }.Select(c => $"a{(char)c}b")];

    static async Task<string?> FieldOf(Func<Task> action)
    {
        var ex = await Assert.ThrowsAsync<TeamException>(action);
        Assert.Equal(ErrorCodes.ValidationError, ex.Code);
        return ex.Details?["field"]?.GetValue<string>();
    }

    static Task<Team1> TeamAsync() => Team1.CreateAsync(("dev-1", "dev", "default"));

    [Theory]
    [MemberData(nameof(Breaking))]
    public async Task Task_title_is_single_line(string bad)
    {
        var t = await TeamAsync();
        Assert.Equal("title", await FieldOf(() => t.Core.Tasks.CreateAsync(t["human"], new CreateTaskRequest { Title = bad })));
    }

    [Fact]
    public async Task Task_title_is_still_trimmed_before_the_check()
    {
        var t = await TeamAsync();
        var task = await t.Core.Tasks.CreateAsync(t["human"], new CreateTaskRequest { Title = "  Fix login\n" });
        Assert.Equal("Fix login", task.Title);
    }

    [Theory]
    [InlineData("externalId")]
    [InlineData("externalUrl")]
    [InlineData("refs.value")]
    [InlineData("refs.note")]
    public async Task Task_external_link_and_refs_are_single_line(string which)
    {
        var t = await TeamAsync();
        var bad = "x\ny";
        var request = which switch
        {
            "externalId" => new CreateTaskRequest { Title = "t", ExternalId = bad },
            "externalUrl" => new CreateTaskRequest { Title = "t", ExternalUrl = bad },
            "refs.value" => new CreateTaskRequest { Title = "t", Refs = [new RefDto { Kind = RefKind.Branch, Value = bad }] },
            _ => new CreateTaskRequest { Title = "t", Refs = [new RefDto { Kind = RefKind.Branch, Value = "b", Note = bad }] },
        };
        Assert.Equal(which.Split('.')[0], await FieldOf(() => t.Core.Tasks.CreateAsync(t["human"], request)));
    }

    [Fact]
    public async Task Task_description_stays_multi_line()
    {
        var t = await TeamAsync();
        var task = await t.Core.Tasks.CreateAsync(t["human"], new CreateTaskRequest { Title = "t", Description = "one\ntwo\n\tthree" });
        Assert.Equal("one\ntwo\n\tthree", task.Description);
    }

    [Theory]
    [MemberData(nameof(Breaking))]
    public async Task Status_reason_is_single_line(string bad)
    {
        var t = await TeamAsync();
        var task = await t.Core.Tasks.CreateAsync(t["human"], new CreateTaskRequest { Title = "t" });
        Assert.Equal("reason", await FieldOf(() =>
            t.Core.Tasks.UpdateStatusAsync(t["human"], task.Number, new UpdateTaskStatusRequest { Status = TaskState.Blocked, Reason = bad })));
    }

    [Theory]
    [MemberData(nameof(Breaking))]
    public async Task Contract_summary_is_single_line(string bad)
    {
        var t = await TeamAsync();
        Assert.Equal("summary", await FieldOf(() =>
            t.Core.Contracts.PublishAsync(t["dev-1"], "api", new PublishContractRequest { Content = "x", Summary = bad })));
    }

    [Fact]
    public async Task Contract_description_and_content_stay_multi_line()
    {
        var t = await TeamAsync();
        var v = await t.Core.Contracts.PublishAsync(t["dev-1"], "api",
            new PublishContractRequest { Content = "a\nb", Summary = "first", Description = "line 1\nline 2" });
        Assert.Equal("a\nb", v.Content);
    }

    [Theory]
    [MemberData(nameof(Breaking))]
    public async Task Reservation_reason_and_patterns_are_single_line(string bad)
    {
        var t = await TeamAsync();
        Assert.Equal("reason", await FieldOf(() =>
            t.Core.Reservations.ReserveAsync(t["dev-1"], new ReserveFilesRequest { Patterns = ["src/**"], Reason = bad })));
        Assert.Equal("patterns", await FieldOf(() =>
            t.Core.Reservations.ReserveAsync(t["dev-1"], new ReserveFilesRequest { Patterns = ["docs/**", "src/" + bad] })));
    }

    [Theory]
    [MemberData(nameof(Breaking))]
    public async Task Message_refs_and_idempotency_key_are_single_line(string bad)
    {
        var t = await TeamAsync();
        Assert.Equal("refs", await FieldOf(() => t.Core.Messaging.SendAsync(t["dev-1"], new SendMessageRequest
        {
            To = ["human"],
            Type = MessageType.Info,
            Body = "b",
            Refs = [new RefDto { Kind = RefKind.Commit, Value = bad }],
        })));
        Assert.Equal("refs", await FieldOf(() => t.Core.Messaging.SendAsync(t["dev-1"], new SendMessageRequest
        {
            To = ["human"],
            Type = MessageType.Info,
            Body = "b",
            Refs = [new RefDto { Kind = RefKind.Commit, Value = "abc", Note = bad }],
        })));
        Assert.Equal("idempotencyKey", await FieldOf(() => t.SendAsync("dev-1", "human", key: bad)));
    }

    [Fact]
    public async Task Message_body_stays_multi_line()
    {
        var t = await TeamAsync();
        var sent = await t.SendAsync("dev-1", "human", body: "one\n\ttwo\r\nthree");
        Assert.Equal("one\n\ttwo\r\nthree", sent.Message.Body);
    }

    [Theory]
    [MemberData(nameof(Breaking))]
    public async Task Project_root_path_is_single_line(string bad)
    {
        var h = new CoreHarness();
        Assert.Equal("rootPath", await FieldOf(() => h.Core.Projects.InitAsync(new InitProjectRequest { Name = "shop", RootPath = "/tmp/" + bad })));
    }
}
