using System.Collections.Concurrent;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Services;

/// <summary>
///     Actual steps of the running Load report, in memory: the controller opens a reading (<see cref="Begin" />) under the identifier
///     chosen by the page, the service announces its steps (<see cref="Enter" />, <see cref="Percent" />, <see cref="Fail" />), the page re-reads them.
///     Without an open reading (MCP tool, zip), the announcements do nothing. No error text is kept, only the key of the failed step.
/// </summary>
public sealed class LoadReportProgressStore(TimeProvider time)
{
    private static readonly AsyncLocal<Run?> _Current = new();
    private static readonly TimeSpan _Keep = TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<string, Run> _Runs = new(StringComparer.Ordinal);

    /// <summary>Opens the reading <paramref name="readId" />; without an identifier, nothing is tracked. The reading closes on Dispose.</summary>
    public IDisposable Begin(string? readId, double expectedSeconds)
    {
        if (string.IsNullOrWhiteSpace(readId))
            return Scope.None;
        var now = time.GetUtcNow();
        foreach (var old in _Runs.Where(r => now - r.Value.Updated > _Keep).Select(r => r.Key).ToList())
            _Runs.TryRemove(old, out _);
        var run = new Run(now, expectedSeconds);
        _Runs[readId.Trim()] = run;
        _Current.Value = run;
        return new Scope(() =>
        {
            run.Finish(time.GetUtcNow());
            _Current.Value = null;
        });
    }

    /// <summary>Number of steps of the current reading.</summary>
    public void Plan(int total) => _Current.Value?.Plan(total, time.GetUtcNow());

    /// <summary>Moves to the next step.</summary>
    public void Enter(string key, string? datacenter) => _Current.Value?.Enter(key, datacenter, time.GetUtcNow());

    /// <summary>Known progress of the current step (0 to 100).</summary>
    public void Percent(int percent) => _Current.Value?.Percent(percent, time.GetUtcNow());

    /// <summary>The current step failed: it stays flagged until the end, the report continues.</summary>
    public void Fail() => _Current.Value?.Fail(false, time.GetUtcNow());

    /// <summary>The current datacenter is entirely unreadable: the report continues without it.</summary>
    public void FailDatacenter() => _Current.Value?.Fail(true, time.GetUtcNow());

    /// <summary>Skips steps that will not be done (unreadable datacenter).</summary>
    public void Skip(int steps) => _Current.Value?.Skip(steps, time.GetUtcNow());

    /// <summary>How far the reading <paramref name="readId" /> is; unknown: <c>Known</c> false.</summary>
    public LoadReportProgressDto Snapshot(string? readId)
    {
        if (string.IsNullOrWhiteSpace(readId) || !_Runs.TryGetValue(readId.Trim(), out var run))
            return new LoadReportProgressDto(false, false, 0, 0, "", null, null, false, null, null);
        return run.Snapshot(time.GetUtcNow());
    }

    private sealed class Scope(Action? close) : IDisposable
    {
        public static readonly Scope None = new(null);

        public void Dispose() => close?.Invoke();
    }

    private sealed class Run(DateTimeOffset started, double expectedSeconds)
    {
        private readonly DateTimeOffset _Started = started;
        private readonly double _Expected = expectedSeconds;
        private readonly Lock _Gate = new();
        private DateTimeOffset _Updated = started;
        private bool _Done;
        private int _Step;
        private int _Total;
        private string _Key = "";
        private string? _Datacenter;
        private int? _Percent;
        private string? _FailedKey;
        private string? _FailedDatacenter;
        private bool _FailedWhole;

        public DateTimeOffset Updated
        {
            get
            {
                lock (_Gate)
                    return _Updated;
            }
        }

        public void Plan(int total, DateTimeOffset now) => Change(now, () => _Total = total);

        public void Enter(string key, string? datacenter, DateTimeOffset now) => Change(now, () =>
        {
            _Step++;
            _Key = key;
            _Datacenter = LoadReportStepRules.NamesDatacenter(_Total) ? datacenter : null;
            _Percent = null;
        });

        public void Percent(int percent, DateTimeOffset now) => Change(now, () => _Percent = Math.Clamp(percent, 0, 100));

        public void Fail(bool whole, DateTimeOffset now) => Change(now, () =>
        {
            if (_FailedKey is not null)
                return;
            (_FailedKey, _FailedDatacenter, _FailedWhole) = (_Key, _Datacenter, whole);
        });

        public void Skip(int steps, DateTimeOffset now) => Change(now, () => _Step += Math.Max(0, steps));

        public void Finish(DateTimeOffset now) => Change(now, () => _Done = true);

        public LoadReportProgressDto Snapshot(DateTimeOffset now)
        {
            lock (_Gate)
            {
                var elapsed = (now - _Started).TotalSeconds;
                return new LoadReportProgressDto(true, _Done, Math.Min(_Step, _Total), _Total, _Key, _Datacenter, _Percent, _FailedKey is not null, _FailedKey,
                    _Done ? 0 : LoadReportEtaRules.RemainingSeconds(elapsed, _Expected), _FailedDatacenter, _FailedWhole);
            }
        }

        private void Change(DateTimeOffset now, Action change)
        {
            lock (_Gate)
            {
                change();
                _Updated = now;
            }
        }
    }
}
