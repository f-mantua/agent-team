using System.Text.Json;
using System.Text.Json.Nodes;
using AgentTeam.Contracts;

namespace AgentTeam.Core.Tests.Contracts;

/// <summary>007 T001 (specs/007-board-v2/contracts/rest-api.md): the protocol 1.2 DTOs, error codes and routes.</summary>
public class Protocol12ContractTests
{
    private static JsonObject Node<T>(T value) => JsonNode.Parse(JsonSerializer.Serialize(value, TeamJson.Options))!.AsObject();

    private static MessageDto Question(DateTimeOffset? expiresAt) => new()
    {
        Id = "01JDQ4M8ZKX3V2R7T9N5B6C1HE",
        ProjectId = "01JDQ3Y0A1B2C3D4E5F6G7H8J9",
        From = "dev-1@default",
        To = ["human"],
        Type = MessageType.Question,
        Thread = "perm-dev-1",
        Body = "{}",
        CreatedAt = new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero),
        ExpiresAt = expiresAt,
    };

    [Fact]
    public void A_message_carries_expiresAt_only_when_it_has_one()
    {
        Assert.Equal("2026-12-18T10:30:00+00:00", Node(Question(new DateTimeOffset(2026, 12, 18, 10, 30, 0, TimeSpan.Zero)))["expiresAt"]!.GetValue<string>());
        Assert.False(Node(Question(null)).ContainsKey("expiresAt"));
    }

    [Fact]
    public void A_send_request_may_carry_expiresAt()
    {
        var request = JsonSerializer.Deserialize<SendMessageRequest>(
            """{"to":["human"],"type":"question","body":"b","expiresAt":"2026-12-18T10:30:00Z"}""", TeamJson.Options)!;

        Assert.Equal(new DateTimeOffset(2026, 12, 18, 10, 30, 0, TimeSpan.Zero), request.ExpiresAt);
        Assert.Null(JsonSerializer.Deserialize<SendMessageRequest>("""{"to":["human"],"type":"info","body":"b"}""", TeamJson.Options)!.ExpiresAt);
    }

    [Fact]
    public void The_board_access_request_is_optional_and_the_answer_fields_are_omitted_without_an_answer_token()
    {
        var request = JsonSerializer.Deserialize<BoardAccessRequest>("""{"answer":true,"answerHours":8}""", TeamJson.Options)!;
        Assert.True(request.Answer);
        Assert.Equal(8, request.AnswerHours);
        Assert.False(new BoardAccessRequest().Answer);
        Assert.Null(new BoardAccessRequest().AnswerHours);

        var plain = Node(new BoardAccessDto("t", "http://x/board/p#token=t"));
        Assert.False(plain.ContainsKey("answerToken"));
        Assert.False(plain.ContainsKey("answerExpiresAt"));

        var withAnswer = Node(new BoardAccessDto("t", "http://x/board/p#token=t&answer=a")
        {
            AnswerToken = "a",
            AnswerExpiresAt = new DateTimeOffset(2026, 12, 18, 18, 0, 0, TimeSpan.Zero),
        });
        Assert.Equal("a", withAnswer["answerToken"]!.GetValue<string>());
        Assert.True(withAnswer.ContainsKey("answerExpiresAt"));
    }

    [Fact]
    public void An_open_question_serializes_as_question_kind_and_expiresAt()
    {
        var open = new OpenQuestionDto
        {
            Question = Question(new DateTimeOffset(2026, 12, 18, 10, 30, 0, TimeSpan.Zero)),
            Kind = OpenQuestionKind.Permission,
            ExpiresAt = new DateTimeOffset(2026, 12, 18, 10, 30, 0, TimeSpan.Zero),
        };

        var node = Node(new OpenQuestionsDto([open]));

        var first = node["questions"]![0]!.AsObject();
        Assert.Equal("permission", first["kind"]!.GetValue<string>());
        Assert.Equal("question", first["question"]!["type"]!.GetValue<string>());
        Assert.True(first.ContainsKey("expiresAt"));
        Assert.Equal("question", JsonSerializer.Serialize(OpenQuestionKind.Question, TeamJson.Options).Trim('"'));
    }

    [Fact]
    public void The_runner_log_upload_and_read_shapes_match_the_contract()
    {
        var upload = JsonSerializer.Deserialize<RunnerLogUploadRequest>("""
            {"runnerStartedAt":"2026-12-18T10:00:00Z","gap":3,
             "lines":[{"at":"2026-12-18T10:00:01Z","turn":3,"kind":"cli","text":"say: hi"}],
             "turns":[{"turn":3,"startedAt":"2026-12-18T10:00:00Z","endedAt":null,"outcome":null,"exitCode":null,"costUsd":null}]}
            """, TeamJson.Options)!;

        Assert.Equal(3, upload.Gap);
        Assert.Equal(RunnerLogKind.Cli, Assert.Single(upload.Lines).Kind);
        Assert.Equal(3, upload.Lines[0].Turn);
        Assert.Null(Assert.Single(upload.Turns).EndedAt);

        var read = Node(new RunnerLogDto
        {
            HasRunner = true,
            Lines = [new RunnerLogLineDto { Seq = 7, At = DateTimeOffset.UnixEpoch, Turn = null, Kind = RunnerLogKind.Gap, Text = "3 lines dropped" }],
        });
        Assert.True(read["hasRunner"]!.GetValue<bool>());
        Assert.Equal("gap", read["lines"]![0]!["kind"]!.GetValue<string>());
        Assert.Equal(7, read["lines"]![0]!["seq"]!.GetValue<long>());
        Assert.Equal(12, Node(new RunnerLogUploadResponse(12))["lastSeq"]!.GetValue<long>());

        var turns = Node(new RunnerTurnsDto([new RunnerTurnDto { Turn = 3, StartedAt = DateTimeOffset.UnixEpoch, Outcome = "ok", ExitCode = 0, CostUsd = 0.12m }]));
        Assert.Equal(0.12m, turns["turns"]![0]!["costUsd"]!.GetValue<decimal>());
        Assert.False(turns["turns"]![0]!.AsObject().ContainsKey("endedAt"));
    }

    [Theory]
    [InlineData(ErrorCodes.AlreadyAnswered, "already_answered", 409, 5)]
    [InlineData(ErrorCodes.QuestionExpired, "question_expired", 409, 5)]
    [InlineData(ErrorCodes.ForbiddenOrigin, "forbidden_origin", 403, 3)]
    public void New_error_codes_have_their_http_status_and_exit_code(string code, string text, int http, int exit)
    {
        Assert.Equal(text, code);
        Assert.Equal(http, ErrorCatalog.HttpStatus(code));
        Assert.Equal(exit, ErrorCatalog.ExitCode(code));
    }

    [Fact]
    public void New_routes_are_under_the_project()
    {
        Assert.Equal("/api/v1/projects/{projectId}/questions/open", Routes.QuestionsOpen);
        Assert.Equal("/api/v1/projects/{projectId}/questions/{questionId}/answer", Routes.QuestionAnswer);
        Assert.Equal("/api/v1/projects/{projectId}/agents/{name}/runner-log", Routes.RunnerLog);
        Assert.Equal("/api/v1/projects/{projectId}/agents/{name}/runner-turns", Routes.RunnerTurns);
    }
}
