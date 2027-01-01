using System.Globalization;
using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     Removing a node from the cluster, in the real format: wilco-maint script commands run from another node ("delnode";
///     "guest-confs", "conf-move", "conf-drop", "osd-purge", "node-forget") with the script checks (name, not
///     itself, state in /etc/pve/.members, shared disks, OSD stopped), quorum required by pvecm; and the API endpoints the removal
///     writes: PUT and DELETE /cluster/ha/groups/{group}, PUT and DELETE /storage/{storage}, DELETE /cluster/replication/{id},
///     DELETE /nodes/{node}/ceph/mon|mgr/{id} (cephdestroymon, cephdestroymgr tasks), GET /nodes/{node}/ceph/mds. Test helpers: VMs
///     moved as by "mv" of the .conf files, node taken out of the HA group.
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Nodes taken out of the "prod" HA group (as in Proxmox's Datacenter › HA › Groups).</summary>
    private readonly HashSet<string> _HaGroupLeft = new(StringComparer.Ordinal);

    /// <summary>"prod" HA group deleted (DELETE /cluster/ha/groups/prod).</summary>
    private bool _HaGroupDeleted;

    /// <summary>Replication jobs deleted (DELETE /cluster/replication/{id}).</summary>
    private readonly HashSet<string> _ReplicationsDeleted = new(StringComparer.Ordinal);

    /// <summary>Nodes whose Ceph monitor or manager has been removed (scenario cluster: one on each node at the start).</summary>
    private readonly HashSet<string> _CephRemovedMons = new(StringComparer.Ordinal);

    private readonly HashSet<string> _CephRemovedMgrs = new(StringComparer.Ordinal);

    /// <summary>"delnode &lt;nœud&gt;" on <paramref name="runner" />: exit code and output, like the script and pvecm.</summary>
    internal (int Exit, List<string> Output) DeleteClusterNode(string runner, string target)
    {
        lock (_Lock)
        {
            TickNodes();
            if (!DelnodeNameRegex().IsMatch(target))
                return (2, [$"commande refusée : delnode {target}"]);
            if (target == runner)
                return (3, [$"{target} est le nœud qui lance la commande : refusé"]);
            var index = _Nodes.FindIndex(n => n.Name == target);
            if (index < 0)
                return (3, [$"{target} n'est pas membre du cluster"]);
            if (_Nodes[index].Online)
                return (3, [$"{target} est en ligne : à éteindre d'abord"]);
            if (_Guests.Where(g => g.Node == target).OrderBy(g => g.VmId).FirstOrDefault() is { } guest)
            {
                var folder = guest.Type == "lxc" ? "lxc" : "qemu-server";
                return (3, [string.Create(CultureInfo.InvariantCulture, $"VM ou conteneur encore sur {target} (/etc/pve/nodes/{target}/{folder}/{guest.VmId}.conf) : à déplacer d'abord")]);
            }

            if (_Nodes.Count(n => n.Online) * 2 <= _Nodes.Count)
                return (255, ["cluster not ready - no quorum?"]);

            _Nodes.RemoveAt(index);
            _Shells.TryRemove(target, out _);
            _NodeReturns.Remove(target);
            _HaMaintenance.Remove(target);
            _HaGroupLeft.Remove(target);
            return (0, [string.Create(CultureInfo.InvariantCulture, $"Killing node {index + 1}"), "Could not kill node (error = CS_ERR_NOT_EXIST)", $"delnode={target}"]);
        }
    }

    /// <summary>"guest-confs &lt;nœud&gt;" (read): configuration of each VM and container of an offline node, like the script.</summary>
    internal (int Exit, List<string> Output) GuestConfs(string runner, string target)
    {
        lock (_Lock)
        {
            TickNodes();
            if (OfflineOther(runner, target) is { } refused)
                return refused;
            var output = new List<string>();
            foreach (var guest in _Guests.Where(g => g.Node == target).OrderBy(g => g.Type == "lxc").ThenBy(g => g.VmId))
            {
                output.Add(string.Create(CultureInfo.InvariantCulture, $"conf={guest.Type} {guest.VmId}"));
                output.AddRange(guest.Config.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => $"{c.Key}: {c.Value}"));
                output.Add("conf-end");
            }

            return (0, output);
        }
    }

    /// <summary>"conf-move nœud:vmid:cible": VM of an offline node taken over by an online node (shared disks only), stopped.</summary>
    internal (int Exit, List<string> Output) MoveGuestConfig(string runner, string argument)
    {
        lock (_Lock)
        {
            TickNodes();
            if (argument.Split(':') is not [var source, var id, var target] || !int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId)
                || !DelnodeNameRegex().IsMatch(target) || target == source)
                return (2, [$"commande refusée : conf-move {argument}"]);
            if (OfflineOther(runner, source) is { } refused)
                return refused;
            if (_Nodes.FirstOrDefault(n => n.Name == target) is not { Online: true })
                return (3, [$"{target} n'est pas un nœud en ligne du cluster"]);
            if (_Guests.FirstOrDefault(g => g.Node == source && g.VmId == vmId) is not { } guest)
                return (3, [string.Create(CultureInfo.InvariantCulture, $"VM {vmId} introuvable sur {source}")]);
            var local = guest.Disks().Where(d => _Storages.FirstOrDefault(s => s.Id == d.Storage) is not { Shared: true }).Select(d => d.Storage)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            if (local.Count > 0)
                return (3, [string.Create(CultureInfo.InvariantCulture, $"VM {vmId} : disque sur un stockage non partagé ({string.Join(' ', local)}) : refusé")]);
            guest.Node = target;
            guest.Status = "stopped";
            guest.Lock = null;
            return (0, [string.Create(CultureInfo.InvariantCulture, $"moved={vmId} {target}")]);
        }
    }

    /// <summary>"conf-drop nœud:vmid": configuration of a lost VM (offline node) deleted.</summary>
    internal (int Exit, List<string> Output) DropGuestConfig(string runner, string argument)
    {
        lock (_Lock)
        {
            TickNodes();
            if (argument.Split(':') is not [var source, var id] || !int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId))
                return (2, [$"commande refusée : conf-drop {argument}"]);
            if (OfflineOther(runner, source) is { } refused)
                return refused;
            if (_Guests.FirstOrDefault(g => g.Node == source && g.VmId == vmId) is not { } guest)
                return (3, [string.Create(CultureInfo.InvariantCulture, $"VM {vmId} introuvable sur {source}")]);
            _Guests.Remove(guest);
            return (0, [string.Create(CultureInfo.InvariantCulture, $"dropped={vmId}")]);
        }
    }

    /// <summary>"osd-purge &lt;n°&gt;": stopped OSD removed from the map; absent, nothing to do; running, refused.</summary>
    internal (int Exit, List<string> Output) PurgeOsd(string id)
    {
        lock (_Lock)
        {
            if (!OsdIdRegex().IsMatch(id))
                return (2, [$"commande refusée : osd-purge {id}"]);
            var osdId = int.Parse(id, CultureInfo.InvariantCulture);
            if (CephOsdDefs().FirstOrDefault(d => d.Id == osdId) is not { } def)
                return (0, [$"osd.{id} absent : rien à purger"]);
            if (CephOsds().FirstOrDefault(o => o.Id == osdId) is { Up: true })
                return (3, [$"osd.{id} est encore en marche : à arrêter d'abord"]);
            CephOsdDefs().Remove(def);
            return (0, [$"purged osd.{id}", $"purged=osd.{id}"]);
        }
    }

    /// <summary>"node-forget &lt;nœud&gt;": traces of a node already out of the cluster (folder, known keys, Ceph monitor and manager).</summary>
    internal (int Exit, List<string> Output) ForgetNode(string runner, string target)
    {
        lock (_Lock)
        {
            if (!DelnodeNameRegex().IsMatch(target))
                return (2, [$"commande refusée : node-forget {target}"]);
            if (target == runner)
                return (3, [$"{target} est le nœud qui lance la commande : refusé"]);
            if (_Nodes.Any(n => n.Name == target))
                return (3, [$"{target} est encore membre du cluster : pvecm delnode d'abord"]);
            _CephRemovedMons.Remove(target);
            _CephRemovedMgrs.Remove(target);
            return (0, ["known_hosts=2", $"forgot={target}"]);
        }
    }

    /// <summary>Script refusal for a node targeted from <paramref name="runner" />: name, itself, not offline; null if accepted.</summary>
    private (int Exit, List<string> Output)? OfflineOther(string runner, string target)
    {
        if (!DelnodeNameRegex().IsMatch(target))
            return (2, [$"commande refusée : {target}"]);
        if (target == runner)
            return (3, [$"{target} est le nœud qui lance la commande : refusé"]);
        return _Nodes.FirstOrDefault(n => n.Name == target) switch
        {
            null => (3, [$"{target} n'est pas un nœud hors ligne du cluster (absent)"]),
            { Online: true } => (3, [$"{target} n'est pas un nœud hors ligne du cluster (online)"]),
            _ => null
        };
    }

    /// <summary>PUT /cluster/ha/groups/{group} (nodes=…): the nodes absent from the list leave the "prod" group.</summary>
    internal void UpdateHaGroup(string group, string? nodes)
    {
        lock (_Lock)
        {
            EnsureAllowed("/", "Sys.Console");
            if (group != "prod" || _HaGroupDeleted)
                throw new FakePveException(500, $"no such ha group '{group}'");
            if (nodes is null)
                return;
            var kept = nodes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(e => e.Split(':')[0]).ToHashSet(StringComparer.Ordinal);
            _HaGroupLeft.Clear();
            _HaGroupLeft.UnionWith(_Nodes.Select(n => n.Name).Where(n => !kept.Contains(n)));
        }
    }

    /// <summary>DELETE /cluster/ha/groups/{group}.</summary>
    internal void DeleteHaGroup(string group)
    {
        lock (_Lock)
        {
            EnsureAllowed("/", "Sys.Console");
            if (group != "prod" || _HaGroupDeleted)
                throw new FakePveException(500, $"no such ha group '{group}'");
            _HaGroupDeleted = true;
        }
    }

    /// <summary>Test: limits a storage to these nodes, like a PUT /storage/{storage} done outside {app} (Health, fleecing).</summary>
    public void LimitStorage(string id, params string[] nodes) => UpdateStorage(id, string.Join(',', nodes));

    /// <summary>PUT /storage/{storage} (nodes=…, fingerprint=…): node list, PBS fingerprint (format checked like Proxmox), delete=fingerprint (fingerprint cleared: ""); null response.</summary>
    internal void UpdateStorage(string id, string? nodes, string? fingerprint = null, string? delete = null, string? content = null, string? disable = null,
        string? prune = null)
    {
        lock (_Lock)
        {
            EnsureAllowed("/storage", "Datastore.Allocate");
            var storage = _Storages.FirstOrDefault(s => s.Id == id) ?? throw new FakePveException(500, $"storage '{id}' does not exist");
            if (nodes is not null)
                storage.Nodes = nodes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            if (fingerprint is not null)
            {
                if (!System.Text.RegularExpressions.Regex.IsMatch(fingerprint, "^([0-9A-Fa-f]{2}:){31}[0-9A-Fa-f]{2}$"))
                    throw new FakePveException(400, "Parameter verification failed.");
                storage.Fingerprint = fingerprint;
            }

            var deletes = (delete ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (deletes.Contains("fingerprint"))
                storage.Fingerprint = "";
            if (deletes.Contains("nodes"))
                storage.Nodes = null;
            if (deletes.Contains("disable"))
                storage.Disabled = false;
            if (disable is not null)
                storage.Disabled = disable == "1";
            if (content is not null)
                storage.Content = content;
            if (prune is not null)
                storage.Prune = prune;
        }
    }

    /// <summary>Next DELETE /storage/{id} that fails (500): tests of the cleanup of temporary storages.</summary>
    private bool _FailNextStorageDelete;

    /// <summary>Tests: the next removal of a storage fails once.</summary>
    internal void FailNextStorageDelete()
    {
        lock (_Lock)
            _FailNextStorageDelete = true;
    }

    /// <summary>DELETE /storage/{storage}: the configuration only (the data stays on the node).</summary>
    internal void DeleteStorage(string id)
    {
        lock (_Lock)
        {
            EnsureAllowed("/storage", "Datastore.Allocate");
            if (_FailNextStorageDelete)
            {
                _FailNextStorageDelete = false;
                throw new FakePveException(500, $"unable to delete storage '{id}' - cluster lock timeout");
            }

            var storage = _Storages.FirstOrDefault(s => s.Id == id) ?? throw new FakePveException(500, $"storage '{id}' does not exist");
            _Storages.Remove(storage);
        }
    }

    /// <summary>DELETE /cluster/replication/{id} (force=1: the configuration only).</summary>
    internal void DeleteReplication(string id)
    {
        lock (_Lock)
        {
            if (!ReplicationIds().Contains(id, StringComparer.Ordinal) || _ReplicationsDeleted.Contains(id))
                throw new FakePveException(500, $"replication job '{id}' does not exist");
            // A job created then deleted disappears for good (otherwise its id would stay "deleted" and it could no longer be recreated).
            if (_ReplicationsAdded.RemoveAll(r => r.Id == id) > 0)
                _ReplicationEdits.Remove(id);
            else
                _ReplicationsDeleted.Add(id);
        }
    }

    /// <summary>DELETE /nodes/{node}/ceph/mon/{monid}: cephdestroymon task.</summary>
    internal string CephDestroyMonitor(string node, string monId)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureAllowed("/", "Sys.Modify");
            EnsureCeph(node);
            if (monId != node || CephMonNodes().All(n => n.Name != node))
                throw new FakePveException(500, $"no such monitor id '{monId}'");
            return NewTask(node, "cephdestroymon", $"mon.{monId}", () =>
            {
                _CephRemovedMons.Add(node);
                _CephBuild.Monitors.Remove(node);
                _CephMonsOut.Remove(node);
                _MonsStopped.Remove(node);
                _ConfStale.Remove(node);
                _StaleMonDirs.Remove(node);
            }, $"destroying monitor 'mon.{monId}'");
        }
    }

    /// <summary>DELETE /nodes/{node}/ceph/mgr/{id}: cephdestroymgr task.</summary>
    internal string CephDestroyManager(string node, string id)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureAllowed("/", "Sys.Modify");
            EnsureCeph(node);
            if (id != node || CephMgrNodes().All(n => n.Name != node))
                throw new FakePveException(500, $"manager directory '/var/lib/ceph/mgr/ceph-{id}' does not exist");
            return NewTask(node, "cephdestroymgr", $"mgr.{id}", () =>
            {
                _CephRemovedMgrs.Add(node);
                _CephBuild.Managers.Remove(node);
            }, $"destroying manager directory '/var/lib/ceph/mgr/ceph-{id}'");
        }
    }

    /// <summary>For the tests: VM of an offline node taken over on its replicated copy, as root would with "mv" of its configuration.</summary>
    public void TakeOverByHand(int vmId, string node)
    {
        lock (_Lock)
        {
            var guest = _Guests.First(g => g.VmId == vmId);
            guest.Node = node;
            guest.Status = "stopped";
            guest.Lock = null;
            _Copies.RemoveAll(c => c.VmId == vmId && c.Node == node);
        }
    }

    /// <summary>For the tests: VMs and containers of the node stopped (no RAM left to place to drain it).</summary>
    public void StopGuestsOnForTest(string node)
    {
        lock (_Lock)
            foreach (var g in _Guests.Where(g => g.Node == node))
                g.Status = "stopped";
    }

    /// <summary>
    ///     For the tests: one more VM, in this state ("running", "stopped"), copy of the configuration of the first VM (disks
    ///     renamed to its number); returns its number. A test class that consumes one VM per test no longer runs out. <paramref name="name" />: its name
    ///     (otherwise "test-n°").
    /// </summary>
    public int AddVmForTest(string status, string? name = null)
    {
        lock (_Lock)
        {
            var source = _Guests.First(g => g.Type == "qemu" && !g.Template && g.Lock is null);
            var vmId = _Guests.Max(g => g.VmId) + 1;
            var guest = new FakeGuest { VmId = vmId, Type = "qemu", Node = source.Node, Status = status, StartedAt = DateTimeOffset.UtcNow.AddHours(-1) };
            foreach (var (key, value) in source.Config)
                guest.Config[key] = value.Replace($"vm-{source.VmId}-", $"vm-{vmId}-", StringComparison.Ordinal);
            guest.Config["name"] = name ?? $"test-{vmId}";
            _Guests.Add(guest);
            return vmId;
        }
    }

    /// <summary>For the tests: VM removed without a task or trace, as if deleted outside wilco; its old tasks remain.</summary>
    public void RemoveVmForTest(int vmId)
    {
        lock (_Lock)
            _Guests.RemoveAll(g => g.VmId == vmId);
    }

    /// <summary>For the tests: VMs and containers of the node (numbers).</summary>
    public IReadOnlyList<int> GuestsOn(string node)
    {
        lock (_Lock)
            return _Guests.Where(g => g.Node == node).Select(g => g.VmId).Order().ToList();
    }

    /// <summary>For the tests: numbers of the Ceph OSDs still in the map.</summary>
    public IReadOnlyList<int> CephOsdIds()
    {
        lock (_Lock)
            return CephOsdDefs().Select(d => d.Id).Order().ToList();
    }

    /// <summary>For the tests: storages of storage.cfg and their nodes (null: all).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>?> StorageNodes()
    {
        lock (_Lock)
            return _Storages.ToDictionary(s => s.Id, s => s.Nodes, StringComparer.Ordinal);
    }

    /// <summary>Node name accepted by "delnode" (same check as the script).</summary>
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.-]{0,62}\z", RegexOptions.CultureInvariant)]
    private static partial Regex DelnodeNameRegex();
}

/// <summary>API routes that removing a node writes (FakePveState.RetraitNoeud).</summary>
internal static class FakePveRetraitNoeudApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state)
    {
        api.MapPut("/cluster/ha/groups/{group}", async (string group, HttpRequest request) =>
        {
            state.SetHaGroup(group, await FakePveApp.FormAsync(request), create: false);
            return FakePveApp.Data(null);
        });
        api.MapDelete("/cluster/ha/groups/{group}", (string group) =>
        {
            state.RemoveHaGroup(group);
            return FakePveApp.Data(null);
        });
        api.MapPut("/storage/{storage}", async (string storage, HttpRequest request) =>
        {
            var form = await FakePveApp.FormAsync(request);
            state.UpdateStorage(storage, form.GetValueOrDefault("nodes"), form.GetValueOrDefault("fingerprint"), form.GetValueOrDefault("delete"),
                form.GetValueOrDefault("content"), form.GetValueOrDefault("disable"), form.GetValueOrDefault("prune-backups"));
            return FakePveApp.Data(null);
        });
        api.MapDelete("/storage/{storage}", (string storage) =>
        {
            state.DeleteStorage(storage);
            return FakePveApp.Data(null);
        });
        api.MapDelete("/cluster/replication/{id}", (string id) =>
        {
            state.DeleteReplication(id);
            return FakePveApp.Data(null);
        });
        api.MapDelete("/nodes/{node}/ceph/mon/{monid}", (string node, string monid) => FakePveApp.Data(state.CephDestroyMonitor(node, monid)));
        api.MapDelete("/nodes/{node}/ceph/mgr/{id}", (string node, string id) => FakePveApp.Data(state.CephDestroyManager(node, id)));
        // MDS of the fake cluster (none by default; created by "New CephFS", FakePveState.CephCreate).
        api.MapGet("/nodes/{node}/ceph/mds", (string node) => FakePveApp.Data(state.CephMdsList(node)));
    }
}
