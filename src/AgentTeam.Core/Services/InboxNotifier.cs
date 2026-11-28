using System.Collections.Concurrent;
using AgentTeam.Core.Abstractions;

namespace AgentTeam.Core.Services;

/// <summary>Segnala le nuove consegne a chi è in attesa, senza polling sul database (research.md R4).</summary>
public sealed class InboxNotifier : IInboxNotifier
{
    private readonly ConcurrentDictionary<(string, string), Slot> _slots = new();

    public async Task WaitForSignalAsync(string projectId, string agent, CancellationToken ct)
    {
        var slot = _slots.GetOrAdd((projectId, agent), _ => new Slot());
        Task signal;
        lock (slot)
        {
            slot.Waiters++;
            signal = slot.Current.Task;
        }
        try
        {
            await signal.WaitAsync(ct);
        }
        finally
        {
            lock (slot)
            {
                slot.Waiters--;
            }
        }
    }

    public void Signal(string projectId, string agent)
    {
        if (!_slots.TryGetValue((projectId, agent), out var slot))
        {
            return;
        }
        TaskCompletionSource toComplete;
        lock (slot)
        {
            toComplete = slot.Current;
            slot.Current = NewSource();
        }
        toComplete.TrySetResult();
    }

    public int ActiveWaiters(string projectId, string agent)
    {
        if (!_slots.TryGetValue((projectId, agent), out var slot))
        {
            return 0;
        }
        lock (slot)
        {
            return slot.Waiters;
        }
    }

    private static TaskCompletionSource NewSource() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class Slot
    {
        public TaskCompletionSource Current { get; set; } = NewSource();
        public int Waiters { get; set; }
    }
}
