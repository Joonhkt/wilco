using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Entities.Services;

namespace Wilco.Connecteur.Proxmox;

/// <summary>
///     Cluster members of each datacenter, learned from the reads going through the transport (GET /cluster/status, and
///     GET /nodes/{node}/certificates/info for the fingerprint of each member): they automatically become fallback entry doors
///     (<see cref="EntryDoorRules.MemberUrls" />), so that wilco reads and writes (same veto) through another node when the entry node
///     restarts. They are only worth something for the addresses entered when they were learned: with others, it may be another cluster, and they are
///     forgotten. Nothing is learned from a response in error; a fingerprint is only learned through a door already verified by TLS. Thread-safe.
/// </summary>
public sealed class EntryMembers
{
    private readonly ConcurrentDictionary<string, State> _States = new();

    /// <summary>Known members (name, address) and learned fingerprints (by address) of a datacenter, for the addresses entered.</summary>
    public (IReadOnlyList<(string Name, string Ip)> Members, IReadOnlyDictionary<string, string> Fingerprints) Get(string datacenterId,
        IReadOnlyList<string> entered)
    {
        if (!TryGet(datacenterId, entered, out var state))
            return ([], new Dictionary<string, string>());
        lock (state)
            return (state.Members.ToList(), new Dictionary<string, string>(state.Fingerprints));
    }

    /// <summary>Successful read response: learns the members or the fingerprint of a member; true if something changed.</summary>
    public bool Observe(string datacenterId, IReadOnlyList<string> entered, string path, JsonElement envelope)
    {
        var trimmed = path.Trim('/');
        if (trimmed == "cluster/status")
        {
            var members = EntryDoorRules.ClusterMembers(envelope);
            if (members.Count == 0)
                return false;
            var state = _States.AddOrUpdate(datacenterId, _ => new State(entered), (_, known) => known.IsFor(entered) ? known : new State(entered));
            lock (state)
            {
                if (state.Members.SequenceEqual(members))
                    return false;
                state.Members = members;
                return true;
            }
        }

        var parts = trimmed.Split('/');
        if (parts is not ["nodes", var node, "certificates", "info"] || EntryDoorRules.ServedFingerprint(envelope) is not { } fingerprint
            || !TryGet(datacenterId, entered, out var known))
            return false;
        lock (known)
        {
            if (known.Members.FirstOrDefault(m => m.Name == Uri.UnescapeDataString(node)) is not { Ip: { Length: > 0 } ip })
                return false;
            var host = EntryDoorRules.BareHost(ip);
            if (known.Fingerprints.TryGetValue(host, out var current) && string.Equals(current, fingerprint, StringComparison.OrdinalIgnoreCase))
                return false;
            known.Fingerprints[host] = fingerprint;
            return true;
        }
    }

    /// <summary>Members whose fingerprint remains to be learned (at most one request per <paramref name="every" /> and per datacenter).</summary>
    public IReadOnlyList<string> FingerprintsToLearn(string datacenterId, IReadOnlyList<string> entered, DateTimeOffset now, TimeSpan every)
    {
        if (!TryGet(datacenterId, entered, out var state))
            return [];
        lock (state)
        {
            var missing = state.Members.Where(m => !state.Fingerprints.ContainsKey(EntryDoorRules.BareHost(m.Ip))).Select(m => m.Name).ToList();
            if (missing.Count == 0 || state.LastAsked is { } last && now - last < every)
                return [];
            state.LastAsked = now;
            return missing;
        }
    }

    private bool TryGet(string datacenterId, IReadOnlyList<string> entered, [NotNullWhen(true)] out State? state) =>
        _States.TryGetValue(datacenterId, out state) && state.IsFor(entered);

    private sealed class State(IReadOnlyList<string> entered)
    {
        public bool IsFor(IReadOnlyList<string> addresses) => entered.SequenceEqual(addresses, StringComparer.Ordinal);
        public IReadOnlyList<(string Name, string Ip)> Members { get; set; } = [];
        public Dictionary<string, string> Fingerprints { get; } = new(StringComparer.Ordinal);
        public DateTimeOffset? LastAsked { get; set; }
    }
}
