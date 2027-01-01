using System.Collections.Concurrent;
using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     Ceph setup and actions on an OSD, in the real Proxmox format: installation through the terminal (termproxy cmd=ceph_install,
///     pveceph install output, apt confirmation), POST /nodes/{node}/ceph/init (network), /ceph/mon/{monid}, /ceph/mgr/{id},
///     POST /ceph/osd, DELETE /ceph/osd/{osdid} and PUT /disks/wipedisk refused to a token (403, root@pam only: the OSD is created and
///     deleted as root, through the simulated SSH key or by hand), GET and DELETE /disks/lvm (cleanup-disks: orphan OSD wiped),
///     POST /ceph/osd/{osdid}/in|out, /ceph/start|stop|restart (service=osd.N),
///     /ceph/pool (name, add_storages), GET /ceph/cmd-safety and /ceph/osd/{osdid}/metadata. Creations and stops are tasks
///     (cephcreatemon, cephcreatemgr, cephcreateosd, cephdestroyosd, cephcreatepool, srvstart, srvstop, srvrestart) whose effect happens when
///     they end. The first monitor also creates a manager on its node (like Proxmox). A cluster without Ceph at the start (seed 2) has two free
///     SSDs per node; the scenario cluster keeps its 12 OSDs, which can be stopped, taken out, deleted and recreated on their disk. Option
///     CephOsdRestartStuck: a "successful" restart leaves the OSD stopped (old process hanging on to the disk, seen on a real Proxmox).
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Size of a free SSD of the cluster without Ceph: 1.92 TB.</summary>
    private const long CephFreeDiskSize = 1920383410176;

    private static readonly string[] _CephFreeDisks = ["/dev/sdc", "/dev/sdd"];

    private readonly FakeCephBuild _CephBuild = new();
    private List<FakeCephOsdDef>? _CephOsdDefList;

    /// <summary>Disks wiped when their OSD was deleted (cleanup=1): reusable for a new OSD.</summary>
    private readonly HashSet<(string Node, string Dev)> _CephZapped = [];

    /// <summary>
    ///     Orphan OSD disks: OSD deleted without wiping, its LVM group ceph-… left on the disk (disks/list: used LVM, osdid N
    ///     absent from the map). CephOrphanDisk option: /dev/sdd of the last node of a cluster without Ceph at the start, marked osd.7.
    /// </summary>
    private Dictionary<(string Node, string Dev), int>? _CephOrphanList;

    private Dictionary<(string Node, string Dev), int> CephOrphans() => _CephOrphanList ??=
        Options.CephOrphanDisk && !ScenarioCeph && _Nodes.Count > 0 ? new() { [(_Nodes[^1].Name, "/dev/sdd")] = 7 } : [];

    /// <summary>Terminal sessions opened to install Ceph (ticket → node).</summary>
    private readonly ConcurrentDictionary<string, string> _TermCephInstalls = new(StringComparer.Ordinal);

    /// <summary>Ceph of the scenario (first fake cluster, Metz cluster in the showcase); the others have no Ceph at the start
    /// and are configured through the API.</summary>
    private bool ScenarioCeph => Options.Seed == 1 || (Options.Showcase && Options.Seed == MetzSeed);

    /// <summary>Defined OSDs (called under lock): 4 per node in the scenario, none elsewhere at the start.</summary>
    private List<FakeCephOsdDef> CephOsdDefs() => _CephOsdDefList ??= ScenarioCeph
        ? Enumerable.Range(0, _Nodes.Count * CephOsdsPerNode)
            .Select(i => new FakeCephOsdDef(i, _Nodes[i / CephOsdsPerNode].Name, $"/dev/nvme{i % CephOsdsPerNode + 1}n1", CephOsdSize, scenario: true))
            .ToList()
        : [];

    /// <summary>Nodes that carry a monitor, in rank order (scenario: all).</summary>
    private List<FakeNode> CephMonNodes() => ScenarioCeph ? _Nodes.Where(n => !_CephRemovedMons.Contains(n.Name)).ToList() : _CephBuild.Monitors.SelectMany(m => _Nodes.Where(n => n.Name == m)).ToList();

    /// <summary>Nodes that carry a manager, the active one first (scenario: all).</summary>
    private List<FakeNode> CephMgrNodes() => ScenarioCeph ? _Nodes.Where(n => !_CephRemovedMgrs.Contains(n.Name)).ToList() : _CephBuild.Managers.SelectMany(m => _Nodes.Where(n => n.Name == m)).ToList();

    /// <summary>Ceph installed on the node (packages): everywhere in the scenario, after pveceph install elsewhere.</summary>
    internal bool CephInstalled(string node)
    {
        lock (_Lock)
            return ScenarioCeph || _CephBuild.Installed.Contains(node);
    }

    /// <summary>End of pveceph install through the terminal.</summary>
    internal void CompleteCephInstall(string node)
    {
        lock (_Lock)
            _CephBuild.Installed.Add(node);
    }

    /// <summary>Ceph installation terminal session: true if this ticket opens one (read once).</summary>
    internal bool TakeCephInstallTicket(string ticket) => _TermCephInstalls.TryRemove(ticket, out _);

    /// <summary>
    ///     Ceph disks of a node, with the OSD that occupies them: the 4 NVMes of the scenario's OSDs (nvme1n1 to nvme4n1, size of an OSD), the free
    ///     SSDs of the cluster without Ceph (sdc, sdd) elsewhere. A disk wiped when its OSD is deleted becomes free again.
    /// </summary>
    private IEnumerable<(string Dev, long Size, int? OsdId, string Model)> CephDisks(string node) => ScenarioCeph
        ? Enumerable.Range(1, CephOsdsPerNode).Select(i => $"/dev/nvme{i}n1")
            .Select(dev => (dev, CephOsdSize, CephDiskOsd(node, dev), "KIOXIA KCD8XRUG5T76"))
            .Concat((Options.CephSpareDisks ? _CephFreeDisks : []).Select(dev => (dev, CephFreeDiskSize, CephDiskOsd(node, dev), "SAMSUNG MZ7L31T9HBLT-00A07")))
        : _CephFreeDisks.Select(dev => (dev, CephFreeDiskSize, CephDiskOsd(node, dev), "SAMSUNG MZ7L31T9HBLT-00A07"));

    /// <summary>OSD that Proxmox reads on the disk (ceph-volume LVM tags): the one occupying it, or the orphan one whose group stayed there.</summary>
    private int? CephDiskOsd(string node, string dev) =>
        CephOsdDefs().FirstOrDefault(d => d.Node == node && d.Dev == dev)?.Id ?? (CephOrphans().TryGetValue((node, dev), out var orphan) ? orphan : null);

    /// <summary>OSDs created on each disk since the start: ceph-volume gives a new group at each creation.</summary>
    private readonly Dictionary<(string Node, string Dev), int> _CephGroupGenerations = [];

    /// <summary>
    ///     Name of the ceph-volume LVM group of a disk ("ceph-&lt;uuid&gt;"), stable for a node and a disk until the next creation
    ///     (new uuid, like ceph-volume).
    /// </summary>
    private string CephGroupName(string node, string dev) =>
        "ceph-" + new Guid(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(
            node + dev + (_CephGroupGenerations.GetValueOrDefault((node, dev)) is var generation and > 0 ? "#" + generation : ""))).AsSpan(0, 16)).ToString("D");

    /// <summary>
    ///     GET /nodes/{node}/disks/lvm: "pve" group (system NVMe) and one ceph-… group per OSD disk, orphans included, in the Proxmox
    ///     format (leaf 0, children: groups, then their physical volumes as leaf 1).
    /// </summary>
    internal Dictionary<string, object?> LvmGroups(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            var groups = new List<object> { LvmGroup("pve", "/dev/nvme0n1", 960 * Gib, 16L << 30, 3) };
            foreach (var (dev, size, osd, _) in CephDisks(node))
            {
                if (osd is not null)
                    groups.Add(LvmGroup(CephGroupName(node, dev), dev, size, 0, 1));
            }

            return new Dictionary<string, object?> { ["leaf"] = 0, ["children"] = groups };
        }

        static Dictionary<string, object?> LvmGroup(string name, string pv, long size, long free, int lvs) => new()
        {
            ["leaf"] = 0, ["name"] = name, ["size"] = size, ["free"] = free, ["lvcount"] = lvs,
            ["children"] = new List<object> { new Dictionary<string, object?> { ["leaf"] = 1, ["name"] = pv, ["size"] = size, ["free"] = free } }
        };
    }

    /// <summary>
    ///     DELETE /nodes/{node}/disks/lvm/{name} (cleanup-disks, cleanup-config): lvmremove task, Sys.Modify on / like Proxmox. A group
    ///     whose OSD is still running fails (volume open); cleanup-disks=1 wipes the disk (used empty, osdid -1).
    /// </summary>
    internal string RemoveLvmGroup(string node, string name, bool cleanupDisks)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureAllowed("/", "Sys.Modify");
            var disk = CephDisks(node).FirstOrDefault(d => d.OsdId is not null && CephGroupName(node, d.Dev) == name);
            if (disk.Dev is null)
                throw new FakePveException(500, name == "pve" ? "volume group 'pve' is in use (system)" : $"no such volume group '{name}'");
            return NewTask(node, "lvmremove", name, () =>
            {
                if (CephOsdDefs().FirstOrDefault(d => d.Node == node && d.Dev == disk.Dev) is { } osd)
                    throw new FakePveException(500, $"Logical volume {name}/osd-block-{osd.Id} in use.");
                CephOrphans().Remove((node, disk.Dev));
                if (cleanupDisks)
                    _CephZapped.Add((node, disk.Dev));
            }, $"Removing volume group '{name}'");
        }
    }

    /// <summary>pgmap of a Ceph set up through the API: the single PG of the .mgr pool, clean from three OSDs in service.</summary>
    private Dictionary<string, object?> BuiltCephPgMap(List<FakeCephOsd> osds, long used, long total)
    {
        var mgr = _CephBuild.Managers.Count > 0 && osds.Count > 0 ? 1 : 0;
        var pgs = mgr + 32 * _CephBuild.Pools.Count;
        var state = osds.Count(o => o.Up && o.In) >= 3 ? "active+clean" : "undersized+peered";
        return new Dictionary<string, object?>
        {
            ["pgs_by_state"] = pgs == 0 ? new List<object>() : new List<object> { new Dictionary<string, object?> { ["state_name"] = state, ["count"] = pgs } },
            ["num_pgs"] = pgs, ["num_pools"] = mgr + _CephBuild.Pools.Count, ["num_objects"] = pgs * 2, ["data_bytes"] = pgs * 1677721L, ["bytes_used"] = used,
            ["bytes_avail"] = total - used, ["bytes_total"] = total, ["read_bytes_sec"] = 0, ["write_bytes_sec"] = 0, ["read_op_per_sec"] = 0,
            ["write_op_per_sec"] = 0
        };
    }

    /// <summary>POST /nodes/{node}/ceph/init: ceph.conf of the cluster (optional public network, CIDR), Sys.Modify privilege on /.</summary>
    internal void CephInit(string node, string? network)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureAllowed("/", "Sys.Modify");
            EnsureCephPackages(node);
            if (network is not null && !CidrRegex().IsMatch(network))
                throw FakePveException.Param("network", $"value does not match the regex pattern ('{network}')");
            if (ScenarioCeph)
                return;
            _CephBuild.Initialized = true;
            _CephBuild.Network ??= network;
        }
    }

    /// <summary>POST /nodes/{node}/ceph/mon/{monid}: cephcreatemon task; ceph.conf is required, only one monitor per node.</summary>
    internal string CephCreateMonitor(string node, string monId)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureAllowed("/", "Sys.Modify");
            EnsureCephPackages(node);
            EnsureCephInitialized();
            if ((ScenarioCeph && !_CephRemovedMons.Contains(node)) || _CephBuild.Monitors.Contains(node))
                throw new FakePveException(500, $"monitor '{monId}' already exists");
            EnsureNoMonitorLeftovers(node, monId);
            // Proxmox: "auto-creates a Manager for the first monitor".
            var first = !ScenarioCeph && _CephBuild.Monitors.Count == 0 && _CephBuild.Managers.Count == 0;
            return NewTask(node, "cephcreatemon", $"mon.{monId}", () =>
            {
                if (ScenarioCeph)
                {
                    _CephRemovedMons.Remove(node);
                    return;
                }

                _CephBuild.Monitors.Add(node);
                if (first && !_CephBuild.Managers.Contains(node))
                    _CephBuild.Managers.Add(node);
            }, $"creating new monitor 'mon.{monId}'");
        }
    }

    /// <summary>POST /nodes/{node}/ceph/mgr/{id}: cephcreatemgr task; a monitor is required.</summary>
    internal string CephCreateManager(string node, string id)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureAllowed("/", "Sys.Modify");
            EnsureCeph(node);
            if ((ScenarioCeph && !_CephRemovedMgrs.Contains(node)) || _CephBuild.Managers.Contains(node) || _StaleMgrDirs.Contains(node))
                throw new FakePveException(500, $"ceph manager directory '/var/lib/ceph/mgr/ceph-{id}' already exists");
            return NewTask(node, "cephcreatemgr", $"mgr.{id}", () =>
            {
                if (ScenarioCeph)
                    _CephRemovedMgrs.Remove(node);
                else
                    _CephBuild.Managers.Add(node);
            }, $"creating manager directory '/var/lib/ceph/mgr/ceph-{id}'");
        }
    }

    /// <summary>Proxmox answer to an API token on a method without a permissions block (reserved to root@pam), like createosd, destroyosd, wipedisk.</summary>
    private static FakePveException RootOnly() => new(403, "Permission check failed (user != root@pam)");

    /// <summary>POST /nodes/{node}/ceph/osd (dev): reserved to root@pam by Proxmox, an API token gets 403 (checked on PVE 9.2).</summary>
    internal string CephCreateOsd(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            throw RootOnly();
        }
    }

    /// <summary>DELETE /nodes/{node}/ceph/osd/{osdid}: reserved to root@pam, like the creation.</summary>
    internal string CephDestroyOsd(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            throw RootOnly();
        }
    }

    /// <summary>PUT /nodes/{node}/disks/wipedisk: reserved to root@pam (and refused by Proxmox on a disk that keeps an LVM group: "has a holder").</summary>
    internal string WipeDisk(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            throw RootOnly();
        }
    }

    /// <summary>
    ///     "pveceph osd create /dev/…" run as root on the node (maintenance SSH key, or by hand): the disk must exist and be free
    ///     (or wiped); the OSD takes the lowest free number, like Ceph (without reusing that of an orphan of the fake); the command waits for the
    ///     end. Failure: the pveceph message and code 255.
    /// </summary>
    internal FakeShellAnswer CephCreateOsdAsRoot(string node, string dev, string? deviceClass = null)
    {
        lock (_Lock)
        {
            try
            {
                EnsureNode(node);
                EnsureCeph(node);
                var defs = CephOsdDefs();
                var known = CephDisks(node).Any(d => d.Dev == dev) || _CephZapped.Contains((node, dev));
                if (!known)
                    throw new FakePveException(500, $"unable to get device info for '{dev}'");
                if (CephDiskOsd(node, dev) is not null)
                    throw new FakePveException(500, $"device '{dev}' is already in use");
                if (CephCreateOsdFails)
                    throw new FakePveException(500, $"command 'ceph-volume lvm create --cluster-fsid 5d2c3f86-6e5b-4d0b-9f3e-2b1c8a7e4f10 --data {dev}' failed: exit code 1");
                var orphans = CephOrphans().Values.ToHashSet();
                var id = Enumerable.Range(0, defs.Count + orphans.Count + 1).First(i => defs.All(d => d.Id != i) && !orphans.Contains(i));
                _CephZapped.Remove((node, dev));
                defs.Add(new FakeCephOsdDef(id, node, dev, ScenarioCeph ? CephOsdSize : CephFreeDiskSize, ScenarioCeph) { Class = deviceClass ?? "ssd" });
                _CephGroupGenerations[(node, dev)] = _CephGroupGenerations.GetValueOrDefault((node, dev)) + 1;
                _DiskListFailures = DiskListFailuresAfterOsdCreate;
                var group = CephGroupName(node, dev);
                return new FakeShellAnswer(0,
                [
                    $"create OSD on {dev} (bluestore)", $"wiping block device {dev}", "Running command: /usr/bin/ceph-authtool --gen-print-key",
                    $"Running command: /usr/sbin/vgcreate --force --yes {group} {dev}", $" stdout: Volume group \"{group}\" successfully created",
                    $"--> ceph-volume lvm activate successful for osd ID: {id}", $"--> ceph-volume lvm create successful for: {dev}"
                ]);
            }
            catch (FakePveException ex)
            {
                return new FakeShellAnswer(255, [ex.Message]);
            }
        }
    }

    /// <summary>
    ///     "pveceph osd destroy N --cleanup 1" run as root: the OSD must be "out" and stopped; with cleanup, the disk is wiped, without
    ///     it, its ceph-… group remains (orphan OSD). Failure: the pveceph message and code 255.
    /// </summary>
    internal FakeShellAnswer CephDestroyOsdAsRoot(string node, int id, bool cleanup)
    {
        lock (_Lock)
        {
            try
            {
                EnsureNode(node);
                EnsureCeph(node);
                var osd = CephOsdOn(node, id);
                var state = CephOsds().First(o => o.Id == id);
                if (state.In)
                    throw new FakePveException(500, "osd is in use (in == 1)");
                if (state.Up)
                    throw new FakePveException(500, "osd is still running (up == 1)");
                CephOsdDefs().Remove(osd);
                if (cleanup)
                    _CephZapped.Add((node, osd.Dev));
                else
                    CephOrphans()[(node, osd.Dev)] = id;
                return new FakeShellAnswer(0,
                [
                    $"destroy OSD osd.{id}", $"Remove osd.{id} from the CRUSH map", $"Remove the osd.{id} authentication key.", $"Remove OSD osd.{id}",
                    .. cleanup ? (string[])[$"--> Zapping: {osd.Dev}", $"--> Destroying volume group {CephGroupName(node, osd.Dev)} because --destroy was given"] : []
                ]);
            }
            catch (FakePveException ex)
            {
                return new FakeShellAnswer(255, [ex.Message]);
            }
        }
    }

    /// <summary>A person runs "pveceph osd create" by hand (tests of the manual step); failure: the exception.</summary>
    public void CreateOsdByHand(string node, string dev)
    {
        if (CephCreateOsdAsRoot(node, dev) is { Exit: not 0 } answer)
            throw new InvalidOperationException(string.Join('\n', answer.Output));
    }

    /// <summary>A person runs "pveceph osd destroy N" by hand (tests of the manual step); failure: the exception.</summary>
    public void DestroyOsdByHand(string node, int id, bool cleanup = true)
    {
        if (CephDestroyOsdAsRoot(node, id, cleanup) is { Exit: not 0 } answer)
            throw new InvalidOperationException(string.Join('\n', answer.Output));
    }

    /// <summary>POST /nodes/{node}/ceph/osd/{osdid}/in|out: immediate (no task).</summary>
    internal void CephOsdInOut(string node, int id, bool @in)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureAllowed("/", "Sys.Modify");
            EnsureCeph(node);
            // "ceph osd in|out" is a cluster command: Proxmox accepts it from any node (that of the OSD may be dead).
            var osd = CephOsdDefs().FirstOrDefault(d => d.Id == id) ?? throw new FakePveException(500, $"no such OSD '{id}'");
            osd.Out = !@in;
            osd.OutAt = @in ? null : DateTimeOffset.UtcNow;
        }
    }

    /// <summary>POST /nodes/{node}/ceph/restart (service=osd.N): srvrestart task; CephOsdRestartStuck option: the OSD stays stopped.</summary>
    internal string CephRestartService(string node, string? service)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureAllowed("/", "Sys.Modify");
            EnsureCeph(node);
            if (service is null || !ServiceRegex().IsMatch(service))
                throw FakePveException.Param("service", $"value does not match the regex pattern ('{service}')");
            // Monitor and manager of a node (align Ceph): the service bears the node name, only the restart is simulated.
            if (service == $"mon.{node}" || service == $"mgr.{node}")
                return NewTask(node, "srvrestart", service, () => CephRestarted(node, service), $"restarting service {service}");
            // MDS (Restart Ceph on a node): comes back as standby; active one restarted without failover, a standby takes over.
            if (service.StartsWith("mds.", StringComparison.Ordinal) && _CephMds.FirstOrDefault(m => m.Name == service[4..] && m.Host == node) is { } mds)
                return NewTask(node, "srvrestart", service, () =>
                {
                    if (mds.State == "up:active" && _CephMds.FirstOrDefault(m => m != mds && m.State == "up:standby") is { } standby)
                        standby.State = "up:active";
                    mds.State = "up:standby";
                    CephRestarted(node, service);
                }, $"restarting service {service}");
            if (!service.StartsWith("osd.", StringComparison.Ordinal))
                throw new FakePveException(501, $"service '{service}' not simulated by the fake Proxmox");
            var osd = CephOsdOn(node, int.Parse(service[4..], CultureInfo.InvariantCulture));
            var stuck = Options.CephOsdRestartStuck;
            return NewTask(node, "srvrestart", service, () =>
            {
                CephSystemdStart(service, "restart");
                osd.Stopped = stuck;
                CephRestarted(node, service);
            }, $"restarting service {service}");
        }
    }

    /// <summary>
    ///     GET /nodes/{node}/ceph/cmd-safety (service, id, action=stop|destroy): { safe (0/1), status }. Destroy: safe once the OSD has been out
    ///     for the duration of a task (data copied again); stop: safe if all the other OSDs are "up".
    /// </summary>
    internal Dictionary<string, object?> CephCmdSafety(string node, string? service, string? id, string? action)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureCeph(node);
            if (service is not ("osd" or "mon" or "mds") || action is not ("stop" or "destroy") || string.IsNullOrEmpty(id))
                throw FakePveException.Param("action", "value 'x' does not have a value in the enumeration 'stop, destroy'");
            if (service != "osd")
                return new Dictionary<string, object?> { ["safe"] = 1, ["status"] = "" };
            var osdId = int.Parse(id, CultureInfo.InvariantCulture);
            var def = CephOsdDefs().FirstOrDefault(d => d.Id == osdId) ?? throw new FakePveException(500, $"osd.{osdId} does not exist");
            var osd = CephOsds().First(o => o.Id == osdId);
            var safe = action == "destroy"
                ? !osd.In && def.OutAt is { } outAt && DateTimeOffset.UtcNow - outAt >= Options.TaskDuration
                : CephOsds().Where(o => o.Id != osdId).All(o => o.Up);
            var status = safe
                ? action == "destroy" ? $"OSD(s) {osdId} are safe to destroy without reducing data durability." : $"OSD(s) {osdId} are ok to stop without reducing availability or risking data, provided there are no other concurrent failures or interventions."
                : action == "destroy" ? $"OSD(s) {osdId} have 23 pgs currently mapped to them." : $"unsafe to stop osd(s) at this time (6 PGs are or would become offline)";
            return new Dictionary<string, object?> { ["safe"] = safe ? 1 : 0, ["status"] = status };
        }
    }

    /// <summary>GET /nodes/{node}/ceph/osd/{osdid}/metadata: devices of the OSD (bluestore on a single disk: "block" only).</summary>
    internal Dictionary<string, object?> CephOsdMetadata(string node, int id)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureCeph(node);
            var osd = CephOsdOn(node, id);
            var name = osd.Dev.Replace("/dev/", "", StringComparison.Ordinal);
            var devices = new List<object>
            {
                new Dictionary<string, object?>
                {
                    ["device"] = "block", ["dev_node"] = $"/dev/dm-{id}", ["devices"] = name, ["size"] = osd.Size, ["support_discard"] = 1, ["type"] = "ssd"
                }
            };
            // Separate DB (SetCephOsdLayout): on another NVMe, like an installation with --db_dev.
            if (_CephSeparateDb.Contains(id))
            {
                devices.Add(new Dictionary<string, object?>
                {
                    ["device"] = "db", ["dev_node"] = $"/dev/dm-{id + 100}", ["devices"] = "nvme0n1", ["size"] = 64L << 30, ["support_discard"] = 1,
                    ["type"] = "ssd"
                });
            }

            return new Dictionary<string, object?>
            {
                ["devices"] = devices,
                ["osd"] = new Dictionary<string, object?>
                {
                    ["id"] = id, ["hostname"] = node, ["osd_objectstore"] = "bluestore", ["osd_data"] = $"/var/lib/ceph/osd/ceph-{id}",
                    ["back_addr"] = "", ["front_addr"] = "", ["hb_back_addr"] = "", ["hb_front_addr"] = "", ["mem_usage"] = 0, ["pid"] = 4100 + id,
                    ["version"] = "19.2.3"
                }
            };
        }
    }

    /// <summary>
    ///     POST /nodes/{node}/ceph/pool (name, add_storages): cephcreatepool task; the pool (32 PGs, rbd) and, if requested, its RBD storage
    ///     of the same name; existing pool: 500.
    /// </summary>
    internal string CephCreatePool(string node, string? name, bool addStorages, string? size = null, string? minSize = null,
        IReadOnlyDictionary<string, string>? form = null)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureAllowed("/", "Sys.Modify");
            EnsureCeph(node);
            if (string.IsNullOrEmpty(name) || !PoolNameRegex().IsMatch(name))
                throw FakePveException.Param("name", "property is missing and it is not optional");
            if (name is ".mgr" || (ScenarioCeph && name is "ceph-vm" or "ceph-bulk") || _CephBuild.Pools.Contains(name))
                throw new FakePveException(500, $"pool '{name}' already exists");
            // size (1 to 7, 3 by default) and min_size (1 to 7, 2 by default), like Proxmox.
            var copies = int.TryParse(size, CultureInfo.InvariantCulture, out var s) ? s : 3;
            var minimum = int.TryParse(minSize, CultureInfo.InvariantCulture, out var m) ? m : 2;
            if (copies is < 1 or > 7 || minimum is < 1 or > 7)
                throw FakePveException.Param("size", "value must have a maximum value of 7");
            // Settings of "New pool"; "Configure Ceph" sends none: 32 PGs, autoscaler enabled, as before.
            var spec = form is not null && (form.ContainsKey("application") || form.ContainsKey("pg_autoscale_mode")) ? CephPoolSpecOf(form) : null;
            return NewTask(node, "cephcreatepool", name, () =>
            {
                _CephBuild.Pools.Add(name);
                _CephPoolsDestroyed.Remove(name);
                if (spec is not null)
                    _CephPoolSpecs[name] = spec;
                _CephBuild.PoolSizes[name] = (copies, minimum);
                if (addStorages && _Storages.All(st => st.Id != name))
                    _Storages.Add(new FakeStorage { Id = name, Type = "rbd", Shared = true, Content = "images,rootdir", Total = CephOsds().Sum(o => o.Size) / copies });
            }, $"pool {name}: applying size = {copies}");
        }
    }

    /// <summary>Tests: called when a metadata server has just stopped (what somebody else does in the middle of a destruction).</summary>
    public Action? CephMdsStopped { get; set; }

    /// <summary>POST /nodes/{node}/ceph/start|stop (service=osd.N or mds.X): srvstart / srvstop tasks; the other services are not simulated.</summary>
    internal string CephService(string node, string? service, bool start)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureAllowed("/", "Sys.Modify");
            EnsureCeph(node);
            if (service is null || !ServiceRegex().IsMatch(service))
                throw FakePveException.Param("service", $"value does not match the regex pattern ('{service}')");
            if (!start && service.StartsWith("mds.", StringComparison.Ordinal) && _CephMds.FirstOrDefault(m => m.Name == service[4..]) is { } mds)
                return NewTask(node, "srvstop", service, () =>
                {
                    mds.State = "down:stopped";
                    CephMdsStopped?.Invoke();
                }, $"stopping service {service}");
            if (start && service.StartsWith("mds.", StringComparison.Ordinal) && _CephMds.FirstOrDefault(m => m.Name == service[4..]) is { } back)
                return NewTask(node, "srvstart", service, () => back.State = _CephFs.Count > 0 && _CephMds.All(m => m.State != "up:active") ? "up:active" : "up:standby",
                    $"starting service {service}");
            if (!service.StartsWith("osd.", StringComparison.Ordinal))
                throw new FakePveException(501, $"service '{service}' not simulated by the fake Proxmox");
            var osd = CephOsdOn(node, int.Parse(service[4..], CultureInfo.InvariantCulture));
            return NewTask(node, start ? "srvstart" : "srvstop", service, () =>
            {
                if (start)
                    CephSystemdStart(service, "start");
                osd.Stopped = !start;
            }, $"{(start ? "starting" : "stopping")} service {service}");
        }
    }

    /// <summary>Every OSD creation fails (tests: recreation cut off after the deletion).</summary>
    public bool CephCreateOsdFails { get; set; }

    /// <summary>Reads of GET …/disks/list in error right after each OSD creation (tests: transient Proxmox error).</summary>
    public int DiskListFailuresAfterOsdCreate { get; set; }

    /// <summary>disks/list reads still failing (<see cref="DiskListFailuresAfterOsdCreate" />).</summary>
    private int _DiskListFailures;

    /// <summary>Transient error of GET …/disks/list (500 and its reason, like an overloaded pvedaemon), if one is due.</summary>
    private void FailDiskListIfDue()
    {
        if (_DiskListFailures <= 0)
            return;
        _DiskListFailures--;
        throw new FakePveException(500, "got timeout");
    }

    /// <summary>OSDs whose DB is on another disk (metadata: "db" device).</summary>
    private readonly HashSet<int> _CephSeparateDb = [];

    /// <summary>OSDs that share another one's disk (osdid-list of that disk: both).</summary>
    private readonly Dictionary<int, int> _CephSharedDisk = [];

    /// <summary>
    ///     Layout of an OSD (tests): DB on another disk, or disk shared with another OSD (osdid-list of the disk, like several
    ///     OSDs per NVMe).
    /// </summary>
    public void SetCephOsdLayout(int osdId, bool separateDb = false, int? sharesDiskWith = null)
    {
        lock (_Lock)
        {
            if (separateDb)
                _CephSeparateDb.Add(osdId);
            if (sharesDiskWith is { } other)
                _CephSharedDisk[osdId] = other;
        }
    }

    /// <summary>OSDs carried by the disk of <paramref name="osdId" /> (osdid-list of GET …/disks/list).</summary>
    private int[] CephDiskOsds(int osdId) => _CephSharedDisk.TryGetValue(osdId, out var other) ? [osdId, other] : [osdId];

    /// <summary>
    ///     GET /nodes/{node}/ceph/cfg/value (config-keys "section:key;…"): values of ceph.conf and of the configuration database, per section;
    ///     a key never set (Ceph default value) is absent, as on a new cluster.
    /// </summary>
    internal Dictionary<string, object?> CephConfigValues(string node, string? keys)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureCeph(node);
            if (string.IsNullOrWhiteSpace(keys))
                throw FakePveException.Param("config-keys", "property is missing and it is not optional");
            var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var pair in keys.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = pair.Split(':', 2);
                if (parts.Length == 2 && _CephConfigDb.TryGetValue((parts[0], parts[1]), out var value))
                {
                    if (values.GetValueOrDefault(parts[0]) is not Dictionary<string, object?> section)
                        values[parts[0]] = section = new Dictionary<string, object?>(StringComparer.Ordinal);
                    section[parts[1]] = value;
                }
            }

            return values;
        }
    }

    /// <summary>
    ///     Ceph configuration database ("ceph config set") by (section, key): empty at the start, like a new cluster (msgr2 in "crc secure",
    ///     not encrypted). The Proxmox API does not write it: only the tests set it.
    /// </summary>
    private readonly Dictionary<(string Section, string Key), string> _CephConfigDb = [];

    /// <summary>Simulated "ceph config set {section} {key} {value}" (tests); null removes the key.</summary>
    internal void SetCephConfig(string section, string key, string? value)
    {
        lock (_Lock)
        {
            if (value is null)
                _CephConfigDb.Remove((section, key));
            else
                _CephConfigDb[(section, key)] = value;
        }
    }

    private FakeCephOsdDef CephOsdOn(string node, int id) =>
        CephOsdDefs().FirstOrDefault(d => d.Id == id && d.Node == node) ?? throw new FakePveException(500, $"OSD osd.{id} does not belong to node {node}!");

    private void EnsureCephPackages(string node)
    {
        if (!ScenarioCeph && !_CephBuild.Installed.Contains(node))
            throw new FakePveException(500, "binary not installed: /usr/bin/ceph-mon");
    }

    private void EnsureCephInitialized()
    {
        if (!ScenarioCeph && !_CephBuild.Initialized)
            throw new FakePveException(500, "pveceph configuration not initialized - missing '/etc/pve/ceph.conf'");
    }

    [GeneratedRegex(@"^\d{1,3}(\.\d{1,3}){3}/\d{1,2}$", RegexOptions.CultureInvariant)]
    private static partial Regex CidrRegex();

    /// <summary>"osd-create" argument accepted by the wilco-maint script: a whole disk.</summary>
    [GeneratedRegex(@"^(sd[a-z]+|vd[a-z]+|nvme[0-9]+n[0-9]+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex OsdDiskRegex();

    /// <summary>"crush-site" argument accepted by the script: a site name.</summary>
    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex CrushSiteRegex();

    /// <summary>"crush-rule" argument accepted by the script: 1, 2 or 2z, optionally followed by "_classe", or "h_classe".</summary>
    [GeneratedRegex("^((1|2|2z)(_[a-z0-9_]{1,16})?|h_[a-z0-9_]{1,16})$", RegexOptions.CultureInvariant)]
    private static partial Regex CrushRuleRegex();

    /// <summary>"osd-destroy" argument accepted by the script: a number without a leading zero.</summary>
    [GeneratedRegex(@"^(0|[1-9][0-9]{0,4})\z", RegexOptions.CultureInvariant)]
    private static partial Regex OsdIdRegex();

    [GeneratedRegex(@"^(mon|mds|osd|mgr)(\.[A-Za-z0-9\-]{1,32})?$", RegexOptions.CultureInvariant)]
    private static partial Regex ServiceRegex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex PoolNameRegex();

    /// <summary>Ceph set up through the API on a cluster that did not have it.</summary>
    private sealed class FakeCephBuild
    {
        public HashSet<string> Installed { get; } = new(StringComparer.Ordinal);
        public bool Initialized { get; set; }
        public string? Network { get; set; }
        public List<string> Monitors { get; } = [];
        public List<string> Managers { get; } = [];

        /// <summary>Data pools created through the API (POST /ceph/pool).</summary>
        public List<string> Pools { get; } = [];

        /// <summary>size and min_size of the pools created through the API.</summary>
        public Dictionary<string, (int Size, int MinSize)> PoolSizes { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>OSD defined on a disk: stopped (stop) or taken out (out) through the API.</summary>
    private sealed class FakeCephOsdDef(int id, string node, string dev, long size, bool scenario)
    {
        public int Id { get; } = id;
        public string Node { get; } = node;
        public string Dev { get; } = dev;
        public long Size { get; } = size;
        public bool Scenario { get; } = scenario;
        public bool Stopped { get; set; }
        public bool Out { get; set; }

        /// <summary>Disk class (--crush-device-class), ssd by default.</summary>
        public string Class { get; init; } = "ssd";

        /// <summary>Out since: Ceph drains it for the duration of a task (cmd-safety).</summary>
        public DateTimeOffset? OutAt { get; set; }
    }
}

/// <summary>Routes of the Ceph setup and of the actions on an OSD (FakePveState.CephSetup).</summary>
internal static class FakePveCephSetupApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state)
    {
        api.MapPost("/nodes/{node}/ceph/init", async (string node, HttpRequest request) =>
        {
            var form = await FakePveApp.FormAsync(request);
            state.CephInit(node, form.GetValueOrDefault("network"));
            return FakePveApp.Data(null);
        });
        api.MapPost("/nodes/{node}/ceph/mon/{monid}", (string node, string monid) => FakePveApp.Data(state.CephCreateMonitor(node, monid)));
        api.MapPost("/nodes/{node}/ceph/mgr/{id}", (string node, string id) => FakePveApp.Data(state.CephCreateManager(node, id)));
        // Reserved to root@pam (methods without a permissions block): an API token gets 403, as on PVE 9.2.
        api.MapPost("/nodes/{node}/ceph/osd", (string node) => FakePveApp.Data(state.CephCreateOsd(node)));
        api.MapDelete("/nodes/{node}/ceph/osd/{osdid:int}", (string node) => FakePveApp.Data(state.CephDestroyOsd(node)));
        api.MapPut("/nodes/{node}/disks/wipedisk", (string node) => FakePveApp.Data(state.WipeDisk(node)));
        api.MapGet("/nodes/{node}/disks/lvm", (string node) => FakePveApp.Data(state.Audited($"/nodes/{node}", () => state.LvmGroups(node))));
        api.MapDelete("/nodes/{node}/disks/lvm/{name}", (string node, string name, HttpRequest request) =>
            FakePveApp.Data(state.RemoveLvmGroup(node, name, request.Query["cleanup-disks"].ToString() is "1" or "true")));
        api.MapPost("/nodes/{node}/ceph/osd/{osdid:int}/in", (string node, int osdid) =>
        {
            state.CephOsdInOut(node, osdid, true);
            return FakePveApp.Data(null);
        });
        api.MapPost("/nodes/{node}/ceph/osd/{osdid:int}/out", (string node, int osdid) =>
        {
            state.CephOsdInOut(node, osdid, false);
            return FakePveApp.Data(null);
        });
        api.MapPost("/nodes/{node}/ceph/start", async (string node, HttpRequest request) =>
        {
            var form = await FakePveApp.FormAsync(request);
            return FakePveApp.Data(state.CephService(node, form.GetValueOrDefault("service"), start: true));
        });
        api.MapPost("/nodes/{node}/ceph/stop", async (string node, HttpRequest request) =>
        {
            var form = await FakePveApp.FormAsync(request);
            return FakePveApp.Data(state.CephService(node, form.GetValueOrDefault("service"), start: false));
        });
        api.MapPost("/nodes/{node}/ceph/restart", async (string node, HttpRequest request) =>
        {
            var form = await FakePveApp.FormAsync(request);
            return FakePveApp.Data(state.CephRestartService(node, form.GetValueOrDefault("service")));
        });
        api.MapGet("/nodes/{node}/ceph/cmd-safety", (string node, string? service, string? id, string? action) =>
            FakePveApp.Data(state.CephCmdSafety(node, service, id, action)));
        api.MapGet("/nodes/{node}/ceph/osd/{osdid:int}/metadata", (string node, int osdid) => FakePveApp.Data(state.CephOsdMetadata(node, osdid)));
        api.MapGet("/nodes/{node}/ceph/cfg/value", (string node, HttpRequest request) =>
            FakePveApp.Data(state.CephConfigValues(node, request.Query["config-keys"].ToString())));
        api.MapPost("/nodes/{node}/ceph/pool", async (string node, HttpRequest request) =>
        {
            var form = await FakePveApp.FormAsync(request);
            var application = form.GetValueOrDefault("application") ?? "rbd";
            return FakePveApp.Data(state.CephCreatePool(node, form.GetValueOrDefault("name"), form.GetValueOrDefault("add_storages") is "1" or "true" && application == "rbd",
                form.GetValueOrDefault("size"), form.GetValueOrDefault("min_size"), form));
        });
    }
}

/// <summary>
///     Simulated terminal of "pveceph install" (termproxy cmd=ceph_install): "user:ticket" authentication, apt-get
///     install output with the "[Y/n]" confirmation, then "installed ceph squid successfully!" and end of the session. CephInstallLogin option:
///     /bin/login, like a real Proxmox with an API token.
/// </summary>
internal sealed class FakeCephInstallTerminal(WebSocket socket, FakePveState state, string node, string ticket)
{
    private static readonly string[] _Packages =
        ["ceph", "ceph-base", "ceph-mds", "ceph-mgr", "ceph-mgr-modules-core", "ceph-mon", "ceph-osd", "ceph-volume", "cryptsetup-bin", "nvme-cli"];

    private readonly byte[] _Buffer = new byte[4096];

    public async Task RunAsync(CancellationToken ct)
    {
        try
        {
            var auth = await ReceiveAsync(ct);
            if (auth is null || auth != $"{state.Options.TokenId}:{ticket}\n")
                return;
            await SendAsync("OK", ct);

            if (state.Options.CephInstallLogin)
            {
                await SendAsync($"\r\n{node} login: ", ct);
                while (await ReceiveAsync(ct) is not null)
                {
                }

                return;
            }

            await SendAsync("\u001b[?1034h" + Lines("update available package list", "start installation", "Reading package lists... Done",
                "Building dependency tree... Done", "Reading state information... Done", "The following NEW packages will be installed:",
                "  " + string.Join(" ", _Packages), $"0 upgraded, {_Packages.Length} newly installed, 0 to remove and 0 not upgraded.",
                "Need to get 87.2 MB of archives.", "After this operation, 371 MB of additional disk space will be used.") + "Do you want to continue? [Y/n] ", ct);
            var answer = await ReceiveInputAsync(ct);
            if (answer is null)
                return;
            if (!answer.StartsWith('y') && !answer.StartsWith('Y'))
            {
                await SendAsync(Lines(answer.Trim(), "Abort.", "apt failed during ceph installation (256)"), ct);
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", ct);
                return;
            }

            await SendAsync(answer.Trim() + "\r\n", ct);
            for (var i = 0; i < _Packages.Length; i++)
                await SendAsync($"Get:{i + 1} http://download.proxmox.com/debian/ceph-squid trixie/no-subscription amd64 {_Packages[i]} amd64 19.2.3-pve1 [1 234 kB]\r\n", ct);
            await SendAsync("\r0% [Working]\r57% [Connecting to download.proxmox.com]\r" + Lines("Fetched 87.2 MB in 3s (29.1 MB/s)"), ct);
            foreach (var package in _Packages)
                await SendAsync(Lines($"Unpacking {package} (19.2.3-pve1) ...", $"Setting up {package} (19.2.3-pve1) ..."), ct);
            state.CompleteCephInstall(node);
            await SendAsync(Lines("", "installed ceph squid successfully!", "", "reloading API to load new Ceph RADOS library..."), ct);
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", ct);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
            // Client parti.
        }
    }

    private static string Lines(params string[] lines) => string.Concat(lines.Select(l => l + "\r\n"));

    private Task SendAsync(string text, CancellationToken ct) => socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Binary, true, ct);

    /// <summary>Next input ("0:length:data"); resizes and keep-alives ignored.</summary>
    private async Task<string?> ReceiveInputAsync(CancellationToken ct)
    {
        while (await ReceiveAsync(ct) is { } message)
        {
            if (!message.StartsWith("0:", StringComparison.Ordinal))
                continue;
            var colon = message.IndexOf(':', 2);
            return colon < 0 ? "" : message[(colon + 1)..];
        }

        return null;
    }

    private async Task<string?> ReceiveAsync(CancellationToken ct)
    {
        var result = await socket.ReceiveAsync(_Buffer, ct);
        return result.MessageType == WebSocketMessageType.Close ? null : Encoding.UTF8.GetString(_Buffer, 0, result.Count);
    }
}
