using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.SignalR.Client;

namespace Wilco.Services;

/// <summary>
///     Live subscriptions of a circuit, carried by the single hub connection (<see cref="HubService" />): each
///     tile or card subscribes to what it displays (datacenter, node, VM) and unsubscribes when it disappears. Counted subscriptions: a target
///     followed by two cards is only left when the second one leaves; taken up again by themselves as soon as the connection is ready (first
///     start, reconnection). Received readings go through <see cref="SampleReceived" />.
/// </summary>
internal sealed class LiveClient : IDisposable
{
    private readonly HubService _Hub;
    private readonly ILogger<LiveClient> _Logger;
    private readonly Lock _Lock = new();
    private readonly Dictionary<LiveTarget, int> _Counts = [];

    public LiveClient(HubService hub, ILogger<LiveClient> logger)
    {
        _Hub = hub;
        _Logger = logger;
        _Hub.LiveSampleReceived += OnSample;
        _Hub.Connected += ResubscribeAsync;
    }

    /// <summary>Reading of a datacenter, reduced to what this circuit follows and is allowed to see.</summary>
    public event Action<LiveSampleDto>? SampleReceived;

    /// <summary>Subscriptions taken up again on a ready connection: history and rate sent back by the hub.</summary>
    public event Action<LiveSubscribeResult>? Resubscribed;

    /// <summary>
    ///     Subscribes; returns the history in memory and what is refused, or null if the connection is not ready (taken up again as soon as it is,
    ///     <see cref="Resubscribed" />).
    /// </summary>
    public async Task<LiveSubscribeResult?> SubscribeAsync(IReadOnlyList<LiveTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        lock (_Lock)
        {
            foreach (var target in targets)
                _Counts[target] = _Counts.GetValueOrDefault(target) + 1;
        }

        if (_Hub.OpenConnection is not { } connection)
            return null;
        try
        {
            return await connection.InvokeAsync<LiveSubscribeResult>(HubMethods.LiveSubscribe, targets);
        }
        catch (Exception ex) when (ex is not ObjectDisposedException)
        {
            _Logger.LogDebug("Abonnement au direct pas transmis ({Message}) : repris à la reconnexion", ex.Message);
            return null;
        }
    }

    /// <summary>Leaves these targets; those still followed by another card stay.</summary>
    public async Task UnsubscribeAsync(IReadOnlyList<LiveTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var gone = new List<LiveTarget>();
        lock (_Lock)
        {
            foreach (var target in targets.Where(_Counts.ContainsKey))
            {
                if (--_Counts[target] > 0)
                    continue;
                _Counts.Remove(target);
                gone.Add(target);
            }
        }

        if (gone.Count == 0 || _Hub.OpenConnection is not { } connection)
            return;
        try
        {
            await connection.InvokeAsync(HubMethods.LiveUnsubscribe, gone);
        }
        catch (Exception ex) when (ex is not ObjectDisposedException)
        {
            _Logger.LogDebug("Désabonnement du direct pas transmis ({Message})", ex.Message);
        }
    }

    public void Dispose()
    {
        _Hub.LiveSampleReceived -= OnSample;
        _Hub.Connected -= ResubscribeAsync;
    }

    private void OnSample(LiveSampleDto sample) => SampleReceived?.Invoke(sample);

    private async Task ResubscribeAsync()
    {
        List<LiveTarget> targets;
        lock (_Lock)
            targets = [.. _Counts.Keys];
        if (targets.Count == 0 || _Hub.OpenConnection is not { } connection)
            return;
        var result = await connection.InvokeAsync<LiveSubscribeResult>(HubMethods.LiveSubscribe, targets);
        Resubscribed?.Invoke(result);
    }
}
