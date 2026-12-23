using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Connecteur.Proxmox;

/// <summary>
///     Choice of the entry node of an access point (pure core: neither network nor system clock) among the main URL and the
///     fallback URLs, in the entered order. Shared by all the requests of the access point (one per HTTP client): thread-safe.
///     <list type="bullet">
///         <item>Requests go to the <b>active</b> URL: the main one as long as it answers, otherwise the last one that answered.</item>
///         <item>
///             A URL with a connection failure is set aside during <see cref="EntryFailoverDelays.Cooldown" />. If all are, a single attempt, on the
///             active URL: an entirely unreachable access point costs no more than with a single URL.
///         </item>
///         <item>
///             On a fallback URL, the main one is retried first every <see cref="EntryFailoverDelays.PrimaryRetry" /> (automatic return
///             after the node restarts); a health check that finds it reachable brings back to it immediately.
///         </item>
///     </list>
///     Only connection failures count (refusal, DNS, TLS, connection timeout, cut connection): a node that answers, even with an
///     HTTP error, is reachable.
/// </summary>
public sealed class EntryFailover
{
    private readonly Lock _Lock = new();
    private readonly TimeProvider _Time;
    private readonly Func<EntryFailoverDelays> _Delays;
    private readonly Func<IReadOnlyCollection<string>> _Avoided;
    private readonly DateTimeOffset?[] _DownSince;
    private readonly DateTimeOffset?[] _LastFailure;
    private readonly DateTimeOffset?[] _LastSuccess;
    private readonly string?[] _LastError;
    private int _Active;

    /// <param name="urls">Main URL then fallback URLs, in attempt order (at least one).</param>
    /// <param name="time">Clock (driven by the tests).</param>
    /// <param name="delays">Delays in use (settings read again at each choice: a change applies immediately), otherwise the defaults.</param>
    /// <param name="avoided">Nodes in maintenance (names, addresses): their URLs go last (<see cref="EntryDoorRules.Order" />).</param>
    public EntryFailover(IReadOnlyList<string> urls, TimeProvider time, Func<EntryFailoverDelays>? delays = null,
        Func<IReadOnlyCollection<string>>? avoided = null)
    {
        ArgumentOutOfRangeException.ThrowIfZero(urls.Count);
        Urls = urls;
        _Time = time;
        _Delays = delays ?? (() => EntryFailoverDelays.Default);
        _Avoided = avoided ?? (() => []);
        _DownSince = new DateTimeOffset?[urls.Count];
        _LastFailure = new DateTimeOffset?[urls.Count];
        _LastSuccess = new DateTimeOffset?[urls.Count];
        _LastError = new string?[urls.Count];
    }

    public IReadOnlyList<string> Urls { get; }

    /// <summary>Successful read (path, whole response), seen by the transport: learning of the cluster members (<see cref="EntryMembers" />).</summary>
    public Action<string, JsonElement>? Observer { get; init; }

    /// <summary>Index of the URL currently serving the requests.</summary>
    public int Active
    {
        get
        {
            lock (_Lock)
                return _Active;
        }
    }

    public string ActiveUrl => Urls[Active];

    /// <summary>Attempt order of the URLs (indexes in <see cref="Urls" />) for the next request; never empty.</summary>
    public IReadOnlyList<int> Plan()
    {
        if (Urls.Count == 1)
            return [0];

        lock (_Lock)
        {
            var now = _Time.GetUtcNow();
            var preferred = _Active != 0 && PrimaryRetryDue(now) ? 0 : _Active;
            var plan = new List<int>(Urls.Count);
            if (Available(preferred, now))
                plan.Add(preferred);
            for (var i = 0; i < Urls.Count; i++)
            {
                if (i != preferred && Available(i, now))
                    plan.Add(i);
            }

            if (plan.Count == 0)
                return [_Active];
            // A node in maintenance goes as a last resort: it restarts, another door answers.
            var avoided = _Avoided();
            if (avoided.Count == 0)
                return plan;
            var order = EntryDoorRules.Order(plan.Select(i => Urls[i]).ToList(), avoided);
            return order.Select(i => plan[i]).ToList();
        }
    }

    /// <summary>
    ///     Response obtained through URL <paramref name="index" /> (request or check); true if it becomes the active URL. We come back to
    ///     the main one as soon as it answers; an active fallback URL is only left if it is down.
    /// </summary>
    public bool Succeeded(int index)
    {
        lock (_Lock)
        {
            _DownSince[index] = null;
            _LastError[index] = null;
            _LastSuccess[index] = _Time.GetUtcNow();
            if (index == _Active || (index != 0 && _DownSince[_Active] is null))
                return false;
            _Active = index;
            return true;
        }
    }

    /// <summary>Connection failure on URL <paramref name="index" />; true if it was answering until then (first failure, to log).</summary>
    public bool Failed(int index, string reason)
    {
        lock (_Lock)
        {
            var now = _Time.GetUtcNow();
            var first = _DownSince[index] is null;
            _DownSince[index] ??= now;
            _LastFailure[index] = now;
            _LastError[index] = reason;
            return first;
        }
    }

    /// <summary>State of each URL, in order (access point page).</summary>
    public IReadOnlyList<EntryPointStatusDto> Snapshot()
    {
        lock (_Lock)
        {
            return Urls.Select((url, i) => new EntryPointStatusDto
            {
                Url = url,
                Active = i == _Active,
                DownSince = _DownSince[i],
                LastFailure = _DownSince[i] is null ? null : _LastFailure[i],
                LastError = _LastError[i],
                LastSuccess = _LastSuccess[i]
            }).ToList();
        }
    }

    private bool Available(int index, DateTimeOffset now) => _DownSince[index] is null || now - _LastFailure[index] >= _Delays().Cooldown;

    private bool PrimaryRetryDue(DateTimeOffset now) => _DownSince[0] is null || now - _LastFailure[0] >= _Delays().PrimaryRetry;
}

/// <summary>Delays of the failover between entry nodes ("Connection to Proxmox" settings).</summary>
/// <param name="Cooldown">Duration during which a failed URL is no longer tried (unless all are).</param>
/// <param name="PrimaryRetry">Interval for returning to the main URL when a fallback URL serves the requests.</param>
public sealed record EntryFailoverDelays(TimeSpan Cooldown, TimeSpan PrimaryRetry)
{
    /// <summary>Setting defaults.</summary>
    public static EntryFailoverDelays Default { get; } = new(
        TimeSpan.FromSeconds(SettingRules.AsInteger(ProxmoxSettings.EntryCooldownSeconds, ProxmoxSettings.EntryCooldownSeconds.Default)),
        TimeSpan.FromSeconds(SettingRules.AsInteger(ProxmoxSettings.PrimaryRetrySeconds, ProxmoxSettings.PrimaryRetrySeconds.Default)));
}
