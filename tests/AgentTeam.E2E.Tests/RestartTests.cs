using System.Net.Http.Json;
using AgentTeam.Contracts;

namespace AgentTeam.E2E.Tests;

/// <summary>SC-003: arresto del server durante lo scenario, riavvio, nessun dato perso.</summary>
public class RestartTests
{
    [Fact]
    public async Task Stopping_the_server_ends_waits_recoverably_and_data_survives_restart()
    {
        await using var h = await E2EHarness.StartAsync();
        var dir = h.NewProjectDir("shop");
        var pid = await h.InitProjectAsync(dir, "shop", ("dev-1", "dev"), ("tester", "tester"));

        var sent = (await h.TeamAsync(dir, "--as", "dev-1", "--json", "send", "tester", "prima del riavvio", "--type", "handoff")).Json<MessageDto>();
        var human = h.Http(h.Token(pid, "human"));
        var task = await E2EHarness.ReadAsync<TaskDto>(await human.PostAsJsonAsync(
            Routes.Fill(Routes.Tasks, ("projectId", pid)), new CreateTaskRequest { Title = "Login", Assignee = "dev-1" }, TeamJson.Options));
        await human.PostAsJsonAsync(Routes.Fill(Routes.ContractVersions, ("projectId", pid), ("name", "auth-lib")),
            new PublishContractRequest { Content = "login(user, pwd)" }, TeamJson.Options);

        // dev-1 non ha messaggi non letti a parte il task: lo confermiamo e lo mettiamo in attesa.
        await h.TeamAsync(dir, "--as", "dev-1", "ack", "--all");
        var wait = h.TeamAsync(dir, "--as", "dev-1", "wait", "--timeout", "30");
        await Task.Delay(300);
        await h.StopServerAsync();
        var waited = await wait.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ServerUnreachable), waited.ExitCode);

        await h.StartServerAsync();

        var inbox = (await h.TeamAsync(dir, "--as", "tester", "--json", "inbox")).Json<List<MessageDto>>();
        Assert.Equal(sent.Id, Assert.Single(inbox).Id);
        var human2 = h.Http(h.Token(pid, "human"));
        var again = await human2.GetFromJsonAsync<TaskDto>(Routes.Fill(Routes.Task, ("projectId", pid), ("taskId", task.Number)), TeamJson.Options);
        Assert.Equal("dev-1", again!.Assignee);
        var contract = await human2.GetFromJsonAsync<ContractVersionDto>(Routes.Fill(Routes.Contract, ("projectId", pid), ("name", "auth-lib")), TeamJson.Options);
        Assert.Equal("login(user, pwd)", contract!.Content);

        // Lo scenario riprende: nuovo wait, nuovo messaggio.
        var resumed = h.TeamAsync(dir, "--as", "dev-1", "--json", "wait", "--timeout", "10");
        await Task.Delay(100);
        await h.TeamAsync(dir, "--as", "tester", "send", "dev-1", "dopo il riavvio", "--type", "bug");
        Assert.Single((await resumed).Json<List<MessageDto>>());
    }
}
