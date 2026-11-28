using System.Net.Http.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Rest;

public class ContractsReservationsBoardTests
{
    [Fact]
    public async Task Contracts_over_rest()
    {
        await using var app = await TestApp.StartAsync();
        var pid = (await app.InitProjectAsync()).Project.Id;
        var (lib, _) = await app.JoinAsync(pid, "lib-dev");
        var (fe, _) = await app.JoinAsync(pid, "fe-dev");

        var v1 = await lib.PostJsonAsync(Api.P(Routes.ContractVersions, pid, ("name", "auth-lib")), new PublishContractRequest { Content = "v1" });
        Assert.Equal(201, (int)v1.StatusCode);
        Assert.Equal(204, (int)(await fe.PostAsync(Api.P(Routes.ContractSubscribe, pid, ("name", "auth-lib")), null)).StatusCode);
        await lib.PostJsonAsync(Api.P(Routes.ContractVersions, pid, ("name", "auth-lib")), new PublishContractRequest { Content = "v2", Summary = "otp" });

        Assert.Equal("v2", (await fe.GetFromJsonAsync<ContractVersionDto>(Api.P(Routes.Contract, pid, ("name", "auth-lib")), TeamJson.Options))!.Content);
        Assert.Equal("v1", (await fe.GetFromJsonAsync<ContractVersionDto>(Api.P(Routes.Contract, pid, ("name", "auth-lib")) + "?version=1", TeamJson.Options))!.Content);
        Assert.Equal(["fe-dev"], Assert.Single((await fe.GetFromJsonAsync<List<ContractDto>>(Api.P(Routes.Contracts, pid), TeamJson.Options))!).Subscribers);
        Assert.Equal(MessageType.Contract, Assert.Single((await fe.GetFromJsonAsync<List<MessageDto>>(Api.P(Routes.Inbox, pid), TeamJson.Options))!).Type);
        Assert.Equal(204, (int)(await fe.DeleteAsync(Api.P(Routes.ContractSubscribe, pid, ("name", "auth-lib")))).StatusCode);
        await HttpAssert.ErrorAsync(await fe.GetAsync(Api.P(Routes.Contract, pid, ("name", "nope"))), 404, ErrorCodes.ContractNotFound);
    }

    [Fact]
    public async Task Reservations_over_rest()
    {
        await using var app = await TestApp.StartAsync();
        var pid = (await app.InitProjectAsync()).Project.Id;
        var (d1, _) = await app.JoinAsync(pid, "dev-1");
        var (d2, _) = await app.JoinAsync(pid, "dev-2");

        var r = await d1.PostJsonAsync(Api.P(Routes.Reservations, pid), new ReserveFilesRequest { Patterns = ["src/auth/**"] });
        Assert.Equal(201, (int)r.StatusCode);
        var reservation = await r.ReadAsync<ReservationDto>();
        var conflict = await d2.PostJsonAsync(Api.P(Routes.Reservations, pid), new ReserveFilesRequest { Patterns = ["src/auth/login.cs"] });
        var error = await HttpAssert.ErrorAsync(conflict, 409, ErrorCodes.ReservationConflict);
        Assert.Equal("dev-1", error.Details!["conflicts"]![0]!["agent"]!.GetValue<string>());

        Assert.Single((await d2.GetFromJsonAsync<List<ReservationDto>>(Api.P(Routes.Reservations, pid), TeamJson.Options))!);
        await HttpAssert.ErrorAsync(await d2.DeleteAsync(Api.P(Routes.Reservation, pid, ("reservationId", reservation.Id))), 401, ErrorCodes.Unauthorized);
        Assert.Equal(204, (int)(await d1.DeleteAsync(Api.P(Routes.Reservation, pid, ("reservationId", reservation.Id)))).StatusCode);
        Assert.Empty((await d2.GetFromJsonAsync<List<ReservationDto>>(Api.P(Routes.Reservations, pid), TeamJson.Options))!);
    }

    [Fact]
    public async Task Board_patch_and_project_name_conflict()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync("shop");
        var human = app.ClientWithToken(init.HumanToken);

        var patched = await human.PatchAsJsonAsync(Api.P(Routes.ProjectBoard, init.Project.Id),
            new BoardConfigDto { Provider = BoardProvider.Local, Settings = new() { ["k"] = "v" } }, TeamJson.Options);
        Assert.Equal("v", (await patched.ReadAsync<ProjectDto>()).Board.Settings!["k"]);
        var gh = await human.PatchAsJsonAsync(Api.P(Routes.ProjectBoard, init.Project.Id), new BoardConfigDto { Provider = BoardProvider.Github }, TeamJson.Options);
        await HttpAssert.ErrorAsync(gh, 400, ErrorCodes.ValidationError);

        var dup = await app.Client.PostJsonAsync(Routes.Projects, new InitProjectRequest { Name = "shop" });
        var error = await HttpAssert.ErrorAsync(dup, 409, ErrorCodes.ProjectNameConflict);
        Assert.Equal("shop-2", error.Details!["suggestion"]!.GetValue<string>());
    }
}
