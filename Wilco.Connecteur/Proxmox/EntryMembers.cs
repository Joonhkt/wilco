using System.Collections.Concurrent;
using System.Text.Json;
using Entities.Services;

namespace Wilco.Connecteur.Proxmox;

/// <summary>
///     Cluster members of each datacenter, learned from the reads going through the transport (GET /cluster/status, and
///     GET /nodes/{node}/certificates/info for the fingerprint of each member): they automatically become fallback entry doors
///     (<see cref="EntryDoorRules.MemberUrls" />), so that wilco reads and writes (same veto) through another node when the entry node
///     restarts. Nothing is learned from a response in error; a fingerprint is only learned through a door already verified by TLS. Thread-safe.
/// </summary>
public sealed class EntryMembers
{
    private readonly ConcurrentDictionary<string, State> _States = new();

    /// <summary>Known members (name, address) and learned fingerprints (by address) of a datacenter.</summary>
    public (IReadOnlyList<(string Name, string Ip)> Members, IReadOnlyDictionary<string, string> Fingerprints) Get(string datacenterId)
    {
        if (!_States.TryGetValue(datacenterId, out var state))
            return ([], new Dictionary<string, string>());
        lock (state)
            return (state.Members.ToList(), new Dictionary<string, string>(state.Fingerprints));
    }

    /// <summary>Successful read response: learns the members or the fingerprint of a member; true if something changed.</summary>
    public bool Observe(string datacenterId, string path, JsonElement envelope)
    {
        var trimmed = path.Trim('/');
        if (trimmed == "cluster/status")
        {
            var members = EntryDoorRules.ClusterMembers(envelope);
            if (members.Count == 0)
                return false;
            var state = _States.GetOrAdd(datacenterId, _ => new State());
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
            || !_States.TryGetValue(datacenterId, out var known))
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
    public IReadOnlyList<string> FingerprintsToLearn(string datacenterId, DateTimeOffset now, TimeSpan every)
    {
        if (!_States.TryGetValue(datacenterId, out var state))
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

    private sealed class State
    {
        public IReadOnlyList<(string Name, string Ip)> Members { get; set; } = [];
        public Dictionary<string, string> Fingerprints { get; } = new(StringComparer.Ordinal);
        public DateTimeOffset? LastAsked { get; set; }
    }
}
