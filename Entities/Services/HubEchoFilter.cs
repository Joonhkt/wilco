using System.Text.Json;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Discards the echoes of SignalR events (pure core, tested): a task or a job arrives twice when the person who launched it is also in
///     the datacenter group (broadcast to the group, then to the person), and the page that launched it already follows it without waiting
///     for the echo. An event identical to the last one received for the same task (or the same progress of a job) is not redistributed: a
///     single "Done" toast, a single reload.
/// </summary>
public sealed class HubEchoFilter(int capacity = 500)
{
    private readonly Lock _Lock = new();
    private readonly Dictionary<string, object> _Last = new(StringComparer.Ordinal);
    private readonly Queue<string> _Order = new();

    /// <summary>True if this task, in this exact state, has already been received (echo to ignore).</summary>
    public bool IsEcho(TaskDto task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return Seen("task:" + task.Upid, task);
    }

    /// <summary>True if this job, at exactly the same progress (steps, messages, tracking), has already been received.</summary>
    public bool IsEcho(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return Seen("job:" + job.Id, JsonSerializer.Serialize(job));
    }

    private bool Seen(string key, object state)
    {
        lock (_Lock)
        {
            if (_Last.TryGetValue(key, out var last) && Equals(last, state))
                return true;
            if (!_Last.ContainsKey(key))
            {
                _Order.Enqueue(key);
                while (_Order.Count > capacity)
                    _Last.Remove(_Order.Dequeue());
            }

            _Last[key] = state;
            return false;
        }
    }
}
