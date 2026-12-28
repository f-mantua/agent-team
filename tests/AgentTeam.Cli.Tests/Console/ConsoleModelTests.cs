using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>006 T014: the console's in-memory model (data-model.md `Console model`).</summary>
public class ConsoleModelTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    static KnownProject Project(string id, string name = "shop") => new(id, name, "/work/" + name, "http://127.0.0.1:5199", T0);

    static PendingQuestion Question(string pid, string id, int minutes) =>
        new(pid, "be-dev", id, "Bash", null, T0.AddMinutes(minutes), T0.AddMinutes(minutes + 30));

    static MessageDto Message(int n) => new()
    {
        Id = $"m{n:D4}", ProjectId = "p1", From = "be-dev", To = ["human"], Type = MessageType.Info,
        Thread = "t", Body = $"body {n}", CreatedAt = T0.AddSeconds(n),
    };

    // ---- selection ----------------------------------------------------------------------------------------------

    [Fact]
    public void Without_a_selection_the_first_item_is_selected()
    {
        var selection = new Selection();

        Assert.Equal("a", selection.Reconcile("agents", ["a", "b"]));
        Assert.Equal("a", selection.Get("agents"));
    }

    [Fact]
    public void The_selection_follows_its_key_when_the_list_changes_order_or_grows()
    {
        var selection = new Selection();
        selection.Reconcile("agents", ["a", "b", "c"]);
        selection.Set("agents", "b");

        Assert.Equal("b", selection.Reconcile("agents", ["x", "c", "a", "b"]));
    }

    [Fact]
    public void A_removed_key_falls_back_to_the_next_item_then_to_the_previous_one()
    {
        var selection = new Selection();
        selection.Reconcile("agents", ["a", "b", "c"]);
        selection.Set("agents", "b");

        Assert.Equal("c", selection.Reconcile("agents", ["a", "c"]));
        Assert.Equal("a", selection.Reconcile("agents", ["a"]));
    }

    [Fact]
    public void A_removed_key_skips_neighbours_that_are_gone_too()
    {
        var selection = new Selection();
        selection.Reconcile("tasks", ["a", "b", "c", "d", "e"]);
        selection.Set("tasks", "c");

        Assert.Equal("b", selection.Reconcile("tasks", ["a", "b", "e", "f"]));
    }

    [Fact]
    public void When_nothing_known_survives_the_first_item_is_selected_and_an_empty_list_selects_nothing()
    {
        var selection = new Selection();
        selection.Reconcile("agents", ["a", "b"]);
        selection.Set("agents", "b");

        Assert.Equal("x", selection.Reconcile("agents", ["x", "y"]));
        Assert.Null(selection.Reconcile("agents", []));
        Assert.Null(selection.Get("agents"));
    }

    [Fact]
    public void Each_list_keeps_its_own_selection()
    {
        var selection = new Selection();
        selection.Reconcile("agents", ["a", "b"]);
        selection.Reconcile("tasks", ["T-1", "T-2"]);
        selection.Set("agents", "b");

        Assert.Equal("b", selection.Get("agents"));
        Assert.Equal("T-1", selection.Get("tasks"));
    }

    [Fact]
    public void Setting_a_key_the_list_does_not_hold_is_ignored()
    {
        var selection = new Selection();
        selection.Reconcile("agents", ["a", "b"]);

        selection.Set("agents", "zz");

        Assert.Equal("a", selection.Get("agents"));
    }

    // ---- views --------------------------------------------------------------------------------------------------

    [Fact]
    public void The_console_starts_on_the_overview_and_views_compare_by_value()
    {
        var model = new ConsoleModel();

        Assert.Equal(ConsoleView.Overview, model.View);
        Assert.Equal(new ConsoleView.Project("p1", ProjectPane.Agents), new ConsoleView.Project("p1", ProjectPane.Agents));
        Assert.NotEqual<ConsoleView>(new ConsoleView.Agent("p1", "be-dev", Raw: false), new ConsoleView.Agent("p1", "be-dev", Raw: true));
    }

    // ---- projects -----------------------------------------------------------------------------------------------

    [Fact]
    public void New_projects_start_connecting_known_ones_keep_their_snapshot_and_dropped_ones_go()
    {
        var model = new ConsoleModel();
        model.SetProjects([Project("p1"), Project("p2", "api")]);
        model.UpdateSnapshot("p1", s => s with { State = ProjectState.Online });

        model.SetProjects([Project("p1", "shop-renamed"), Project("p3", "web")]);

        Assert.Equal(["p1", "p3"], model.Projects.Select(p => p.Known.ProjectId));
        Assert.Equal("shop-renamed", model.Projects[0].Known.Name);
        Assert.Equal(ProjectState.Online, model.Projects[0].Snapshot.State);
        Assert.Equal(ProjectState.Connecting, model.Projects[1].Snapshot.State);
        Assert.Null(model.Find("p2"));
    }

    [Fact]
    public void Updating_an_unknown_project_does_nothing()
    {
        var model = new ConsoleModel();

        model.UpdateSnapshot("nope", s => s with { State = ProjectState.Online });

        Assert.Empty(model.Projects);
    }

    [Fact]
    public void The_feed_keeps_the_newest_200_messages()
    {
        var snapshot = ProjectSnapshot.Initial.WithFeed(Enumerable.Range(1, 250).Select(Message));

        Assert.Equal(ProjectSnapshot.FeedLimit, snapshot.Feed.Count);
        Assert.Equal("m0051", snapshot.Feed[0].Id);
        Assert.Equal("m0250", snapshot.Feed[^1].Id);
    }

    // ---- questions ----------------------------------------------------------------------------------------------

    [Fact]
    public void Questions_are_ordered_oldest_first_across_projects_and_go_with_their_project()
    {
        var model = new ConsoleModel();
        model.SetProjects([Project("p1"), Project("p2", "api")]);

        model.SetQuestions([Question("p1", "q3", 3), Question("p2", "q1", 1), Question("p1", "q2", 2)]);

        Assert.Equal(["q1", "q2", "q3"], model.Questions.Select(q => q.QuestionId));

        model.SetProjects([Project("p1")]);

        Assert.Equal(["q2", "q3"], model.Questions.Select(q => q.QuestionId));
    }

    // ---- palette history ----------------------------------------------------------------------------------------

    [Fact]
    public void The_palette_history_keeps_the_last_100_commands_oldest_dropped()
    {
        var history = new PaletteHistory();

        for (var i = 1; i <= 105; i++)
        {
            history.Add($"cmd {i}");
        }

        Assert.Equal(PaletteHistory.Limit, history.Items.Count);
        Assert.Equal("cmd 6", history.Items[0]);
        Assert.Equal("cmd 105", history.Items[^1]);
    }

    [Fact]
    public void The_palette_history_ignores_blank_commands_and_moves_a_repeated_one_to_the_end()
    {
        var history = new PaletteHistory();

        history.Add("send human hi");
        history.Add("  ");
        history.Add("board");
        history.Add(" send human hi ");

        Assert.Equal(["board", "send human hi"], history.Items);
    }
}
