using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Cli.Console.Views;
using AgentTeam.Cli.Console.Views.Dialogs;
using AgentTeam.Runner;
using Microsoft.Extensions.Time.Testing;
using Terminal.Gui.Input;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>
/// QA probe for T-41 round 5: random sequences of what can happen (questions coming, going and loading, screens, help,
/// dialogs, resizes, attach, arrows, y and n), checked against rules written apart from the console's own code:
/// a question is answered only after 1 s in one stretch where it could be read since it came, and, unless an arrow chose it, since it
/// became the one to answer; and a direct yes only when its whole request was drawn.
/// </summary>
public sealed class QaAgentsScreen41Round5Tests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 28, 9, 0, 0, TimeSpan.Zero);
    static readonly TimeSpan Pause = TimeSpan.FromSeconds(1);

    /// <summary>One stretch of readable time: done once it lasted 1 s.</summary>
    sealed class Stretch(bool done)
    {
        TimeSpan so;
        public bool Done { get; private set; } = done;
        public void Pass(TimeSpan t, bool readable)
        {
            so = readable ? so + t : TimeSpan.Zero;
            Done |= so >= Pause;
        }
        public void Hidden() => so = TimeSpan.Zero;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Whatever_happens_no_question_is_answered_before_it_could_be_read(int block)
    {
        var answers = 0;
        for (var seed = block * 1000; seed < (block * 1000) + 40; seed++)
        {
            answers += Run(seed);
        }
        Assert.True(answers > 40, $"only {answers} answers: the sequences prove little");
    }

    static int Run(int seed)
    {
        var random = new Random(seed);
        var time = new FakeTimeProvider(T0);
        var model = new ConsoleModel();
        var dialogs = new ScriptedDialogs();
        var steps = new List<string>();
        var answered = new List<(string Id, bool Yes)>();
        model.SetProjects([new KnownProject("p1", "shop", "/w/shop", "http://s", T0), new KnownProject("p2", "blog", "/w/blog", "http://s", T0)]);
        foreach (var id in new[] { "p1", "p2" })
        {
            model.UpdateSnapshot(id, s => s with { State = ProjectState.Online, Runners = [new RunnerView(id, "be-dev", new RunnerStatusView(null, DisplayState.Running, null))] });
        }

        using var h = ConsoleHarness.Create(100, 24);
        var questions = new List<PendingQuestion>();
        var came = new Dictionary<(string, bool), Stretch>(); // since the question, or its text, came
        var next = 0;
        PendingQuestion New(bool loaded)
        {
            next++;
            return new(random.Next(3) == 0 ? "p2" : "p1", "be-dev", $"q{next}", "Bash", loaded ? Text(next) : null, T0.AddMinutes(-next % 7), T0.AddMinutes(30));
        }
        string Text(int n) => $"Bash: rm {(random.Next(4) == 0 ? new string('x', 150) + " " : "")}<{n}>";

        ConsoleScreen Open(ConsoleView view)
        {
            model.View = view;
            var s = ConsoleScreen.For(h.App, model, time, new ScreenActions
            {
                Navigate = v => model.View = v,
                Dialogs = dialogs,
                Answer = (q, yes) =>
                {
                    answered.Add((q.QuestionId, yes));
                    return Task.FromResult(new ActionResult(true, "Answered."));
                },
            });
            h.Begin(s);
            return s;
        }

        questions.Add(New(true));
        model.SetQuestions(questions);
        came[(questions[0].QuestionId, true)] = new Stretch(done: true); // there when the console opened
        var screen = Open(ConsoleView.Overview);
        var (help, small) = (false, false);
        bool Readable() => !help && !small && (model.View == ConsoleView.Overview || model.View is ConsoleView.Project);
        PendingQuestion? First() => model.View is ConsoleView.Project p ? model.Questions.FirstOrDefault(q => q.ProjectId == p.ProjectId)
            : model.Questions.FirstOrDefault(q => q.QuestionId == model.Selection.Get(OverviewView.QuestionList));
        (string, bool)? first = ("q1", true);
        var turn = new Stretch(done: true); // since it became the one to answer
        var count = 0;

        void Look(bool arrow = false) // what y would answer now, after a refresh
        {
            if (!Readable())
            {
                turn.Hidden();
                foreach (var c in came.Values) c.Hidden();
                return;
            }
            (string, bool)? now = First() is { } q ? (q.QuestionId, q.Request is not null) : null;
            if (now != first)
            {
                (first, turn) = (now, new Stretch(done: arrow));
            }
        }

        void Change()
        {
            foreach (var q in questions) came.TryAdd((q.QuestionId, q.Request is not null), new Stretch(done: false));
            model.SetQuestions(questions);
        }

        for (var i = 0; i < 80; i++)
        {
            var refresh = true;
            switch ((help || small) && random.Next(2) == 0 ? (small ? 7 : 6) : random.Next(22))
            {
                case 0 or 1:
                    questions.Insert(random.Next(questions.Count + 1), New(random.Next(3) > 0));
                    steps.Add($"{questions.Count} questions, new q{next}");
                    Change();
                    refresh = random.Next(3) > 0;
                    break;
                case 2 when questions.Count > 0:
                    var gone = random.Next(questions.Count);
                    steps.Add("gone " + questions[gone].QuestionId);
                    questions.RemoveAt(gone);
                    Change();
                    refresh = random.Next(3) > 0;
                    break;
                case 3 when questions.FindIndex(q => q.Request is null) is >= 0 and var at:
                    questions[at] = questions[at] with { Request = Text(int.Parse(questions[at].QuestionId[1..], System.Globalization.CultureInfo.InvariantCulture)) };
                    steps.Add("loaded " + questions[at].QuestionId);
                    Change();
                    refresh = random.Next(3) > 0;
                    break;
                case 4 or 5 when !help && !small:
                    ConsoleView view = random.Next(5) switch
                    {
                        0 => new ConsoleView.Feed("p1"),
                        1 => new ConsoleView.Agent("p1", "be-dev", false),
                        2 => new ConsoleView.Project("p1", ProjectPane.Agents),
                        3 => new ConsoleView.Project("p2", ProjectPane.Agents),
                        _ => ConsoleView.Overview,
                    };
                    steps.Add(view.ToString());
                    screen = Open(view);
                    break;
                case 6 when !small:
                    screen.HandleKey(new Key('?'));
                    help = !help;
                    steps.Add("help " + help);
                    break;
                case 7:
                    small = !small;
                    h.App.Driver!.SetScreenSize(small ? 39 : 100, small ? 9 : 24);
                    steps.Add("small " + small);
                    break;
                case 8:
                    using (var dialog = new TextDialog("a text", "words"))
                    {
                        var session = h.Begin(dialog);
                        turn.Hidden();
                        foreach (var c in came.Values) c.Hidden();
                        screen.Refresh();
                        time.Advance(TimeSpan.FromSeconds(3));
                        screen.Refresh();
                        h.App.End(session);
                    }
                    steps.Add("dialog 3 s");
                    break;
                case 9 when !help && !small:
                    model.Prompts.Close();
                    turn.Hidden();
                    foreach (var c in came.Values) c.Hidden();
                    time.Advance(TimeSpan.FromSeconds(30));
                    screen = Open(model.View);
                    steps.Add("attach 30 s");
                    break;
                case 10 when model.View == ConsoleView.Overview && !help && !small:
                    screen.Refresh();
                    Look();
                    screen.HandleKey(random.Next(2) == 0 ? Key.CursorDown : Key.CursorUp);
                    steps.Add("arrow to " + First()?.QuestionId);
                    Look(arrow: true);
                    break;
                default:
                    var wait = TimeSpan.FromMilliseconds(random.Next(200, 900));
                    time.Advance(wait);
                    turn.Pass(wait, Readable());
                    foreach (var c in came.Values) c.Pass(wait, Readable());
                    steps.Add($"{wait.TotalMilliseconds} ms");
                    break;
            }
            if (refresh)
            {
                screen.Refresh();
                Look();
            }
            if (random.Next(2) == 0)
            {
                continue;
            }
            var yes = random.Next(3) > 0;
            var drawn = h.Render();
            var asked = First();
            answered.Clear();
            screen.HandleKey(yes ? Key.Y : Key.N);
            steps.Add(yes ? "y" : "n");
            string Story() => $"seed {seed}: {string.Join(", ", answered)}\n{string.Join(" | ", steps.TakeLast(25))}\n{drawn}";
            if (answered.Count > 0)
            {
                count++;
                var id = Assert.Single(answered).Id;
                Assert.True(Readable(), "not on screen, " + Story());
                Assert.Equal(asked?.QuestionId, id);
                Look();
                Assert.True(came[(id, asked!.Request is not null)].Done, "answered before 1 s since it came, " + Story());
                Assert.True(turn.Done, "answered before 1 s since it became the one to answer, " + Story());
                Assert.True(!yes || drawn.Contains($"<{id[1..]}>", StringComparison.Ordinal), "yes to a request that is not whole on screen, " + Story());
                questions.RemoveAll(q => q.QuestionId == id);
                Change();
                screen.Refresh();
            }
            Look();
        }

        // Nothing is locked: the overview, 1 s, then n answers.
        if (small) h.App.Driver!.SetScreenSize(100, 24);
        if (questions.Count == 0)
        {
            questions.Add(New(true));
            Change();
        }
        (help, small) = (false, false);
        screen = Open(ConsoleView.Overview);
        time.Advance(Pause);
        screen.Refresh();
        answered.Clear();
        screen.HandleKey(Key.N);
        Assert.True(answered.Count == 1, $"seed {seed}: n does nothing after 1 s\n{string.Join(" | ", steps.TakeLast(25))}\n{h.Render()}");
        return count;
    }
}
