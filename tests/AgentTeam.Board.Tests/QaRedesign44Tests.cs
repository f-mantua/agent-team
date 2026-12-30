using System.Net.Http.Json;
using System.Text.Json;
using AgentTeam.Contracts;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace AgentTeam.Board.Tests;

/// <summary>QA acceptance probes for the redesigned board (T-44): layout, contrast, targets, keyboard and writes.</summary>
public sealed class QaRedesign44Tests(BoardFixture board) : IClassFixture<BoardFixture>
{
    private const string LongTeam = "platform-and-infrastructure-team-01234";
    private const string LongAgent = "backend-developer-with-long-name";

    /// <summary>What is wrong with the page as it is now: sideways overflow, overlap in the header, low contrast, small targets.</summary>
    private const string Audit = """
        () => {
          const out = new Set();
          const name = e => `${e.tagName.toLowerCase()}${e.className && typeof e.className === 'string' ? '.' + e.className.replaceAll(' ', '.') : ''}`;
          const shown = e => e.checkVisibility({ visibilityProperty: true }) && !e.closest('.sr-only') && e.getBoundingClientRect().width > 1;
          if (document.documentElement.scrollWidth > innerWidth) out.add(`page scrolls sideways: ${document.documentElement.scrollWidth} > ${innerWidth}`);
          const drawer = document.querySelector('.drawer');
          const scope = drawer.hidden ? document.body : drawer;
          const all = [...scope.querySelectorAll('*')].filter(shown).filter(e => !e.closest('svg') || e.tagName === 'svg');
          for (const e of all) {
            const r = e.getBoundingClientRect(), cs = getComputedStyle(e);
            const inLog = e.closest('.av-log-lines') && !e.matches('.av-log-lines');
            if (!inLog && (r.right > innerWidth + .5 || r.left < -.5)) out.add(`outside: ${name(e)} ${Math.round(r.left)}..${Math.round(r.right)}`);
            if (!e.matches('.av-log-lines') && /auto|scroll/.test(cs.overflowX) && e.scrollWidth > e.clientWidth + 1 && !e.matches('input,textarea,select'))
              out.add(`inner sideways scroll: ${name(e)} ${e.scrollWidth} > ${e.clientWidth}`);
          }
          const bar = [...document.querySelectorAll('.topbar > *')].filter(shown);
          for (const a of bar) for (const b of bar) {
            if (a === b) continue;
            const x = a.getBoundingClientRect(), y = b.getBoundingClientRect();
            if (x.left < y.right - 1 && y.left < x.right - 1 && x.top < y.bottom - 1 && y.top < x.bottom - 1 && x.left <= y.left) out.add(`header overlap: ${name(a)} / ${name(b)}`);
          }
          const canvas = document.createElement('canvas'); canvas.width = canvas.height = 1;
          const g = canvas.getContext('2d', { willReadFrequently: true });
          const rgba = c => { g.clearRect(0, 0, 1, 1); g.fillStyle = c; g.fillRect(0, 0, 1, 1); const d = g.getImageData(0, 0, 1, 1).data; return [d[0], d[1], d[2], d[3] / 255]; };
          const over = (t, b) => [0, 1, 2].map(i => t[i] * t[3] + b[i] * (1 - t[3]));
          const lum = c => { const v = c.map(x => { x /= 255; return x <= .04045 ? x / 12.92 : ((x + .055) / 1.055) ** 2.4; }); return .2126 * v[0] + .7152 * v[1] + .0722 * v[2]; };
          const back = e => { const chain = []; for (let n = e; n; n = n.parentElement) chain.push(rgba(getComputedStyle(n).backgroundColor)); return chain.reverse().reduce((b, t) => over(t, b), [255, 255, 255]); };
          const check = (e, cs, what) => {
            if (e.closest(':disabled')) return;
            const bg = back(e), fg = rgba(cs.color);
            for (let n = e; n; n = n.parentElement) fg[3] *= Number(getComputedStyle(n).opacity);
            const a = lum(over(fg, bg)), b = lum(bg), ratio = (Math.max(a, b) + .05) / (Math.min(a, b) + .05);
            const size = parseFloat(cs.fontSize), need = size >= 24 || (size >= 18.66 && Number(cs.fontWeight) >= 700) ? 3 : 4.5;
            if (ratio < need) out.add(`contrast ${ratio.toFixed(2)} < ${need}: ${name(e)}${what}`);
          };
          for (const e of all) {
            if ([...e.childNodes].some(n => n.nodeType === 3 && n.data.trim())) check(e, getComputedStyle(e), '');
            if (e.matches('.avatar')) check(e, getComputedStyle(e, '::before'), '::before');
            if (e.matches('input[placeholder],textarea[placeholder]')) check(e, getComputedStyle(e, '::placeholder'), '::placeholder');
          }
          for (const e of all.filter(e => e.matches('button,a[href],select,input:not([type=checkbox]),textarea,summary,label.check,label.recipient'))) {
            const r = e.getBoundingClientRect();
            if (r.height < 43.5 || r.width < (e.matches('.link') ? 24 : 43.5)) out.add(`target ${Math.round(r.width)}x${Math.round(r.height)}: ${name(e)} "${(e.textContent || '').trim().slice(0, 20)}"`);
          }
          return [...out];
        }
        """;

    private sealed record Seeded(BoardProject Project, ProjectSeed Seed, string Url, string Alice, string Fay);

    private async Task<string> FullAccessAsync(BoardProject p)
    {
        using var http = board.Http(p.HumanToken);
        var res = await http.PostAsJsonAsync(Routes.Fill(Routes.BoardAccess, ("projectId", p.Id)),
            new BoardAccessRequest { Write = true, Answer = true }, TeamJson.Options);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<BoardAccessDto>(TeamJson.Options))!.Url;
    }

    private async Task<Seeded> SeedAsync(string name)
    {
        var p = await board.SeedProjectAsync(name, write: true);
        var seed = new ProjectSeed(board, p);
        await seed.CreateTeamAsync(LongTeam);
        var alice = await seed.JoinAsync("alice");
        var fay = await seed.JoinAsync(LongAgent, team: LongTeam);
        await seed.JoinAsync("tester", Roles.Tester);
        await seed.SetBusyAsync(alice);
        await seed.ReserveAsync(alice, "src/AgentTeam.Server/Board/wwwroot/a-very-long-folder-name/**");

        var first = await seed.CreateTaskAsync("Cache project permissions", "alice", description: "Two lines\nof description.");
        var review = await seed.CreateTaskAsync("Choose directive recipients", LongAgent, LongTeam);
        var blocked = await seed.CreateTaskAsync("Verify the deployment on staging with quite a long title that wraps over lines", LongAgent, LongTeam);
        var done = await seed.CreateTaskAsync("Support portrait layouts", "alice");
        await seed.CreateTaskAsync("Unassigned_title_without_any_space_0123456789_0123456789_0123456789", dependsOn: [first.Number, review.Number]);
        await seed.SetStatusAsync(alice, first.Number, TaskState.Doing);
        await seed.SetStatusAsync(fay, review.Number, TaskState.Doing);
        await seed.SetStatusAsync(fay, review.Number, TaskState.Review);
        await seed.SetStatusAsync(fay, blocked.Number, TaskState.Doing);
        await seed.SetStatusAsync(fay, blocked.Number, TaskState.Blocked, "Awaiting staging access from https://example.test/a/very/long/path/0123456789");
        await seed.FinishAsync(alice, done.Number);
        await seed.CommentAsync(fay, first.Number, "A comment with `code` and a longer sentence to wrap on a phone.");
        foreach (var type in new[] { MessageType.Comment, MessageType.Bug, MessageType.Handoff, MessageType.Status, MessageType.Question })
            await seed.SendAsync(alice, [$"{LongAgent}@{LongTeam}"], type, $"A {type} message", thread: first.Number,
                refs: [new RefDto { Kind = RefKind.Task, Value = first.Number }], priority: type == MessageType.Bug ? Priority.High : null);
        await seed.SendAsync(p.HumanToken, ["@all"], MessageType.Directive, string.Join('\n', Enumerable.Range(1, 14).Select(i => $"Directive line {i}")), priority: Priority.Urgent);
        await seed.AskHumanAsync(alice, "Bash: dotnet test --project tests/AgentTeam.Board.Tests/AgentTeam.Board.Tests.csproj --no-build");
        await seed.AskHumanAsync(alice, "Which colour should the button have?", permission: false);
        var at = DateTimeOffset.UtcNow.AddMinutes(-5);
        await seed.UploadRunnerLogAsync(alice, "alice", at,
            [new() { At = at, Turn = 1, Kind = RunnerLogKind.Runner, Text = "turn 1 started" },
             new() { At = at, Turn = 1, Kind = RunnerLogKind.Cli, Text = "Bash: " + new string('x', 300) }],
            [new() { Turn = 1, StartedAt = at, EndedAt = at.AddMinutes(1), Outcome = "ok", ExitCode = 0, CostUsd = 0.12m },
             new() { Turn = 2, StartedAt = at.AddMinutes(2), EndedAt = at.AddMinutes(3), Outcome = "failed", ExitCode = 1 },
             new() { Turn = 3, StartedAt = at.AddMinutes(4) }], gap: 3);
        return new(p, seed, await FullAccessAsync(p), alice, fay);
    }

    private static async Task FakeUsageAsync(IPage page, string id)
    {
        var now = DateTimeOffset.UtcNow;
        var coverage = new[] { "input", "cacheRead", "cacheWrite", "output", "total", "estimatedUsd", "contextTokens" }.ToDictionary(k => k, _ => "partial");
        var one = new UsageSummary(new(1234567, 98765432, 543210, 3456789, 104000000), 1234.56m, 187654, 21, 4, coverage, [new("budget", now.AddHours(1))]);
        var body = JsonSerializer.Serialize(new UsageSnapshot(now, new Dictionary<string, UsageSummary> { ["alice"] = one, [LongAgent] = one }, one), JsonSerializerOptions.Web);
        await page.RouteAsync($"**/projects/{id}/usage", r => r.FulfillAsync(new() { ContentType = "application/json", Body = body }));
    }

    [Theory]
    [InlineData(360, ColorScheme.Light)]
    [InlineData(360, ColorScheme.Dark)]
    [InlineData(390, ColorScheme.Light)]
    [InlineData(390, ColorScheme.Dark)]
    [InlineData(768, ColorScheme.Light)]
    [InlineData(768, ColorScheme.Dark)]
    [InlineData(1280, ColorScheme.Light)]
    [InlineData(1280, ColorScheme.Dark)]
    public async Task Every_view_fits_reads_and_can_be_touched(int width, ColorScheme scheme)
    {
        var s = await SeedAsync($"atlas-{width}-{scheme}");
        var page = await board.NewPageAsync();
        var requests = new List<string>();
        page.Request += (_, r) => { if (!r.Url.StartsWith(board.ServerUrl, StringComparison.Ordinal) && !r.Url.StartsWith("data:", StringComparison.Ordinal)) requests.Add(r.Url); };
        var errors = new List<string>();
        page.PageError += (_, e) => errors.Add(e);
        page.Console += (_, m) => { if (m.Type == "error") errors.Add(m.Text); };
        await page.EmulateMediaAsync(new() { ColorScheme = scheme });
        await page.SetViewportSizeAsync(width, 860);
        await FakeUsageAsync(page, s.Project.Id);
        await page.GotoAsync(s.Url);
        await Expect(page.GetByTestId("card-T-1").First).ToBeVisibleAsync();

        var folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "t44-shots")).FullName;
        var problems = new List<string>();
        async Task Look(string view, bool full = true)
        {
            await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"{view}-{width}-{scheme}.png".ToLowerInvariant()), FullPage = full });
            problems.AddRange((await page.EvaluateAsync<string[]>(Audit)).Select(x => $"{view}: {x}"));
        }

        await Look("overview");
        await page.GetByTestId("nav-kanban").ClickAsync();
        await Look("kanban");
        await page.GetByTestId("card-T-1").First.ClickAsync();
        await Expect(page.GetByTestId("comment")).ToHaveCountAsync(1);
        await Look("task", full: false);
        await page.GetByTestId("detail-close").ClickAsync();
        await page.GetByTestId("nav-questions").ClickAsync();
        await Expect(page.GetByTestId("q-yes")).ToBeVisibleAsync();
        await Look("questions");
        await page.GetByTestId("nav-feed").ClickAsync();
        await Look("feed");
        await page.GetByTestId("nav-agents").ClickAsync();
        await Expect(page.GetByTestId("project-usage")).ToContainTextAsync("tokens");
        await Look("agents");
        await page.GetByTestId("agent-row-alice").ClickAsync();
        await Expect(page.GetByTestId("av-log-lines")).ToContainTextAsync("turn 1 started");
        await Look("agent");
        if (width >= 960)
        {
            var turns = await page.GetByTestId("av-turns").BoundingBoxAsync();
            var commands = await page.GetByTestId("av-commands").BoundingBoxAsync();
            Assert.NotNull(turns);
            Assert.NotNull(commands);
            Assert.InRange(commands.Y - turns.Y - turns.Height, 0, 32);
        }
        await page.GetByTestId("directive-to").Locator("summary").ClickAsync();
        await page.GetByTestId($"to-{LongAgent}@{LongTeam}").CheckAsync();
        await page.GetByTestId("to-alice@default").CheckAsync();
        await page.GetByTestId("directive-body").FillAsync("Pause, please.");
        await page.GetByTestId("preview").ClickAsync();
        await Expect(page.GetByTestId("send")).ToBeVisibleAsync();
        await Look("writer");

        Assert.Empty(requests);
        Assert.Empty(errors);
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Theory]
    [InlineData(360)]
    [InlineData(768)]
    [InlineData(960)]
    [InlineData(1024)]
    [InlineData(1180)]
    [InlineData(1280)]
    public async Task A_long_project_name_and_the_switcher_fit_the_header(int width)
    {
        var name = $"warehouse-and-logistics-platform-{width}";
        var a = await board.SeedProjectAsync(name, write: true);
        var b = await board.SeedProjectAsync("second-" + name);
        var page = await board.NewPageAsync();
        await page.SetViewportSizeAsync(width, 860);
        await page.GotoAsync(a.AccessUrl);
        await Expect(page.GetByTestId("project-name")).ToHaveTextAsync(name);
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        var problems = (await page.EvaluateAsync<string[]>(Audit)).Select(x => "name: " + x).ToList();
        if (width >= 960)
        {
            foreach (var selector in new[] { ".conn", "#task-count" })
                if (await page.Locator(selector).EvaluateAsync<bool>("el => el.getBoundingClientRect().height > 1.5 * parseFloat(getComputedStyle(el).lineHeight)"))
                    problems.Add($"Wrapped {selector} at {width}px");
        }
        var folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "t44-shots")).FullName;
        await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"header-name-{width}.png") });
        var two = await board.NewPageAsync();
        await two.SetViewportSizeAsync(width, 860);
        await two.GotoAsync(a.AccessUrl + $"&p={b.Id}.{b.BoardToken}");
        await Expect(two.GetByTestId("project-switcher")).ToBeVisibleAsync();
        problems.AddRange((await two.EvaluateAsync<string[]>(Audit)).Select(x => "switcher: " + x));
        await two.ScreenshotAsync(new() { Path = Path.Combine(folder, $"header-switcher-{width}.png") });
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Theory]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public async Task Offline_agents_and_failed_turns_use_the_error_colour(ColorScheme scheme)
    {
        var project = await board.SeedProjectAsync("badge-" + scheme);
        await new ProjectSeed(board, project).JoinAsync("alice");
        board.Time.Advance(TimeSpan.FromMinutes(11));
        var page = await board.NewPageAsync();
        await page.EmulateMediaAsync(new() { ColorScheme = scheme });
        var log = new RunnerLogStub();
        var now = DateTimeOffset.UtcNow;
        log.Turns.Add(RunnerLogStub.Turn(1, now.AddMinutes(-3), now, "ok"));
        log.Turns.Add(RunnerLogStub.Turn(2, now.AddMinutes(-2), now, "failed"));
        log.Turns.Add(RunnerLogStub.Turn(3, now.AddMinutes(-1), now, "auth_failed"));
        await log.InstallAsync(page);
        await page.GotoAsync(project.AccessUrl);
        await page.GetByTestId("nav-agents").ClickAsync();
        await page.GetByTestId("agent-row-alice").ClickAsync();
        await Expect(page.GetByTestId("av-status")).ToHaveTextAsync("offline");
        await Expect(page.GetByTestId("av-turn-3")).ToContainTextAsync("auth_failed");

        var colour = await page.EvaluateAsync<string>("""
            () => {
                const probe = document.createElement('span');
                probe.style.color = 'var(--bad)';
                document.body.append(probe);
                const colour = getComputedStyle(probe).color;
                probe.remove();
                return colour;
            }
            """);
        await Expect(page.GetByTestId("av-status")).ToHaveCSSAsync("color", colour);
        foreach (var turn in new[] { 2, 3 })
            await Expect(page.GetByTestId($"av-turn-{turn}").Locator(".turn-outcome")).ToHaveCSSAsync("color", colour);
        await Expect(page.GetByTestId("av-turn-1").Locator(".turn-outcome")).Not.ToHaveCSSAsync("color", colour);
    }

    [Fact]
    public async Task The_audit_itself_notices_a_broken_page()
    {
        var p = await board.SeedProjectAsync("control", write: true);
        var page = await board.OpenBoardAsync(p);
        await page.SetViewportSizeAsync(360, 860);
        await Expect(page.GetByTestId("project-name")).ToHaveTextAsync("control");
        Assert.Empty(await page.EvaluateAsync<string[]>(Audit));
        await page.EvaluateAsync("""
            () => {
              document.querySelector('.brand').style.color = 'rgb(170, 170, 170)';
              document.querySelector('#create button').style.minHeight = '20px';
              document.querySelector('#create button').style.padding = '0';
              document.querySelector('.view-title').style.width = '900px';
            }
            """);
        var found = string.Join('\n', await page.EvaluateAsync<string[]>(Audit));
        Assert.Contains("contrast", found);
        Assert.Contains("target", found);
        Assert.Contains("outside", found);
        Assert.Contains("page scrolls sideways", found);
    }

    [Theory]
    [InlineData(390, ColorScheme.Dark)]
    [InlineData(1280, ColorScheme.Light)]
    public async Task Tab_reaches_every_control_with_a_visible_focus_that_nothing_covers(int width, ColorScheme scheme)
    {
        var s = await SeedAsync($"tabs-{width}");
        var page = await board.NewPageAsync();
        await page.EmulateMediaAsync(new() { ColorScheme = scheme });
        await page.SetViewportSizeAsync(width, 700);
        await page.GotoAsync(s.Url);
        await Expect(page.GetByTestId("card-T-1").First).ToBeVisibleAsync();
        var problems = new List<string>();
        foreach (var view in new[] { "overview", "kanban", "questions", "agents", "feed" })
        {
            await page.GetByTestId("nav-" + view).ClickAsync();
            await page.EvaluateAsync("() => { document.activeElement?.blur(); scrollTo(0, 0); }");
            var seen = 0;
            for (var i = 0; i < 120; i++)
            {
                await page.Keyboard.PressAsync("Tab");
                var state = await page.EvaluateAsync<string>("""
                    () => {
                      const e = document.activeElement;
                      if (!e || e === document.body) return 'end';
                      if (e.dataset.qaSeen) return 'end';
                      e.dataset.qaSeen = '1';
                      const cs = getComputedStyle(e), r = e.getBoundingClientRect();
                      const id = `${e.tagName}.${e.className}[${e.dataset.testid ?? ''}]`;
                      if (cs.outlineStyle === 'none' || parseFloat(cs.outlineWidth) < 2) return `no outline: ${id}`;
                      if (r.bottom < 1 || r.top > innerHeight - 1) return `focus off screen: ${id} ${Math.round(r.top)}..${Math.round(r.bottom)}`;
                      const y = Math.max(r.top, 0) + Math.min(r.height, 20) / 2, hit = document.elementFromPoint(r.left + Math.min(r.width / 2, 40), y);
                      if (hit && !e.contains(hit) && !hit.contains(e) && !e.closest('label')?.contains(hit)) return `focus covered: ${id} by ${hit.tagName}.${hit.className}`;
                      return 'ok';
                    }
                    """);
                if (state == "end") break;
                seen++;
                if (state != "ok") problems.Add($"{view}: {state}");
            }
            await page.EvaluateAsync("() => document.querySelectorAll('[data-qa-seen]').forEach(e => delete e.dataset.qaSeen)");
            if (seen < 8) problems.Add($"{view}: only {seen} stops");
        }
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Theory]
    [InlineData(360, ColorScheme.Dark)]
    [InlineData(1280, ColorScheme.Light)]
    public async Task Every_write_works_from_the_keyboard(int width, ColorScheme scheme)
    {
        var s = await SeedAsync($"writes-{width}");
        var page = await board.NewPageAsync();
        await page.EmulateMediaAsync(new() { ColorScheme = scheme });
        await page.SetViewportSizeAsync(width, 700);
        await page.GotoAsync(s.Url);
        await Expect(page.GetByTestId("card-T-1").First).ToBeVisibleAsync();

        async Task Press(string testId, string key = "Enter")
        {
            await page.GetByTestId(testId).FocusAsync();
            await page.Keyboard.PressAsync(key);
        }

        // Create
        await page.GetByTestId("new-title").FocusAsync();
        await page.Keyboard.TypeAsync("Made by hand");
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator("#writer output")).ToHaveTextAsync("Sent");
        var card = page.GetByTestId("card-T-6");
        await Expect(card).ToContainTextAsync("Made by hand");

        // Assign, move, comment
        await card.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.GetByTestId("detail-title")).ToContainTextAsync("Made by hand");
        await page.GetByTestId("assign-name").SelectOptionAsync("alice");
        await Press("assign");
        await Expect(page.GetByTestId("detail-assignee")).ToContainTextAsync("alice");
        await page.GetByTestId("move-state").SelectOptionAsync("doing");
        await Press("move");
        await Expect(page.GetByTestId("detail-status")).ToHaveTextAsync("doing");
        await page.GetByTestId("comment-input").FillAsync("From the board");
        await Press("comment-send");
        await Expect(page.GetByTestId("comment-body")).ToHaveTextAsync("From the board");
        await page.Keyboard.PressAsync("Escape");
        await Expect(page.GetByTestId("task-detail")).ToBeHiddenAsync();

        await page.GetByTestId("message-kind").PressAsync("ArrowDown");
        var summary = page.GetByTestId("directive-to").Locator("summary");
        await summary.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Press($"to-{LongAgent}@{LongTeam}", "Space");
        await page.GetByTestId("directive-body").FillAsync("Only for you");
        await Press("preview");
        await Expect(page.GetByTestId("confirm")).ToContainTextAsync($"{LongAgent}@{LongTeam}");
        await Press("send");
        await Expect(page.Locator("#writer output")).ToHaveTextAsync("Sent");
        Assert.Single(await s.Seed.InboxAsync(s.Fay), m => m.Body == "Only for you" && m.Type == MessageType.Directive);
        Assert.DoesNotContain(await s.Seed.InboxAsync(s.Alice), m => m.Body == "Only for you");

        // Answers
        await Press("nav-questions");
        await Press("q-yes");
        await Expect(page.GetByTestId("q-yes")).ToHaveCountAsync(0);
        await page.GetByTestId("q-input").FillAsync("Green");
        await Press("q-send");
        await Expect(page.GetByTestId("q-input")).ToHaveCountAsync(0);
        Assert.Contains(await s.Seed.InboxAsync(s.Alice), m => m.Body == "Green");
    }
}
