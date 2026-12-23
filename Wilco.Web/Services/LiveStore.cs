using Entities.Models;
using Entities.Services;

namespace Wilco.Services;

/// <summary>
///     Live readings of a circuit, per datacenter, for the card and tile charts: subscriptions through <see cref="WatchAsync" />
///     (given back when whatever took them closes), history merged on subscription, kept over the longest requested window (5 min
///     for the small charts, that of the open detail window). Each datacenter keeps an immutable array, replaced at each reading:
///     components read it without a lock. <see cref="Changed" /> says which datacenter has moved.
/// </summary>
internal sealed class LiveStore : IDisposable
{
    /// <summary>Window of the small charts (last 5 minutes).</summary>
    public const int SparkMinutes = 5;

    private readonly LiveClient _Client;
    private readonly Lock _Lock = new();
    private readonly Dictionary<string, LiveSampleDto[]> _Samples = new(StringComparer.Ordinal);
    private readonly List<int> _Keeps = [];
    private readonly Dictionary<string, DateTimeOffset> _Drawn = new(StringComparer.Ordinal);
    private readonly HashSet<string> _Missed = new(StringComparer.Ordinal);
    private readonly TimeProvider _Time;

    public LiveStore(LiveClient client, TimeProvider? time = null)
    {
        _Client = client;
        _Time = time ?? TimeProvider.System;
        _Client.SampleReceived += OnSample;
        _Client.Resubscribed += Apply;
    }

    /// <summary>A datacenter has received a reading (or its history): its id.</summary>
    public event Action<string>? Changed;

    /// <summary>Rate of the readings (seconds), given by the hub on subscription.</summary>
    public int RhythmSeconds { get; private set; } = 3;

    /// <summary>Delay chosen by the person (null: that of the server); the charts are not redrawn more often.</summary>
    public int? ChosenSeconds { get; private set; }

    /// <summary>Has the person's choice been read from the browser (only once per session)?</summary>
    public bool ChoiceLoaded { get; set; }

    /// <summary>Displayed delay: the person's choice, never below that of the server.</summary>
    public int DisplaySeconds => LiveRhythm.Effective(ChosenSeconds, RhythmSeconds);

    /// <summary>The chosen delay has changed (the pills redraw; the charts follow at the next reading).</summary>
    public event Action? ChoiceChanged;

    /// <summary>Changes the displayed delay.</summary>
    public void Choose(int? seconds)
    {
        ChosenSeconds = LiveRhythm.Normalize(seconds);
        ChoiceChanged?.Invoke();
    }

    /// <summary>
    ///     Subscribes to these targets and keeps their readings over at least <paramref name="minutes" />; the subscription is given back by
    ///     <see cref="LiveWatch.DisposeAsync" />.
    /// </summary>
    public async Task<LiveWatch> WatchAsync(IReadOnlyList<LiveTarget> targets, int minutes = SparkMinutes)
    {
        ArgumentNullException.ThrowIfNull(targets);
        lock (_Lock)
            _Keeps.Add(minutes);
        var watch = new LiveWatch(this, targets, minutes);
        if (targets.Count == 0)
            return watch;
        if (await _Client.SubscribeAsync(targets) is { } result)
            Apply(result);
        return watch;
    }

    /// <summary>Response of a subscription (right away, or taken up again on a ready connection): rate and history in the hub's memory.</summary>
    private void Apply(LiveSubscribeResult result)
    {
        if (result.RhythmSeconds > 0)
            RhythmSeconds = result.RhythmSeconds;
        foreach (var group in result.History.GroupBy(s => s.DatacenterId, StringComparer.Ordinal))
        {
            Merge(group.Key, [.. group]);
            Changed?.Invoke(group.Key);
        }
    }

    /// <summary>Kept readings of a datacenter, oldest to most recent (immutable array, not to be modified).</summary>
    public IReadOnlyList<LiveSampleDto> Samples(string datacenterId)
    {
        lock (_Lock)
            return _Samples.GetValueOrDefault(datacenterId) ?? [];
    }

    public void Dispose()
    {
        _Client.SampleReceived -= OnSample;
        _Client.Resubscribed -= Apply;
    }

    internal async Task ReleaseAsync(LiveWatch watch)
    {
        lock (_Lock)
            _Keeps.Remove(watch.Minutes);
        if (watch.Targets.Count > 0)
            await _Client.UnsubscribeAsync(watch.Targets);
    }

    /// <summary>Hidden tab: readings kept, nothing is redrawn or sent to the browser.</summary>
    public bool Paused { get; private set; }

    /// <summary>Tab shown or hidden (js/live-spark.js); shown again: each datacenter read in the meantime redraws once.</summary>
    public void SetVisible(bool visible)
    {
        string[] resumed;
        lock (_Lock)
        {
            Paused = !visible;
            if (Paused)
                return;
            resumed = [.. _Missed];
            _Missed.Clear();
        }

        foreach (var datacenterId in resumed)
            Changed?.Invoke(datacenterId);
    }

    private void OnSample(LiveSampleDto sample)
    {
        Merge(sample.DatacenterId, [sample]);
        // Chosen delay slower than the reading: all the readings are kept, only the redraw waits.
        var now = _Time.GetUtcNow();
        lock (_Lock)
        {
            var due = LiveRhythm.Due(_Drawn.TryGetValue(sample.DatacenterId, out var last) ? last : null, now, DisplaySeconds);
            if (!LiveRhythm.Redraw(Paused, due, sample.Reachable))
            {
                if (Paused)
                    _Missed.Add(sample.DatacenterId);
                return;
            }

            _Drawn[sample.DatacenterId] = now;
        }

        Changed?.Invoke(sample.DatacenterId);
    }

    // An already kept reading (same time) is replaced: the history of a new subscription also covers what the others were following.
    private void Merge(string datacenterId, IReadOnlyList<LiveSampleDto> incoming)
    {
        lock (_Lock)
        {
            var kept = _Samples.GetValueOrDefault(datacenterId) ?? [];
            IEnumerable<LiveSampleDto> all = incoming.Count == 1 && (kept.Length == 0 || kept[^1].At < incoming[0].At)
                ? kept.Append(incoming[0])
                : kept.Where(k => incoming.All(i => i.At != k.At)).Concat(incoming).OrderBy(s => s.At);
            var minutes = _Keeps.Count == 0 ? SparkMinutes : Math.Max(SparkMinutes, _Keeps.Max());
            var latest = incoming.Max(s => s.At);
            var from = latest - TimeSpan.FromMinutes(minutes) - TimeSpan.FromSeconds(RhythmSeconds * 2);
            _Samples[datacenterId] = [.. all.Where(s => s.At >= from)];
        }
    }
}

/// <summary>Subscription of a card, tile or window to the live readings; giving it back leaves it.</summary>
internal sealed class LiveWatch(LiveStore store, IReadOnlyList<LiveTarget> targets, int minutes) : IAsyncDisposable
{
    private bool _Disposed;

    public IReadOnlyList<LiveTarget> Targets { get; } = targets;

    public int Minutes { get; } = minutes;

    public async ValueTask DisposeAsync()
    {
        if (_Disposed)
            return;
        _Disposed = true;
        await store.ReleaseAsync(this);
    }
}
