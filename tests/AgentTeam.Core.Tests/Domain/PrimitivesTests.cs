using AgentTeam.Contracts;
using AgentTeam.Core.Domain;
using Microsoft.Extensions.Time.Testing;

namespace AgentTeam.Core.Tests.Domain;

public class PrimitivesTests
{
    [Fact]
    public void Ids_are_valid_ulids_and_strictly_increasing_even_within_the_same_millisecond()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero));
        var ids = new UlidGenerator(time);

        var generated = Enumerable.Range(0, 1000).Select(_ => ids.NewId()).ToList();

        Assert.All(generated, id => Assert.Matches("^[0-9A-HJKMNP-TV-Z]{26}$", id));
        Assert.Equal(generated.OrderBy(x => x, StringComparer.Ordinal), generated);
        Assert.Equal(1000, generated.Distinct().Count());
    }

    [Fact]
    public void Ids_follow_the_clock()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero));
        var ids = new UlidGenerator(time);
        var first = ids.NewId();
        time.Advance(TimeSpan.FromSeconds(1));
        var second = ids.NewId();

        Assert.True(string.CompareOrdinal(first, second) < 0);
        Assert.Equal(time.GetUtcNow().ToUnixTimeMilliseconds(), Ulid.Parse(second).Time.ToUnixTimeMilliseconds());
    }

    [Fact]
    public void TeamException_carries_code_message_and_details()
    {
        var ex = TeamException.NotFound(ErrorCodes.AgentNotFound, "Agente 'x' non trovato", ("agent", "x"));

        Assert.Equal(ErrorCodes.AgentNotFound, ex.Code);
        Assert.Equal("Agente 'x' non trovato", ex.Message);
        Assert.Equal("x", ex.Details!["agent"]!.GetValue<string>());

        var dto = ex.ToDto();
        Assert.Equal(ex.Code, dto.Code);
        Assert.Equal(ex.Message, dto.Message);
    }
}
