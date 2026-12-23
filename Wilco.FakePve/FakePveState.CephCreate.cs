using System.Globalization;
using System.Numerics;

namespace Wilco.FakePve;

/// <summary>
///     "New pool" and "New CephFS", like Proxmox: POST /nodes/{node}/ceph/pool (application, pg_num, pg_autoscale_mode,
///     crush_rule, target_size), GET /nodes/{node}/ceph/rules, GET and POST /nodes/{node}/ceph/mds[/{name}] (cephcreatemds task, MDS "up:standby"
///     when it ends), GET and POST /nodes/{node}/ceph/fs[/{name}] (cephfscreate task: pools "nom_data" and "nom_metadata", a standby MDS
///     becomes active, cephfs storage requested by add-storage). Refusals as 500 with the Proxmox reason: MDS or CephFS already there, no MDS
///     running, storage already defined. Several CephFS are allowed (Ceph Pacific and newer).
/// </summary>
public sealed partial class FakePveState
{
    private readonly Dictionary<string, FakeCephPoolSpec> _CephPoolSpecs = new(StringComparer.Ordinal);
    private readonly List<FakeCephMds> _CephMds = [];
    private readonly List<(string Name, string Data, string Metadata)> _CephFs = [];

    /// <summary>PGs, autoscaler mode, rule and usage of a created pool; parameter out of the Proxmox bounds: 400.</summary>
    internal FakeCephPoolSpec CephPoolSpecOf(IReadOnlyDictionary<string, string> form)
    {
        var application = form.GetValueOrDefault("application") ?? "rbd";
        if (application is not ("rbd" or "cephfs" or "rgw"))
            throw FakePveException.Param("application", "value 'x' does not have a value in the enumeration 'rbd, cephfs, rgw'");
        var mode = form.GetValueOrDefault("pg_autoscale_mode") ?? "warn";
        if (mode is not ("on" or "warn" or "off"))
            throw FakePveException.Param("pg_autoscale_mode", "value does not have a value in the enumeration 'on, off, warn'");
        var pgNum = 128;
        if (form.GetValueOrDefault("pg_num") is { } pg && (!int.TryParse(pg, NumberStyles.None, CultureInfo.InvariantCulture, out pgNum) || pgNum is < 1 or > 32768))
            throw FakePveException.Param("pg_num", "value must have a maximum value of 32768");
        var rule = form.GetValueOrDefault("crush_rule") ?? "replicated_rule";
        lock (_Lock)
        {
            if (!CephRuleNames().Contains(rule, StringComparer.Ordinal))
                throw new FakePveException(500, $"Rule '{rule}' does not exist");
        }

        return new FakeCephPoolSpec(pgNum, mode, rule, application);
    }

    /// <summary>GET /nodes/{node}/ceph/rules: rules of the simulated CRUSH map (<see cref="CephRuleNames" />).</summary>
    internal List<Dictionary<string, object?>> CephRules(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureCeph(node);
            return [.. CephRuleNames().Select(name => new Dictionary<string, object?> { ["name"] = name })];
        }
    }

    /// <summary>GET /nodes/{node}/ceph/mds : name, host, addr, state, comme Proxmox.</summary>
    internal List<Dictionary<string, object?>> CephMdsList(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            return
            [
                .. _CephMds.Select(m => new Dictionary<string, object?>
                {
                    ["name"] = m.Name, ["host"] = m.Host, ["addr"] = $"10.0.0.{10 + _CephMds.IndexOf(m)}:6800/1", ["state"] = m.State,
                    ["standby_replay"] = 0
                })
            ];
        }
    }

    /// <summary>POST /nodes/{node}/ceph/mds/{name}: cephcreatemds task on this node; MDS already there: 500; Ceph absent from the node: 500.</summary>
    internal string CephCreateMds(string node, string name)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureAllowed("/", "Sys.Modify");
            EnsureCeph(node);
            if (_CephMds.Any(m => m.Name == name))
                throw new FakePveException(500, $"ceph MDS directory '/var/lib/ceph/mds/ceph-{name}' already exists");
            return NewTask(node, "cephcreatemds", $"mds.{name}", () => _CephMds.Add(new FakeCephMds(name, node) { State = "up:standby" }),
                $"creating MDS directory '/var/lib/ceph/mds/ceph-{name}'");
        }
    }

    /// <summary>GET /nodes/{node}/ceph/fs : name, metadata_pool, data_pool.</summary>
    internal List<Dictionary<string, object?>> CephFsList(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureCeph(node);
            return [.. _CephFs.Select(fs => new Dictionary<string, object?> { ["name"] = fs.Name, ["metadata_pool"] = fs.Metadata, ["data_pool"] = fs.Data })];
        }
    }

    /// <summary>
    ///     POST /nodes/{node}/ceph/fs/{name} (pg_num, add-storage): Proxmox refusals first (CephFS already there, no MDS running, storage already
    ///     defined), then the cephfscreate task: two pools, a standby MDS made active, cephfs storage.
    /// </summary>
    internal string CephCreateFs(string node, string name, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureAllowed("/", "Sys.Modify");
            EnsureCeph(node);
            var pgNum = 128;
            if (form.GetValueOrDefault("pg_num") is { } pg && (!int.TryParse(pg, NumberStyles.None, CultureInfo.InvariantCulture, out pgNum) || pgNum is < 8 or > 32768))
                throw FakePveException.Param("pg_num", "value must have a minimum value of 8");
            var addStorage = form.GetValueOrDefault("add-storage") is "1" or "true";
            if (_CephFs.Any(fs => fs.Name == name))
                throw new FakePveException(500, $"ceph fs '{name}' already exists");
            if (!_CephMds.Any(m => m.State.StartsWith("up:", StringComparison.Ordinal)))
                throw new FakePveException(500, "no running Metadata Server (MDS) found!");
            if (addStorage && _Storages.Any(s => s.Id == name))
                throw new FakePveException(500, $"storage ID '{name}' already defined");
            var (data, metadata) = ($"{name}_data", $"{name}_metadata");
            var metadataPg = pgNum >= 32 ? pgNum / 4 : 8;
            return NewTask(node, "cephfscreate", name, () =>
            {
                foreach (var (pool, count) in new[] { (data, pgNum), (metadata, BitOperations.IsPow2(metadataPg) ? metadataPg : 8) })
                {
                    _CephBuild.Pools.Add(pool);
                    _CephPoolSpecs[pool] = new FakeCephPoolSpec(count, "on", "replicated_rule", "cephfs");
                }

                _CephFs.Add((name, data, metadata));
                if (_CephMds.FirstOrDefault(m => m.State == "up:standby") is { } standby)
                    standby.State = "up:active";
                if (addStorage)
                    _Storages.Add(new FakeStorage { Id = name, Type = "cephfs", Shared = true, Content = "backup,iso,vztmpl,snippets", Total = CephOsds().Sum(o => o.Size) / 3 });
            }, $"creating data pool '{data}'...");
        }
    }

    internal static void MapCephCreate(RouteGroupBuilder api, FakePveState state)
    {
        api.MapGet("/nodes/{node}/ceph/rules", (string node) => FakePveApp.Data(state.CephRules(node)));
        api.MapPost("/nodes/{node}/ceph/mds/{name}", (string node, string name) => FakePveApp.Data(state.CephCreateMds(node, name)));
        api.MapGet("/nodes/{node}/ceph/fs", (string node) => FakePveApp.Data(state.CephFsList(node)));
        api.MapPost("/nodes/{node}/ceph/fs/{name}", async (string node, string name, HttpRequest request) =>
            FakePveApp.Data(state.CephCreateFs(node, name, await FakePveApp.FormAsync(request))));
    }

    /// <summary>Metadata server: name (that of the node), node, state.</summary>
    private sealed class FakeCephMds(string name, string host)
    {
        public string Name { get; } = name;
        public string Host { get; } = host;
        public string State { get; set; } = "up:standby";
    }
}

/// <summary>PGs, autoscaler mode, CRUSH rule and usage of a pool created through the API.</summary>
internal sealed record FakeCephPoolSpec(int PgNum, string Autoscale, string Rule, string Application);
