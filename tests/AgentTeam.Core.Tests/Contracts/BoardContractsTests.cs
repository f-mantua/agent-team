using System.Text.Json;
using System.Text.Json.Nodes;
using AgentTeam.Contracts;

namespace AgentTeam.Core.Tests.Contracts;

/// <summary>JSON shape of the 002 DTOs (specs/002-web-board/contracts/rest-api.md, data-model.md).</summary>
public class BoardContractsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);

    private static JsonObject Json<T>(T value) => JsonNode.Parse(JsonSerializer.Serialize(value, TeamJson.Options))!.AsObject();

    [Fact]
    public void Board_view_is_flat_task_and_agent_dtos_plus_board_fields()
    {
        var view = new BoardViewDto
        {
            Project = new ProjectDto { Id = "p", Name = "shop", Board = new BoardConfigDto(), CreatedAt = T0 },
            GeneratedAt = T0,
            LastEventId = "01JDQ4M8ZKX3V2R7T9N5B6C1HE",
            Teams = [new BoardTeamDto("default", "lead-1")],
            Tasks =
            [
                new BoardTaskDto
                {
                    Id = "t", Number = "T-3", Title = "Login", Status = TaskState.Blocked, CreatedBy = "human", Version = 1,
                    CreatedAt = T0, UpdatedAt = T0, StatusChangedAt = T0.AddMinutes(5), BlockedReason = "waits for API",
                    OpenDependencies = ["T-2"],
                    CommentCount = 4,
                },
            ],
            Agents =
            [
                new BoardAgentDto
                {
                    Name = "dev-1", Team = "default", Address = "dev-1@default", Role = "dev", CliKind = CliKind.Claude,
                    Status = AgentStatus.Idle, LastSeenAt = T0, JoinedAt = T0,
                    CurrentTasks = ["T-3"],
                    Reservations = [new BoardReservationDto("r", ["src/**"], T0.AddHours(1))],
                    UnackedCount = 2, NeedsAttention = true, AttentionReason = AttentionReason.UnreadNotWaiting,
                },
            ],
        };

        var json = Json(view);

        Assert.Equal("01JDQ4M8ZKX3V2R7T9N5B6C1HE", (string?)json["lastEventId"]);
        Assert.Equal("lead-1", (string?)json["teams"]![0]!["lead"]);
        var task = json["tasks"]![0]!.AsObject();
        Assert.Equal("T-3", (string?)task["number"]);
        Assert.Equal("blocked", (string?)task["status"]);
        Assert.Equal("waits for API", (string?)task["blockedReason"]);
        Assert.NotNull(task["statusChangedAt"]);
        Assert.Equal("T-2", (string?)task["openDependencies"]![0]);
        Assert.Equal(4, (int?)task["commentCount"]);
        var agent = json["agents"]![0]!.AsObject();
        Assert.Equal("dev-1", (string?)agent["name"]);
        Assert.Equal("T-3", (string?)agent["currentTasks"]![0]);
        Assert.Equal("src/**", (string?)agent["reservations"]![0]!["patterns"]![0]);
        Assert.Equal(2, (int?)agent["unackedCount"]);
        Assert.True((bool?)agent["needsAttention"]);
        Assert.Equal("unread_not_waiting", (string?)agent["attentionReason"]);
        Assert.Equal("offline", (string?)Json(new { r = AttentionReason.Offline })["r"]);
    }

    [Fact]
    public void Comment_and_board_access_dtos_round_trip()
    {
        var comment = new TaskCommentDto
        {
            Id = "c", TaskId = "t", TaskNumber = "T-3", Author = "human", Body = "please test", MessageId = "m",
            Recipients = ["dev-1@default"], CreatedAt = T0,
        };
        var json = Json(comment);
        Assert.Equal("T-3", (string?)json["taskNumber"]);
        Assert.Equal("dev-1@default", (string?)json["recipients"]![0]);
        var back = JsonSerializer.Deserialize<TaskCommentDto>(json.ToJsonString(), TeamJson.Options)!;
        Assert.Equal(comment, back with { Recipients = comment.Recipients });

        Assert.Equal("hi", JsonSerializer.Deserialize<AddCommentRequest>("""{"body":"hi"}""", TeamJson.Options)!.Body);
        var access = Json(new BoardAccessDto("tok", "http://127.0.0.1:5199/board/p#token=tok"));
        Assert.Equal("tok", (string?)access["token"]);
        Assert.Equal("http://127.0.0.1:5199/board/p#token=tok", (string?)access["url"]);
    }

    [Fact]
    public void Routes_tool_names_and_event_kind_of_002()
    {
        Assert.Equal("/api/v1/projects/{projectId}/tasks/{taskId}/comments", Routes.TaskComments);
        Assert.Equal("/api/v1/projects/{projectId}/board/access", Routes.BoardAccess);
        Assert.Equal("/api/v1/projects/{projectId}/board/view", Routes.BoardView);
        Assert.Equal("/api/v1/projects/{projectId}/messages", Routes.MessagesFeed);
        Assert.Equal("/board/{projectId}", Routes.BoardPage);
        Assert.Equal("/board/assets/{file}", Routes.BoardAssets);
        Assert.Equal("add_comment", McpToolNames.AddComment);
        Assert.Equal("list_comments", McpToolNames.ListComments);
        Assert.Equal("task.commented", EventKinds.TaskCommented);
    }

    [Fact]
    public void Message_query_defaults_to_50_newest_first_with_no_filters()
    {
        var q = new MessageQuery();
        Assert.Equal(50, q.Limit);
        Assert.Null(q.Agent);
        Assert.Null(q.Thread);
        Assert.Null(q.Type);
        Assert.Null(q.Task);
        Assert.Null(q.Before);
        Assert.Equal(MessageQuery.DefaultLimit, q.Limit);
        Assert.Equal(200, MessageQuery.MaxLimit);
    }
}
