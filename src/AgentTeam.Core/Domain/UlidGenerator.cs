using AgentTeam.Core.Abstractions;

namespace AgentTeam.Core.Domain;

/// <summary>
/// Generatore ULID monotono: nello stesso millisecondo incrementa la parte casuale, così l'ordine
/// lessicografico coincide con l'ordine di generazione (research.md R7).
/// </summary>
public sealed class UlidGenerator(TimeProvider time) : IIdGenerator
{
    private readonly Lock _lock = new();
    private Ulid _last;

    public string NewId()
    {
        lock (_lock)
        {
            var candidate = Ulid.NewUlid(time.GetUtcNow());
            if (candidate.CompareTo(_last) <= 0)
            {
                candidate = Increment(_last);
            }
            _last = candidate;
            return candidate.ToString();
        }
    }

    private static Ulid Increment(Ulid value)
    {
        Span<byte> bytes = stackalloc byte[16];
        value.TryWriteBytes(bytes);
        for (var i = 15; i >= 0; i--)
        {
            if (++bytes[i] != 0)
            {
                break;
            }
        }
        return new Ulid(bytes);
    }
}
