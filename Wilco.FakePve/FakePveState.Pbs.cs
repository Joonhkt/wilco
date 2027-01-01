using System.Globalization;

namespace Wilco.FakePve;

/// <summary>
///     PVE side of the PBS backups: configuration of the storages (GET /storage, the "pbs" storage writes into the "backups" datastore of the
///     fake PBS, namespace = cluster name, user bkp@pbs); on the first fake cluster, VM 106 whose PBS group belongs to
///     root@pam: its backup to PBS fails ("backup owner check failed"), and the failed vzdump task of the night says so.
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>User of the "pbs" storage (the fake PBS gives it its groups).</summary>
    private const string PbsUsername = "bkp@pbs";

    /// <summary>VM whose PBS group has another owner (first fake cluster).</summary>
    private const int PbsOwnerMismatchVmId = 106;

    /// <summary>Datastore of the fake PBS where the "pbs" storage writes.</summary>
    internal const string PbsDatastore = "backups";

    /// <summary>Backups made on the linked "pbs" storage, not yet written to the fake PBS (<see cref="FakePbsLink" />).</summary>
    private readonly List<FakeBackup> _PbsOutbox = [];

    internal string PbsNamespace => Options.PbsNamespace ?? Options.ClusterName;

    /// <summary>Initial "pbs" storage (without added configuration) linked to the fake PBS (FAKEPVE_PBS_URL).</summary>
    private bool IsLinkedPbs(FakeStorage storage) => storage is { Type: "pbs", Config: null } && Options.PbsUrl is not null;

    /// <summary>Does the read target the backups of the linked "pbs" storage (to be read from the fake PBS)?</summary>
    internal bool ReadsLinkedPbs(string node, string storage, string? content)
    {
        lock (_Lock)
            return content is null or "backup" && _Storages.FirstOrDefault(s => s.Id == storage && s.IsOn(node)) is { } s && IsLinkedPbs(s);
    }

    /// <summary>Backups to write to the fake PBS (tasks that have come due included), removed from the queue.</summary>
    internal List<FakeBackup> TakePbsOutbox()
    {
        lock (_Lock)
        {
            Tick();
            var pending = _PbsOutbox.ToList();
            _PbsOutbox.Clear();
            return pending;
        }
    }

    /// <summary>Fake PBS unreachable: the backups go back to the head of the queue, sent again on the next pass.</summary>
    internal void ReturnPbsOutbox(IReadOnlyList<FakeBackup> backups)
    {
        lock (_Lock)
            _PbsOutbox.InsertRange(0, backups);
    }

    /// <summary>
    ///     PBS refusal for this backup (null: accepted), as vzdump writes it for a VM: the QMP "backup" command fails when
    ///     connecting to the PBS.
    /// </summary>
    private string? PbsBackupRefusal(FakeGuest guest, FakeStorage storage) =>
        storage.Type == "pbs" && Options.Seed == 1 && guest.VmId == PbsOwnerMismatchVmId ? OwnerRefusal(guest.VmId) : null;

    private static string OwnerRefusal(int vmId) =>
        string.Create(CultureInfo.InvariantCulture,
            $"VM {vmId} qmp command 'backup' failed - backup connect failed: command error: backup owner check failed ({PbsUsername} != root@pam)");

    /// <summary>Log of the failed vzdump task of the night (VM 106): the reason, as vzdump writes it.</summary>
    private void SeedPbs()
    {
        var failed = _Tasks.FirstOrDefault(t => t is { Type: "vzdump", Id: "106", Finished: true } && t.ExitStatus == "job errors");
        var guest = _Guests.FirstOrDefault(g => g.VmId == PbsOwnerMismatchVmId);
        if (failed is null || guest is null)
            return;

        var reason = Options.Seed == 1 ? OwnerRefusal(PbsOwnerMismatchVmId) : "VM 106 qmp command 'backup' failed - got timeout";
        failed.Log.AddRange(
        [
            $"INFO: starting new backup job: vzdump 106 --storage pbs --mode snapshot --notes-template '{{{{guestname}}}}'",
            "INFO: Starting Backup of VM 106 (qemu)",
            $"INFO: Backup started at {failed.Start.ToLocalTime():yyyy-MM-dd HH:mm:ss}",
            "INFO: status = running",
            $"INFO: VM Name: {guest.Name}",
            $"ERROR: {reason}",
            "INFO: aborting backup job",
            $"ERROR: Backup of VM 106 failed - {reason}",
            $"INFO: Failed at {failed.End.ToLocalTime():yyyy-MM-dd HH:mm:ss}",
            "INFO: Backup job finished with errors"
        ]);
    }

    /// <summary>
    ///     GET /cluster/backup: the cluster's nightly backup job to "pbs", which covers the VMs of the demo backup plan
    ///     (<see cref="FakeBackupPlan.Covers" />); no job without a "pbs" storage.
    /// </summary>
    internal List<Dictionary<string, object?>> BackupJobs()
    {
        lock (_Lock)
        {
            EnsureAllowed("/", "Sys.Audit");
            // The initial nightly one, as long as it has been neither modified nor deleted (FakePveState.ConfigCluster), then the written backups.
            var nightly = _NightlyTouched ? null : NightlyJob();
            return [.. nightly is null ? [] : new[] { nightly }, .. StoredBackupJobs()];
        }
    }

    /// <summary>The initial nightly backup to "pbs"; null without a "pbs" storage.</summary>
    private Dictionary<string, object?>? NightlyJob()
    {
        if (_Storages.All(s => s.Id != "pbs"))
            return null;
        var covered = _Guests.Where(g => FakeBackupPlan.Covers(PbsNamespace, g.VmId)).Select(g => g.VmId).Order();
        return new Dictionary<string, object?>
        {
            ["id"] = "backup-nightly", ["type"] = "vzdump", ["enabled"] = 1, ["schedule"] = "01:00", ["storage"] = "pbs", ["mode"] = "snapshot",
            ["vmid"] = string.Join(',', covered.Select(id => id.ToString(CultureInfo.InvariantCulture))), ["notes-template"] = "{{guestname}}"
        };
    }

    /// <summary>GET /storage: configuration of the storages ("type" filter), in the /etc/pve/storage.cfg format.</summary>
    internal List<Dictionary<string, object?>> StorageConfigs(string? type)
    {
        lock (_Lock)
        {
            EnsureAllowed("/storage", "Datastore.Audit");
            return _Storages.Where(s => type is null || s.Type == type).Select(StorageConfig).ToList();
        }
    }

    /// <summary>GET /storage/{storage}.</summary>
    internal Dictionary<string, object?> StorageConfig(string id)
    {
        lock (_Lock)
        {
            EnsureAllowed($"/storage/{id}", "Datastore.Audit");
            return StorageConfig(_Storages.FirstOrDefault(s => s.Id == id) ?? throw new FakePveException(500, $"storage '{id}' does not exist"));
        }
    }

    private Dictionary<string, object?> StorageConfig(FakeStorage s)
    {
        var config = new Dictionary<string, object?> { ["storage"] = s.Id, ["type"] = s.Type, ["content"] = s.Content, ["digest"] = "5f2b1c9e0d" };
        // RBD storage of the cluster's Ceph: its pool bears the storage name (like pveceph pool create --add_storages).
        if (s.Type == "rbd" && s.Config?.ContainsKey("pool") != true)
            config["pool"] = s.Id;
        if (s.Nodes is { } nodes)
            config["nodes"] = string.Join(',', nodes);
        if (s.Disabled)
            config["disable"] = 1;
        if (s.Prune is { } prune)
            config["prune-backups"] = prune;
        if (s.Config is { } added)
        {
            foreach (var (key, value) in added)
                config[key] = value;
            return config;
        }

        switch (s.Type)
        {
            case "pbs":
                config["server"] = Options.PbsServer;
                config["datastore"] = PbsDatastore;
                config["username"] = PbsUsername;
                config["namespace"] = PbsNamespace;
                if (s.Fingerprint != "")
                    config["fingerprint"] = s.Fingerprint ?? "a5:3c:17:9e:2b:44:0f:81:6d:c2:97:30:5e:b8:14:aa:6f:02:d9:3b:71:c4:58:e6:0a:9d:23:f1:bc:47:86:15";
                config.TryAdd("prune-backups", "keep-all=1");
                if (Options.PbsEncryptionKey is { } key)
                    config["encryption-key"] = key;
                break;
            case "nfs":
                config["server"] = string.Create(CultureInfo.InvariantCulture, $"{SiteNet(Options.Seed, 0)}.50");
                config["export"] = s.Id == "nfs-backup" ? "/export/backup" : $"/export/{s.Id}";
                config["path"] = $"/mnt/pve/{s.Id}";
                config["options"] = "vers=4.2";
                config.TryAdd("prune-backups", "keep-last=3");
                break;
            case "dir":
                config["path"] = "/var/lib/vz";
                config.TryAdd("prune-backups", "keep-all=1");
                break;
            case "lvmthin":
                config["vgname"] = "pve";
                config["thinpool"] = "data";
                break;
            case "rbd":
                config["pool"] = s.Id;
                config["krbd"] = 0;
                break;
            case "zfspool":
                config["pool"] = s.Id;
                config["sparse"] = 1;
                break;
        }

        return config;
    }
}

internal static class FakePvePbsApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state)
    {
        api.MapGet("/storage", (string? type) =>
        {
            state.EnsureStoragesReadable();
            return FakePveApp.Data(state.StorageConfigs(type));
        });
        api.MapGet("/cluster/backup", () => FakePveApp.Data(state.BackupJobs()));
        api.MapGet("/storage/{storage}", (string storage) =>
        {
            state.EnsureStoragesReadable();
            return FakePveApp.Data(state.StorageConfig(storage));
        });
    }
}
