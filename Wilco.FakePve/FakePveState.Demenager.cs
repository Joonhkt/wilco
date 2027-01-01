using System.Globalization;
using System.Text.Json;

namespace Wilco.FakePve;

/// <summary>
///     Relocate: remote_migrate to another fake cluster. Like Proxmox, the VM is born locked at the destination as soon as the copy
///     starts (qmtunnel task) and runs at the destination when it ends; the original stays stopped at the source, locked "migrate" (delete=0).
/// </summary>
public sealed partial class FakePveState
{
    private bool _CopyTasksHidden;
    private readonly HashSet<int> _Unlisted = [];

    /// <summary>Tests: the status of the copy tasks is no longer found ("no such task") although they go on, then found again.</summary>
    internal void HideCopyTasks(bool hidden)
    {
        lock (_Lock)
            _CopyTasksHidden = hidden;
    }

    /// <summary>Tests: a VM that still exists is missing from the list of the cluster (GET /cluster/resources), then back in it.</summary>
    internal void Unlist(int vmId, bool missing)
    {
        lock (_Lock)
            _ = missing ? _Unlisted.Add(vmId) : _Unlisted.Remove(vmId);
    }

    /// <summary>Configuration sent to the destination: disks on the target storage, network cards on the target bridges (under lock).</summary>
    internal (Dictionary<string, string> Config, bool Running) PrepareRemoteMigration(FakeGuest g, bool online, bool restart, string storageMap, string bridgeMap)
    {
        lock (_Lock)
        {
            Tick();
            if (g.Lock is not null)
                throw new FakePveException(500, $"VM is locked ({g.Lock})");
            if (g.Template)
                throw new FakePveException(500, "can't migrate template");
            var running = g.Status == "running";
            if (running && g.Type == "qemu" && !online)
                throw new FakePveException(500, "can't migrate running VM without --online");
            if (running && g.Type == "lxc" && !restart)
                throw new FakePveException(500, "CT is running - use online migration");
            if (g.Config.Keys.Any(k => k.StartsWith("hostpci", StringComparison.Ordinal)))
                throw new FakePveException(500, "can't migrate VM which uses local devices: hostpci0");

            var storages = StorageMap(storageMap);
            var bridges = StorageMap(bridgeMap);
            var config = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (key, value) in g.Config.Where(c => c.Key is not ("digest" or "lock")))
            {
                var mapped = value;
                var spec = value.Split(',')[0];
                var colon = spec.IndexOf(':', StringComparison.Ordinal);
                if (colon > 0 && _Storages.Any(s => s.Id == spec[..colon]) && !spec.Contains(":iso/", StringComparison.Ordinal)
                    && (Disk(key) || value.Contains("cloudinit", StringComparison.Ordinal)))
                {
                    var target = Mapped(storages, spec[..colon]) ?? throw new FakePveException(400, $"target-storage: no mapping for '{spec[..colon]}'");
                    mapped = target + value[colon..];
                }
                else if (NetKeyRegex().IsMatch(key))
                {
                    mapped = string.Join(',', value.Split(',').Select(part => part.StartsWith("bridge=", StringComparison.Ordinal)
                        ? "bridge=" + (Mapped(bridges, part[7..]) ?? part[7..])
                        : part));
                }

                config[key] = mapped;
            }

            return (config, running);
        }
    }

    /// <summary>Copy task at the source: the VM stops at the end and stays locked "migrate" (kept, delete=0).</summary>
    internal string RemoteMigrate(FakeGuest g, string remoteHost, int targetVmId, bool running)
    {
        lock (_Lock)
        {
            g.Lock = "migrate";
            var upid = NewTask(g.Node, g.Type == "lxc" ? "vzmigrate" : "qmigrate", g.VmId.ToString(CultureInfo.InvariantCulture), () =>
            {
                g.Status = "stopped";
                g.Lock = "migrate";
            }, $"{Stamp()} remote migration of VM {g.VmId} to remote cluster '{remoteHost}' as VM {targetVmId}", (Options.CopyDuration ?? Options.TaskDuration) * 1.2);
            var task = _Tasks.First(t => t.Upid == upid);
            task.Log.Add($"{Stamp()} starting migration of {(g.Type == "lxc" ? "CT" : "VM")} {g.VmId} to node '{remoteHost}' ({remoteHost})");
            task.Log.Add(running ? $"{Stamp()} starting online/live migration" : $"{Stamp()} offline migration of disks");
            return upid;
        }
    }

    /// <summary>
    ///     Arrival of a VM from another cluster (POST …/mtunnel): token with Sys.Incoming, free number, storages present; the VM is born
    ///     locked, the qmtunnel task unlocks it (and starts it if it was running at the source) at the end of the copy.
    /// </summary>
    internal Dictionary<string, object?> ReceiveRemote(string node, string type, int vmId, IReadOnlyDictionary<string, string> config, bool running)
    {
        lock (_Lock)
        {
            Tick();
            EnsureNode(node);
            EnsureAllowed("/", "Sys.Incoming");
            EnsureAllowed($"/vms/{vmId}", "VM.Allocate");
            if (_Guests.Any(g => g.VmId == vmId))
                throw new FakePveException(500, $"unable to create VM {vmId} - VM {vmId} already exists");
            foreach (var (key, value) in config)
            {
                var spec = value.Split(',')[0];
                var colon = spec.IndexOf(':', StringComparison.Ordinal);
                if (colon <= 0 || !(Disk(key) || value.Contains("cloudinit", StringComparison.Ordinal)) || spec.Contains(":iso/", StringComparison.Ordinal))
                    continue;
                var id = spec[..colon];
                if (!_Storages.Any(s => s.Id == id && s.IsOn(node) && s.Accepts(type == "lxc" ? "rootdir" : "images")))
                    throw new FakePveException(500, $"storage '{id}' is not available on node '{node}'");
            }

            var guest = new FakeGuest { VmId = vmId, Type = type, Node = node, Status = "stopped", Lock = "migrate" };
            foreach (var (key, value) in config)
                guest.Config[key] = value;
            _Guests.Add(guest);
            var upid = NewTask(node, "qmtunnel", vmId.ToString(CultureInfo.InvariantCulture), () =>
            {
                guest.Lock = null;
                if (running)
                {
                    guest.Status = "running";
                    guest.StartedAt = DateTimeOffset.UtcNow;
                }
            }, $"{Stamp()} received remote migration of VM {vmId}", Options.CopyDuration ?? Options.TaskDuration);
            return new Dictionary<string, object?> { ["ticket"] = $"PVETUNNEL:{vmId}:{Guid.NewGuid():N}", ["upid"] = upid, ["socket"] = $"/run/qemu-server/{vmId}.mtunnel" };
        }
    }

    private static bool Disk(string key) =>
        key == "rootfs" || key.StartsWith("mp", StringComparison.Ordinal) || key.StartsWith("scsi", StringComparison.Ordinal)
        || key.StartsWith("virtio", StringComparison.Ordinal) || key.StartsWith("sata", StringComparison.Ordinal) || key.StartsWith("ide", StringComparison.Ordinal)
        || key.StartsWith("efidisk", StringComparison.Ordinal) || key.StartsWith("tpmstate", StringComparison.Ordinal);

    private static string? Mapped(Dictionary<string, string> map, string source) =>
        map.GetValueOrDefault(source) ?? (map.GetValueOrDefault("*") is { } all ? all == "1" ? source : all : null);
}

/// <summary>
///     Calls from one fake cluster to another (FAKEPVE_PEERS): what the real remote_migrate does through its tunnel (find the node of the
///     target-endpoint, create the VM at the destination) and what a shared PBS allows (read the configuration of a backup made elsewhere).
/// </summary>
internal static class FakeRemoteMigration
{
    /// <summary>Named HTTP client to the other fake clusters (the tests plug it into their in-memory servers).</summary>
    public const string ClientName = "fakepve-peers";

    /// <summary>target-endpoint: "apitoken=PVEAPIToken=…,host=…[,fingerprint=…][,port=…]"; 400 like Proxmox if malformed.</summary>
    public static (string Host, int Port, string Token) ParseEndpoint(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new FakePveException(400, "target-endpoint: property is missing and it is not optional");
        var parts = value.Split(',').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0].Trim(), p => p[1].Trim(), StringComparer.Ordinal);
        if (!parts.TryGetValue("host", out var host) || !parts.TryGetValue("apitoken", out var token) || !token.StartsWith("PVEAPIToken=", StringComparison.Ordinal))
            throw new FakePveException(400, "target-endpoint: invalid format - missing 'host' or 'apitoken'");
        var port = parts.TryGetValue("port", out var p) && int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : 8006;
        return (host, port, token);
    }

    public static async Task<IResult> StartAsync(FakePveState state, IHttpClientFactory http, string node, string type, int vmid,
        IReadOnlyDictionary<string, string> form)
    {
        var (host, _, token) = ParseEndpoint(form.GetValueOrDefault("target-endpoint"));
        var storage = form.GetValueOrDefault("target-storage") ?? throw new FakePveException(400, "target-storage: property is missing and it is not optional");
        var bridge = form.GetValueOrDefault("target-bridge") ?? throw new FakePveException(400, "target-bridge: property is missing and it is not optional");
        var targetVmId = TargetVmId(form.GetValueOrDefault("target-vmid"), vmid);
        var guest = state.Guest(node, type, vmid);
        var (config, running) = state.PrepareRemoteMigration(guest, Flag(form, "online"), Flag(form, "restart"), storage, bridge);
        var client = http.CreateClient(ClientName);
        var (peer, peerNode) = await FindPeerAsync(client, state.Options.Peers, host, token);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{peer}/api2/json/nodes/{Uri.EscapeDataString(peerNode)}/{type}/{targetVmId}/mtunnel")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["storages"] = string.Join(',', config.Values.Select(v => v.Split(',')[0]).Where(s => s.Contains(':', StringComparison.Ordinal)).Select(s => s[..s.IndexOf(':', StringComparison.Ordinal)]).Distinct()),
                ["bridges"] = string.Join(',', config.Where(c => c.Key.StartsWith("net", StringComparison.Ordinal))
                    .SelectMany(c => c.Value.Split(',')).Where(p => p.StartsWith("bridge=", StringComparison.Ordinal)).Select(p => p[7..]).Distinct()),
                // Outside the API: what the real tunnel sends next (configuration, state).
                ["fake-config"] = JsonSerializer.Serialize(config),
                ["fake-running"] = running ? "1" : "0"
            })
        };
        request.Headers.TryAddWithoutValidation("Authorization", token);
        using var response = await client.SendAsync(request);
        if (!response.IsSuccessStatusCode)
            throw new FakePveException(500, $"remote: {response.ReasonPhrase ?? response.StatusCode.ToString()}");
        return FakePveApp.Data(state.RemoteMigrate(guest, host, targetVmId, running));
    }

    /// <summary>
    ///     target-vmid: absent, the same number; otherwise an integer from 100 to 999999999, refused with 400 like Proxmox (parameter verification).
    ///     A number already taken at the destination is refused by the destination (mtunnel: "VM … already exists").
    /// </summary>
    internal static int TargetVmId(string? value, int vmid)
    {
        if (string.IsNullOrWhiteSpace(value))
            return vmid;
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            throw new FakePveException(400, $"target-vmid: type check ('integer') failed - got '{value}'");
        return id switch
        {
            < 100 => throw new FakePveException(400, "target-vmid: value must have a minimum value of 100"),
            > 999_999_999 => throw new FakePveException(400, "target-vmid: value must have a maximum value of 999999999"),
            _ => id
        };
    }

    /// <summary>POST …/mtunnel at the destination: the VM is born locked, the qmtunnel task finishes it.</summary>
    public static IResult Receive(FakePveState state, string node, string type, int vmid, IReadOnlyDictionary<string, string> form)
    {
        var config = form.GetValueOrDefault("fake-config") is { Length: > 0 } json
            ? JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? []
            : new Dictionary<string, string>(StringComparer.Ordinal);
        return FakePveApp.Data(state.ReceiveRemote(node, type, vmid, config, Flag(form, "fake-running")));
    }

    /// <summary>Configuration of a backup made by another fake cluster on the shared PBS ("key: value"), null if none knows it.</summary>
    public static async Task<Dictionary<string, string>?> RemoteBackupConfigAsync(IHttpClientFactory http, FakePveOptions options, string volume)
    {
        if (options.Peers.Count == 0)
            return null;
        var client = http.CreateClient(ClientName);
        var token = $"PVEAPIToken={options.TokenId}={options.TokenSecret}";
        foreach (var peer in options.Peers)
        {
            try
            {
                if (await GetAsync(client, $"{peer.TrimEnd('/')}/api2/json/cluster/status", token) is not { ValueKind: JsonValueKind.Array } status)
                    continue;
                var node = status.EnumerateArray().Where(i => i.TryGetProperty("type", out var kind) && kind.GetString() == "node")
                    .Select(i => i.GetProperty("name").GetString()).FirstOrDefault();
                if (node is null)
                    continue;
                var text = await GetAsync(client, $"{peer.TrimEnd('/')}/api2/json/nodes/{node}/vzdump/extractconfig?volume={Uri.EscapeDataString(volume)}", token);
                if (text is { ValueKind: JsonValueKind.String } value)
                {
                    return value.GetString()!.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => !l.StartsWith('#'))
                        .Select(l => l.Split(": ", 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);
                }
            }
            catch (HttpRequestException)
            {
                // Other fake cluster unreachable: the next one.
            }
        }

        return null;
    }

    private static async Task<(string Peer, string Node)> FindPeerAsync(HttpClient client, IReadOnlyList<string> peers, string host, string token)
    {
        foreach (var peer in peers.Select(p => p.TrimEnd('/')))
        {
            try
            {
                if (await GetAsync(client, $"{peer}/api2/json/cluster/status", token) is not { ValueKind: JsonValueKind.Array } status)
                    continue;
                foreach (var item in status.EnumerateArray())
                {
                    if (item.TryGetProperty("type", out var kind) && kind.GetString() == "node" && item.TryGetProperty("name", out var name)
                        && ((item.TryGetProperty("ip", out var ip) && ip.GetString() == host) || name.GetString() == host))
                        return (peer, name.GetString()!);
                }
            }
            catch (HttpRequestException)
            {
                // Other fake cluster unreachable: the next one.
            }
        }

        throw new FakePveException(500, $"failed to connect to remote host '{host}' - no answer from the remote cluster");
    }

    private static async Task<JsonElement?> GetAsync(HttpClient client, string url, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Authorization", token);
        using var response = await client.SendAsync(request);
        if (!response.IsSuccessStatusCode)
            return null;
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.TryGetProperty("data", out var data) ? data.Clone() : null;
    }

    private static bool Flag(IReadOnlyDictionary<string, string> form, string key) => form.TryGetValue(key, out var value) && value is "1" or "true";
}
