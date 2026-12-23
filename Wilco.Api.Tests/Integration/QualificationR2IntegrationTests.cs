using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Qualification R2: "Replace" import subject to the refusals of "Delete", Ceph data pool (erasure coding) counted, node
///     removal (backup limited to the node, single migration during the removal refused).
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class QualificationR2IntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public async Task TearDown()
    {
        _Client?.Dispose();
        if (_Factory is not null)
            await _Factory.DisposeAsync();
    }

    private async Task StartAsync(TimeSpan task)
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync(o => o with { TaskDuration = task });
        _Client = _Factory.CreateClient();
        await ApiFactory.AllowSlowMachineAsync(_Client);
    }

    private async Task<T> GetAsync<T>(string url) => (await _Client.GetFromJsonAsync<ApiResponse<T>>(url, ApiFactory.Json))!.Data!;

    private async Task<T> PostAsync<T>(string url, object body)
    {
        var r = await _Client.PostAsJsonAsync(url, body, ApiFactory.Json);
        var text = await r.Content.ReadAsStringAsync();
        var b = JsonSerializer.Deserialize<ApiResponse<T>>(text, ApiFactory.Json);
        Assert.That(b!.Success, Is.True, $"{url} {(int)r.StatusCode} {text}");
        return b.Data!;
    }

    /// <summary>
    ///     Invariant: "Replace" only destroys what the check has shown, and never what the Delete button refuses. Datacenters
    ///     part in "Replace" with a file without datacenter B: B (refused by Delete: Lab environment) is removed, its linked
    ///     rows (scheduled snapshot deletions…) go in cascade, the summary only says "1 removed".
    /// </summary>
    [Test]
    public async Task ImportReplace_WhenTheFileLacksADatacenter_ShouldNotWipeWhatDeleteRefusesNorHiddenRows()
    {
        await StartAsync(TimeSpan.FromSeconds(1));
        var a = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var export = await PostAsync<ConfigurationExportDto>("/api/configuration/export",
            new ConfigurationExportRequest { Parts = [ConfigurationParts.Datacenters], Secrets = ConfigurationSecrets.Excluded });
        var b = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var contexts = _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        await using (var db = await contexts.CreateDbContextAsync())
        {
            db.LaboEnvironments.Add(new LaboEnvironmentRow
            {
                Id = "env-r2", Name = "env-r2", OwnerId = "u1", OwnerName = "Owner", DatacenterId = b.Id, State = LaboState.Ready,
                CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddDays(10)
            });
            db.SnapshotExpiries.Add(new SnapshotExpiryRow
            {
                DatacenterId = b.Id, VmId = 107, VmName = "vm-b", JobId = "job-r2", Snapshot = "avant-maj", Mode = SnapshotAutoDelete.Day, State = SnapshotAutoState.Planned,
                DueAt = DateTimeOffset.UtcNow.AddDays(1), CreatedAt = DateTimeOffset.UtcNow, UserId = "u1", UserEmail = "owner@example.com", UserRolesJson = "[]", AccessJson = "{}"
            });
            await db.SaveChangesAsync();
        }

        var refused = await _Client.DeleteAsync($"/api/datacenters/{b.Id}");
        TestContext.Out.WriteLine("Supprimer B : " + (int)refused.StatusCode + " " + await refused.Content.ReadAsStringAsync());
        Assert.That(refused.IsSuccessStatusCode, Is.False, "le bouton Supprimer refuse B (environnement Labo)");

        var request = new ConfigurationImportRequest
        {
            ContentBase64 = export.ContentBase64, Modes = new Dictionary<string, ConfigurationImportMode> { [ConfigurationParts.Datacenters] = ConfigurationImportMode.Replace }
        };
        var verified = await PostAsync<ConfigurationImportReportDto>("/api/configuration/verifier", request);
        TestContext.Out.WriteLine("vérification : " + JsonSerializer.Serialize(verified.Parts, ApiFactory.Json));
        var imported = await _Client.PostAsJsonAsync("/api/configuration/importer", request with { VerificationToken = verified.VerificationToken }, ApiFactory.Json);
        TestContext.Out.WriteLine("import : " + (int)imported.StatusCode + " " + (await imported.Content.ReadAsStringAsync())[..300]);

        await using var after = await contexts.CreateDbContextAsync();
        var bLeft = await after.Endpoints.AnyAsync(e => e.Id == b.Id);
        var expiries = await after.SnapshotExpiries.CountAsync(s => s.DatacenterId == b.Id);
        var envs = await after.LaboEnvironments.CountAsync(e => e.DatacenterId == b.Id);
        TestContext.Out.WriteLine($"après : datacenter B présent={bLeft} ; suppressions de snapshot prévues de B={expiries} ; environnements Labo pointant B={envs}");
        Assert.Multiple(() =>
        {
            Assert.That(bLeft, Is.True, "« Remplacer » a retiré B, que Supprimer refuse (environnement Labo laissé orphelin)");
            Assert.That(expiries, Is.EqualTo(1), "lignes liées à B effacées en cascade, absentes du bilan de vérification");
            Assert.That(JsonSerializer.Serialize(verified.Parts, ApiFactory.Json), Does.Contain(JsonEncodedText.Encode(Messages.Configuration_Warning_RowKept.Split('{')[0].Trim()).ToString()),
                "la vérification dit que B est gardé, et pourquoi");
        });
    }

    /// <summary>
    ///     Invariant: a pool that carries disks is never destroyed. Proxmox erasure-coded pool (pveceph pool create
    ///     --erasure-coding): the RBD storage has pool=X-metadata and data-pool=X-data; the VM data is in X-data. The destruction plan
    ///     of X-data sees neither the storage nor the VMs: nothing refuses.
    /// </summary>
    [Test]
    public async Task CephPoolDestroy_WhenThePoolIsTheDataPoolOfAnRbdStorage_ShouldRefuse()
    {
        await StartAsync(TimeSpan.FromSeconds(1));
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var before = await GetAsync<CephDestroyPlanDto>($"/api/datacenters/{dc.Id}/ceph/pools/ceph-vm/destroy");
        TestContext.Out.WriteLine("plan ceph-vm (pool=ceph-vm) : " + JsonSerializer.Serialize(before, ApiFactory.Json));

        using var pve = _Factory.CreateFakePveClient();
        var list = JsonNode.Parse(await pve.GetStringAsync("api2/json/storage"))!;
        foreach (var s in list["data"]!.AsArray())
            if ((string?)s!["storage"] == "ceph-vm")
            {
                s["pool"] = "ceph-vm-metadata";
                s["data-pool"] = "ceph-vm";
            }

        _Factory.Network.Tamper("/api2/json/storage", list.ToJsonString());
        var plan = await GetAsync<CephDestroyPlanDto>($"/api/datacenters/{dc.Id}/ceph/pools/ceph-vm/destroy");
        TestContext.Out.WriteLine("plan ceph-vm (data-pool de ceph-vm) : " + JsonSerializer.Serialize(plan, ApiFactory.Json));
        Assert.That(plan.Refusal, Is.Not.Null, "pool de données du stockage ceph-vm (disques des VM) : destruction permise, VM et stockage non vus");
    }

    /// <summary>
    ///     Invariant: removing a node is refused (or the plan handles it) as long as something depends on it. A scheduled backup limited to the
    ///     node (node=… in jobs.cfg: "only runs on this node"): no refusal, step or warning on the removal page; after the
    ///     removal, Proxmox never runs it again, the moved VMs are no longer backed up, without saying anything.
    /// </summary>
    [Test]
    public async Task RemovalPage_WhenABackupJobIsPinnedToTheNode_ShouldMentionIt()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync(o => o);
        _Client = _Factory.CreateClient();
        await ApiFactory.AllowSlowMachineAsync(_Client);
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var state = _Factory.FakePveState;
        var nodes = state.NodeStates().Select(n => n.Name).ToList();
        var vms = state.Resources().Where(r => r["type"] is "qemu" && r["template"] is 0).Select(r => (Id: (int)r["vmid"]!, Node: (string)r["node"]!)).ToList();
        var node = vms.GroupBy(v => v.Node).OrderByDescending(g => g.Count()).First().Key;
        var onNode = vms.Where(v => v.Node == node).Select(v => v.Id).ToList();
        TestContext.Out.WriteLine($"nodes={string.Join(',', nodes)} node={node} vms={string.Join(',', onNode)}");

        var jobs = await _Client.GetStringAsync($"/api/datacenters/{dc.Id}/cluster-config/backup-jobs");
        TestContext.Out.WriteLine("jobs before: " + jobs[..Math.Min(600, jobs.Length)]);
        string? storage = null;
        foreach (var candidate in new[] { "pbs-main", "nas-backup", "backup", "local", "pbs" })
        {
            var req = new BackupJobRequest { Id = "r2-pinned-" + candidate, Schedule = "21:00", Storage = candidate, Selection = BackupSelection.VmIds, VmIds = onNode, Node = node };
            var r = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/cluster-config/backup-jobs", req, ApiFactory.Json);
            var text = await r.Content.ReadAsStringAsync();
            TestContext.Out.WriteLine($"create on {candidate}: {(int)r.StatusCode} {text[..Math.Min(250, text.Length)]}");
            if (r.IsSuccessStatusCode) { storage = candidate; break; }
        }

        Assert.That(storage, Is.Not.Null, "backup job created");
        var created = await _Client.GetStringAsync($"/api/datacenters/{dc.Id}/cluster-config/backup-jobs");
        Assert.That(created, Does.Contain("r2-pinned-"), "job listed");

        var page = await _Client.GetStringAsync($"/api/datacenters/{dc.Id}/node-removal?node={Uri.EscapeDataString(node)}");
        TestContext.Out.WriteLine("removal page: " + page);
        Assert.That(page, Does.Contain("r2-pinned-").IgnoreCase,
            $"retrait de {node} : la sauvegarde programmée limitée à {node} (VM {string.Join(',', onNode)}) n'est citée nulle part (ni refus, ni étape)");
    }

    /// <summary>
    ///     Invariant: removing a node is never bypassed by an action started during the removal. Removal of pve-node-03 in progress (unfinished
    ///     "node-remove" job): a single migration TO pve-node-03 is accepted (no guard: only bulk migration and the
    ///     tools read MassGestureRules); the emptied node is also the freest for "(auto)". The VM arrives after the "no more VMs"
    ///     check, the node shutdown stops it, then delnode refuses: removal stuck with the node down.
    /// </summary>
    [Test]
    public async Task Migrate_WhenTheTargetNodeIsBeingRemoved_ShouldBeRefused()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync(o => o with { TaskDuration = TimeSpan.FromSeconds(1) });
        _Client = _Factory.CreateClient();
        await ApiFactory.AllowSlowMachineAsync(_Client);
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var state = _Factory.FakePveState;
        const string removed = "pve-node-03";
        var candidates = state.Resources().Where(r => r["type"] is "qemu" && r["template"] is 0 && (string)r["node"]! != removed)
            .Select(r => (Id: (int)r["vmid"]!, Node: (string)r["node"]!)).Where(v => v.Id is not (101 or 105)).ToList();
        var vm = candidates[0];

        using var scope = _Factory.Services.CreateScope();
        var runner = scope.ServiceProvider.GetRequiredService<Wilco.Api.Services.IJobRunner>();
        var inventory = scope.ServiceProvider.GetRequiredService<Wilco.Api.Services.IInventoryService>();
        var record = await inventory.GetDatacenterAsync(dc.Id, CancellationToken.None);
        var hold = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var user = new Wilco.Api.Auth.AppUser("r2-tester", "tester@example.com", ["Admin"], null, null);
        var job = await runner.StartAsync(ToolIds.NodeRemove, "Retrait de " + removed, record, user,
            [new Wilco.Api.Services.JobStep("Éteindre " + removed, _ => hold.Task)], 1);
        TestContext.Out.WriteLine($"running job {job.Id} tool={job.Tool} finished={job.IsFinished}");

        HttpResponseMessage r = null!;
        foreach (var c in candidates)
        {
            vm = c;
            r = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/{vm.Id}/migrate", new MigrateRequest { TargetNode = removed, Online = true }, ApiFactory.Json);
            var text = await r.Content.ReadAsStringAsync();
            TestContext.Out.WriteLine($"migrate {vm.Id} {vm.Node} -> {removed} during removal: {(int)r.StatusCode} {text[..Math.Min(500, text.Length)]}");
            if (r.IsSuccessStatusCode || text.Contains("Retrait", StringComparison.Ordinal) || text.Contains("en cours", StringComparison.Ordinal))
                break;
        }
        await Task.Delay(3000);
        TestContext.Out.WriteLine($"after: vm {vm.Id} on {state.Resources().FirstOrDefault(x => x.TryGetValue("vmid", out var id) && id is int i && i == vm.Id)?["node"]}");
        var bulk = await _Client.PostAsJsonAsync("/api/guests/bulk-migrate", new { targets = new[] { new { datacenterId = dc.Id, vmId = vm.Id, name = (await ApiFactory.TargetAsync(_Client, dc.Id, vm.Id)).Name } }, targetNode = removed }, ApiFactory.Json);
        var bulkText = await bulk.Content.ReadAsStringAsync();
        TestContext.Out.WriteLine($"bulk migrate (contrast): {(int)bulk.StatusCode} {bulkText[..Math.Min(300, bulkText.Length)]}");
        hold.TrySetResult(null);
        Assert.That(r.IsSuccessStatusCode, Is.False, $"migration de {vm.Id} vers {removed} acceptée pendant son retrait");
    }
}
