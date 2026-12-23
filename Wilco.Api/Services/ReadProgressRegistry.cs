using Entities.Models;

namespace Wilco.Api.Services;

/// <summary>
///     Progress of background reads (Docker, web ports) for the task banner: a read announces what it will read, then
///     each element read; it disappears once everything is read. Several reads with the same name add up (hosts read in parallel).
/// </summary>
public interface IReadProgress
{
    void Begin(string name, string unit, int total);
    void Step(string name);
    IReadOnlyList<ReadProgressDto> Snapshot();
}

internal sealed class ReadProgressRegistry : IReadProgress
{
    private readonly Lock _Lock = new();
    private readonly Dictionary<string, (string Unit, int Done, int Total)> _Reads = new(StringComparer.Ordinal);

    public void Begin(string name, string unit, int total)
    {
        if (total <= 0)
            return;
        lock (_Lock)
        {
            var current = _Reads.GetValueOrDefault(name, (Unit: unit, Done: 0, Total: 0));
            _Reads[name] = (unit, current.Done, current.Total + total);
        }
    }

    public void Step(string name)
    {
        lock (_Lock)
        {
            if (!_Reads.TryGetValue(name, out var current))
                return;
            if (current.Done + 1 >= current.Total)
                _Reads.Remove(name);
            else
                _Reads[name] = (current.Unit, current.Done + 1, current.Total);
        }
    }

    public IReadOnlyList<ReadProgressDto> Snapshot()
    {
        lock (_Lock)
            return [.. _Reads.Select(r => new ReadProgressDto(r.Key, r.Value.Unit, r.Value.Done, r.Value.Total))];
    }
}
