using System.Globalization;
using System.Text.Json;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

internal static class RunnerUsage
{
    internal static async Task<UsageSnapshot?> ReadAsync(CommandContext ctx, string id, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            if (ctx.Agent != Identity.Human || ctx.Credentials.Get(id, ctx.Agent, ctx.ServerUrl) is not { } token)
            {
                return null;
            }
            using var api = Client.TeamApiClient.Create(ctx.Env, ctx.ServerUrl, token);
            var snapshot = await api.UsageAsync(id, timeout.Token);
            return snapshot.Agents is not null && snapshot.AsOf != default ? snapshot : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex) when (ex is CliException or JsonException or IOException or HttpRequestException)
        {
            return null;
        }
    }

    internal static string Format(UsageSummary? data)
    {
        if (data is not { Tokens: { } t, Coverage: { } coverage, Holds: { } holds })
        {
            return "usage unavailable";
        }
        string Metric(string key, decimal? value) => (value, coverage.GetValueOrDefault(key)) switch
        {
            (decimal n, "complete") => n.ToString(CultureInfo.InvariantCulture),
            (decimal n, "partial") => n.ToString(CultureInfo.InvariantCulture) + " (partial)",
            _ => "unknown",
        };
        var pauses = string.Join(", ", holds.OfType<UsageHold>().Select(h =>
            new string((h.Reason ?? "").Where(c => !char.IsControl(c)).ToArray()) +
            (h.RetryAt is { } retry ? $" until {retry.UtcDateTime:u}" : "")));
        return $"input={Metric("input", t.Input)} cacheRead={Metric("cacheRead", t.CacheRead)} " +
            $"cacheWrite={Metric("cacheWrite", t.CacheWrite)} output={Metric("output", t.Output)} " +
            $"total={Metric("total", t.Total)} estimatedUsd={Metric("estimatedUsd", data.EstimatedUsd)} " +
            $"context={Metric("contextTokens", data.ContextTokens)} turns/day={data.TurnsToday} turns/hour={data.TurnsLastHour}" +
            (pauses.Length == 0 ? "" : $" paused: {pauses}");
    }
}
