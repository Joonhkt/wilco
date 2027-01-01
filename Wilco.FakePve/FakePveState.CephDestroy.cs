using System.Globalization;

namespace Wilco.FakePve;

/// <summary>
///     Ceph page, like Proxmox: PUT /nodes/{node}/ceph/pool/{nom} with size, min_size, target_size_ratio and
///     pg_autoscale_mode together (cephsetpool task); DELETE /nodes/{node}/ceph/pool/{nom} (remove_storages) and …/ceph/fs/{nom} (remove-pools,
///     remove-storages), refused like Ceph as long as "mon_allow_pool_delete" is not set ("ceph-pool-delete 1|0" of the SSH key, version
///     64); a CephFS with an active metadata server is refused; GET /nodes/{node}/ceph/log (lines { n, t }, DBG included).
/// </summary>
public sealed partial class FakePveState
{
    private readonly HashSet<string> _CephPoolsDestroyed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _CephRatios = new(StringComparer.Ordinal);

    /// <summary>"mon_allow_pool_delete" set in Ceph's configuration database (through the SSH key).</summary>
    public bool CephPoolDeleteAllowed { get; private set; }

    /// <summary>For the tests: number of times destruction was allowed then withdrawn.</summary>
    public int CephPoolDeleteToggles { get; private set; }

    internal FakeShellAnswer? CephPoolDeleteSsh(string node, string? command)
    {
        if (command is null || !command.StartsWith("ceph-pool-delete", StringComparison.Ordinal))
            return null;
        if (Shell(node).Version < 64 || command is not ("ceph-pool-delete 1" or "ceph-pool-delete 0"))
            return Refused(command);
        lock (_Lock)
        {
            EnsureNode(node);
            CephPoolDeleteAllowed = command.EndsWith('1');
            CephPoolDeleteToggles++;
            SetCephConfig("mon", "mon_allow_pool_delete", CephPoolDeleteAllowed ? "true" : null);
            return new FakeShellAnswer(0, [$"pool-delete={(CephPoolDeleteAllowed ? 1 : 0)}"]);
        }
    }

    internal string EditCephPool(string node, string name, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureCeph(node);
            EnsureAllowed("/", "Sys.Modify");
            if (CephPools(node).FirstOrDefault(p => (string?)p["pool_name"] == name) is not { } pool)
                throw new FakePveException(500, $"pool '{name}' does not exist");
            int Copies(string key) => form.TryGetValue(key, out var v)
                ? int.TryParse(v, CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 7 ? n
                : throw FakePveException.Param($"{key}", $"value must have a maximum value of 7")
                : (int)pool[key]!;
            var (size, minSize) = (Copies("size"), Copies("min_size"));
            double? ratio = form.TryGetValue("target_size_ratio", out var r)
                ? double.TryParse(r, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d >= 0 ? d
                : throw FakePveException.Param("target_size_ratio", "type check ('number') failed")
                : null;
            var mode = form.GetValueOrDefault("pg_autoscale_mode");
            if (mode is not (null or "on" or "warn" or "off"))
                throw FakePveException.Param("pg_autoscale_mode", "value does not have a value in the enumeration 'off, on, warn'");
            var rule = (string)pool["crush_rule_name"]!;
            var ruleId = Convert.ToInt32(pool["crush_rule"], CultureInfo.InvariantCulture);
            return NewTask(node, "cephsetpool", name, () =>
            {
                _CephPoolRules[name] = (rule, ruleId, size, minSize);
                if (ratio is { } value)
                    _CephRatios[name] = value;
                if (mode is not null)
                    _CephAutoscale[name] = mode;
            }, $"pool {name}: applying size = {size}, min_size = {minSize}");
        }
    }

    internal string DestroyCephPool(string node, string name, bool removeStorages)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureCeph(node);
            EnsureAllowed("/", "Sys.Modify");
            if (CephPools(node).All(p => (string?)p["pool_name"] != name))
                throw new FakePveException(500, $"pool '{name}' does not exist");
            // Like Proxmox: the refusal comes from mon_command in the cephdestroypool worker, not from the call.
            return NewTask(node, "cephdestroypool", name, () =>
            {
                if (!CephPoolDeleteAllowed)
                    throw new FakePveException(500,
                        "mon_command failed - pool deletion is disabled; you must first set the mon_allow_pool_delete config option to true before you can destroy a pool");
                _CephPoolsDestroyed.Add(name);
                if (removeStorages)
                    _Storages.RemoveAll(s => s.Type == "rbd" && (s.Config?.GetValueOrDefault("pool") as string ?? s.Id) == name);
            }, $"destroying pool {name}");
        }
    }

    internal string DestroyCephFs(string node, string name, bool removePools)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureCeph(node);
            EnsureAllowed("/", "Sys.Modify");
            var index = _CephFs.FindIndex(f => f.Name == name);
            if (index < 0)
                throw new FakePveException(500, $"no such cephfs '{name}'");
            if (_CephMds.Any(m => m.State == "up:active"))
                throw new FakePveException(500, $"ceph fs '{name}' has active MDS, please stop all MDS first");
            if (removePools && !CephPoolDeleteAllowed)
                throw new FakePveException(500, "mon_command failed - pool deletion is disabled; you must first set the mon_allow_pool_delete config option to true");
            var fs = _CephFs[index];
            return NewTask(node, "cephdestroyfs", name, () =>
            {
                _CephFs.RemoveAll(f => f.Name == name);
                if (!removePools)
                    return;
                _CephPoolsDestroyed.Add(fs.Data);
                _CephPoolsDestroyed.Add(fs.Metadata);
            }, $"destroying cephfs {name}");
        }
    }

    /// <summary>All the log lines, oldest first: 5,000 DBG lines then the useful lines (the end of the file, like Proxmox).</summary>
    internal List<string> CephLogLines(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureCeph(node);
            var now = DateTimeOffset.UtcNow;
            // Ceph format: "2026-11-11T09:12:03.123456+0000".
            string At(int minutes) => now.AddMinutes(-minutes).ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff", CultureInfo.InvariantCulture) + "+0000";
            var filler = Enumerable.Range(0, 5000).Select(i =>
                $"{now.AddMinutes(-300).AddSeconds(i).ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff", CultureInfo.InvariantCulture)}+0000 mgr.pve-node-01 (mgr.4120) {i} : cluster [DBG] pgmap v{i}: 129 pgs: 129 active+clean");
            string[] lines =
            [
                $"{At(260)} mon.pve-node-02 (mon.1) 812 : cluster [INF] mon.pve-node-02 calling monitor election",
                $"{At(200)} osd.7 (osd.7) 64 : cluster [ERR] osd.7 unreachable from pve-node-03",
                $"{At(170)} mgr.pve-node-01 (mgr.4120) 9921 : cluster [DBG] pgmap v9921: 129 pgs: 129 active+clean",
                $"{At(150)} osd.2 (osd.2) 211 : cluster [INF] 3.1f scrub ok",
                $"{At(30)} mon.pve-node-01 (mon.0) 1904 : cluster [WRN] Health check failed: 1 slow ops, oldest one blocked for 31 sec, osd.4 has slow ops (SLOW_OPS)",
                $"{At(28)} mon.pve-node-01 (mon.0) 1905 : cluster [INF] osd.4 marked itself up"
            ];
            return [.. filler, .. lines];
        }
    }
}

/// <summary>Ceph pool management routes (FakePveState.CephDestroy).</summary>
internal static class FakePveCephDestroyApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state)
    {
        api.MapDelete("/nodes/{node}/ceph/pool/{name}", (string node, string name, string? remove_storages) =>
            FakePveApp.Data(state.DestroyCephPool(node, name, remove_storages == "1")));
        api.MapDelete("/nodes/{node}/ceph/fs/{name}", (string node, string name, HttpRequest request) =>
            FakePveApp.Data(state.DestroyCephFs(node, name, request.Query["remove-pools"] == "1")));
        api.MapGet("/nodes/{node}/ceph/log", (string node, int? start, int? limit) =>
        {
            // Like Proxmox: "limit" lines from rank "start" (0: the beginning of the file), and the total next to "data".
            var lines = state.CephLogLines(node);
            return FakePveApp.Data(FakePveApp.LogPage(lines, start ?? 0, limit ?? 50), "total", lines.Count);
        });
    }
}
