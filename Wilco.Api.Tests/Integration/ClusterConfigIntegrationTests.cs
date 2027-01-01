using Entities.Constants;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Cluster configuration from the datacenter page, end to end against the fake Proxmox: HA groups (PVE 8) and affinity
///     rules (PVE 9, "migrated" groups), scheduled backups, datacenter options (migration network present on the nodes,
///     rates); deletion with the name retyped, refusal without arming (production), audit on success and on failure.
/// </summary>
[TestFixture]
public sealed class ClusterConfigIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task HaGroup_WhenCreatedUpdatedAndDeleted_ShouldFollowOnProxmoxAndBeAudited()
    {
        var dc = await SetUpAsync();
        var start = await GetAsync<HaRulesDto>($"/api/datacenters/{dc.Id}/cluster-config/ha");
        var request = new HaRuleRequest
        {
            Name = "batch", Nodes = [new HaNodePriorityDto("pve-node-01", 3), new HaNodePriorityDto("pve-node-02", 1)], Strict = true, Failback = false
        };

        var created = await SendAsync<HaRulesDto>(HttpMethod.Post, $"/api/datacenters/{dc.Id}/cluster-config/ha", request);
        var updated = await SendAsync<HaRulesDto>(HttpMethod.Put, $"/api/datacenters/{dc.Id}/cluster-config/ha/batch",
            request with { Nodes = [new HaNodePriorityDto("pve-node-02", 5)], Strict = false });
        var refused = await _Client.DeleteAsync($"/api/datacenters/{dc.Id}/cluster-config/ha/batch?confirm=autre");
        var deleted = await SendAsync<HaRulesDto>(HttpMethod.Delete, $"/api/datacenters/{dc.Id}/cluster-config/ha/batch?confirm=batch", null);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.HaRule}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(start.UsesRules, Is.False, "PVE 8 : groupes");
            var batch = created.Placements.Single(p => p.Name == "batch");
            Assert.That(batch.Nodes.Select(n => (n.Node, n.Priority)), Is.EqualTo(new[] { ("pve-node-01", 3), ("pve-node-02", 1) }));
            Assert.That((batch.Restricted, batch.NoFailback), Is.EqualTo((true, true)));
            var changed = updated.Placements.Single(p => p.Name == "batch");
            Assert.That(changed.Nodes.Select(n => n.Node), Is.EqualTo(new[] { "pve-node-02" }));
            Assert.That(changed.Restricted, Is.False);
            Assert.That((int)refused.StatusCode, Is.EqualTo(400), "nom mal retapé : refusé");
            Assert.That(deleted.Placements.Select(p => p.Name), Is.EqualTo(new[] { "prod" }));
            Assert.That(audit.Items.Count(e => e.Success), Is.EqualTo(3), "création, modification, suppression");
        });
    }

    [Test]
    public async Task HaRule_WhenPve9_ShouldWriteNodeAffinityRuleAndFailbackOfItsVms()
    {
        var dc = await SetUpAsync(o => o with { HaRules = true });
        var state = await GetAsync<HaRulesDto>($"/api/datacenters/{dc.Id}/cluster-config/ha");
        Assert.That(state.Resources, Is.Not.Empty, "le faux Proxmox a des VM sous HA");
        var sid = state.Resources[0];

        var created = await SendAsync<HaRulesDto>(HttpMethod.Post, $"/api/datacenters/{dc.Id}/cluster-config/ha", new HaRuleRequest
        {
            Name = "lyon", Nodes = [new HaNodePriorityDto("pve-node-01", 2)], Failback = false, Resources = [sid]
        });

        var rule = created.Placements.Single(p => p.Name == "lyon");
        Assert.Multiple(() =>
        {
            Assert.That(state.UsesRules, Is.True, "groupes migrés : règles");
            Assert.That(rule.Kind, Is.EqualTo("node-affinity"));
            Assert.That(rule.Resources, Is.EqualTo(new[] { sid }));
            Assert.That(rule.NoFailback, Is.True, "failback=0 posé sur la VM de la règle");
            Assert.That(_Factory.FakePveState.HaResources().Single(r => (string?)r["sid"] == sid)["failback"], Is.EqualTo(0));
        });
    }

    [Test]
    public async Task HaRule_WhenItContradictsAnotherRule_ShouldBeRefusedNamingTheVmsNotTheirHaIds()
    {
        var dc = await SetUpAsync(o => o with { HaRules = true });
        var state = await GetAsync<HaRulesDto>($"/api/datacenters/{dc.Id}/cluster-config/ha");
        Assert.That(state.Resources, Has.Count.GreaterThanOrEqualTo(2), "le faux Proxmox a au moins deux VM sous HA");
        string[] pair = [state.Resources[0], state.Resources[1]];
        await SendAsync<HaRulesDto>(HttpMethod.Post, $"/api/datacenters/{dc.Id}/cluster-config/ha", new HaRuleRequest
        {
            Name = "ensemble", Kind = HaRuleKinds.Resource, Affinity = HaRuleKinds.Together, Resources = pair
        });

        using var message = new HttpRequestMessage(HttpMethod.Post, $"/api/datacenters/{dc.Id}/cluster-config/ha")
        {
            Content = JsonContent.Create(new HaRuleRequest { Name = "separer", Kind = HaRuleKinds.Resource, Affinity = HaRuleKinds.Apart, Resources = pair },
                options: ApiFactory.Json)
        };
        var response = await _Client.SendAsync(message);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<HaRulesDto>>(ApiFactory.Json);

        var vmId = pair[0].Split(':')[1];
        Assert.Multiple(() =>
        {
            Assert.That(body?.Success, Is.False, "règle contraire refusée");
            Assert.That(body?.Error?.Message, Does.Contain("ensemble").And.Contain($"({vmId})"));
            Assert.That(body?.Error?.Message, Does.Not.Contain(pair[0]), "le nom de la VM, pas son identifiant HA");
        });
    }

    [Test]
    public async Task UpdateHa_WhenTogetherIsTurnedIntoApart_ShouldBeRefusedAndLeaveTheRule()
    {
        var dc = await SetUpAsync(o => o with { HaRules = true });
        var state = await GetAsync<HaRulesDto>($"/api/datacenters/{dc.Id}/cluster-config/ha");
        string[] pair = [state.Resources[0], state.Resources[1]];
        var rule = new HaRuleRequest { Name = "ensemble", Kind = HaRuleKinds.Resource, Affinity = HaRuleKinds.Together, Resources = pair };
        await SendAsync<HaRulesDto>(HttpMethod.Post, $"/api/datacenters/{dc.Id}/cluster-config/ha", rule);

        var response = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/cluster-config/ha/ensemble", rule with { Affinity = HaRuleKinds.Apart }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<HaRulesDto>>(ApiFactory.Json);
        var after = await GetAsync<HaRulesDto>($"/api/datacenters/{dc.Id}/cluster-config/ha");

        Assert.Multiple(() =>
        {
            Assert.That((int)response.StatusCode, Is.EqualTo(400), "changement de sens refusé par l'API, pas seulement à l'écran");
            Assert.That(body?.Error?.Message, Does.Contain("ensemble"));
            Assert.That(after.Placements.Single(p => p.Name == "ensemble").Affinity, Is.EqualTo(HaRuleKinds.Together), "règle intacte dans Proxmox");
        });
    }

    [Test]
    public async Task BackupJob_WhenCreatedUpdatedAndDeleted_ShouldFollowOnProxmox()
    {
        var dc = await SetUpAsync();
        var jobs = await GetAsync<BackupJobsDto>($"/api/datacenters/{dc.Id}/cluster-config/backup-jobs");
        var storage = jobs.Storages[0];
        var request = new BackupJobRequest
        {
            Id = "nuit-test", Schedule = "mon..fri 21:30", Storage = storage, Selection = BackupSelection.VmIds, VmIds = [101, 102], KeepDaily = 7,
            NotesTemplate = "{{guestname}}"
        };

        var created = await SendAsync<BackupJobsDto>(HttpMethod.Post, $"/api/datacenters/{dc.Id}/cluster-config/backup-jobs", request);
        var invalid = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/cluster-config/backup-jobs", request with { Id = "autre", Schedule = "tous les soirs" },
            ApiFactory.Json);
        var updated = await SendAsync<BackupJobsDto>(HttpMethod.Put, $"/api/datacenters/{dc.Id}/cluster-config/backup-jobs/nuit-test",
            request with { Selection = BackupSelection.All, Excluded = [105], KeepDaily = null, Enabled = false });
        var deleted = await SendAsync<BackupJobsDto>(HttpMethod.Delete, $"/api/datacenters/{dc.Id}/cluster-config/backup-jobs/nuit-test?confirm=NUIT-TEST", null);

        var job = created.Jobs.Single(j => j.Id == "nuit-test");
        var changed = updated.Jobs.Single(j => j.Id == "nuit-test");
        Assert.Multiple(() =>
        {
            Assert.That((job.Schedule, job.Storage, job.Selection), Is.EqualTo(("mon..fri 21:30", storage, BackupSelection.VmIds)));
            Assert.That(job.VmIds, Is.EqualTo(new[] { 101, 102 }));
            Assert.That(job.KeepDaily, Is.EqualTo(7));
            Assert.That((int)invalid.StatusCode, Is.EqualTo(400), "horaire refusé avant Proxmox");
            Assert.That((changed.Selection, changed.Enabled, changed.KeepDaily), Is.EqualTo((BackupSelection.All, false, (int?)null)));
            Assert.That(changed.VmIds, Is.Empty, "vmid retiré (delete)");
            Assert.That(changed.Excluded, Is.EqualTo(new[] { 105 }));
            Assert.That(deleted.Jobs.Select(j => j.Id), Does.Not.Contain("nuit-test"), "nom retapé sans tenir compte de la casse");
        });
    }

    /// <summary>Two people on the same backup: the one whose page is older is refused, the change of the other one stays.</summary>
    [Test]
    public async Task BackupJob_WhenItChangedSinceItWasShown_ShouldRefuseTheOldPage()
    {
        var dc = await SetUpAsync();
        var url = $"/api/datacenters/{dc.Id}/cluster-config/backup-jobs";
        var storage = (await GetAsync<BackupJobsDto>(url)).Storages[0];
        var created = await SendAsync<BackupJobsDto>(HttpMethod.Post, url,
            new BackupJobRequest { Id = "deux-pages", Schedule = "21:30", Storage = storage, Selection = BackupSelection.VmIds, VmIds = [101], KeepDaily = 7 });
        var shown = BackupCoverageRules.WithGuests(created.Jobs.Single(j => j.Id == "deux-pages"), []);

        await SendAsync<BackupJobsDto>(HttpMethod.Put, $"{url}/deux-pages", shown with { VmIds = [101, 102] });
        var stale = await _Client.PutAsJsonAsync($"{url}/deux-pages", shown with { Schedule = "22:00" }, ApiFactory.Json);
        var after = (await GetAsync<BackupJobsDto>(url)).Jobs.Single(j => j.Id == "deux-pages");
        await SendAsync<BackupJobsDto>(HttpMethod.Put, $"{url}/deux-pages", BackupCoverageRules.WithGuests(after, []) with { Schedule = "22:00" });

        Assert.Multiple(() =>
        {
            Assert.That((int)stale.StatusCode, Is.EqualTo(409));
            Assert.That((after.VmIds, after.Schedule), Is.EqualTo((new[] { 101, 102 }, "21:30")));
        });
    }

    [Test]
    public async Task BackupJob_WhenFleecingFolderIsAsked_ShouldCreateTheDirStorageOnTheHostsBeforeTheJob()
    {
        var dc = await SetUpAsync();
        var url = $"/api/datacenters/{dc.Id}/cluster-config/backup-jobs";
        var storage = (await GetAsync<BackupJobsDto>(url)).Storages[0];
        var folder = new FleecingFolderRequest { Storage = "fleecing", Path = "/var/lib/vz/fleecing", Nodes = ["pve-node-01"] };
        var request = new BackupJobRequest
        {
            Id = "fleece", Schedule = "21:00", Storage = storage, Selection = BackupSelection.All, Node = "pve-node-01", FleecingStorage = "fleecing",
            NewFleecingFolder = folder
        };

        var created = await SendAsync<BackupJobsDto>(HttpMethod.Post, url, request);
        var taken = await _Client.PostAsJsonAsync(url, request with { Id = "fleece2", NewFleecingFolder = folder with { Path = "/srv/fleecing" } }, ApiFactory.Json);
        var uncovered = await _Client.PostAsJsonAsync(url, request with { Id = "fleece3", Node = null, NewFleecingFolder = folder with { Storage = "fleecing9" },
            FleecingStorage = "fleecing9" }, ApiFactory.Json);
        var notEverywhere = await _Client.PostAsJsonAsync(url, request with { Id = "fleece4", Node = null, NewFleecingFolder = null, FleecingStorage = "zfs-fast" },
            ApiFactory.Json);
        var onItsNode = await SendAsync<BackupJobsDto>(HttpMethod.Post, url, request with { Id = "fleece5", NewFleecingFolder = null, FleecingStorage = "zfs-fast" });
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.StorageAdd}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(created.Jobs.Single(j => j.Id == "fleece").FleecingStorage, Is.EqualTo("fleecing"));
            var config = _Factory.FakePveState.StorageConfigText("fleecing");
            Assert.That(config, Does.Contain("\"type\":\"dir\"").And.Contain("\"path\":\"/var/lib/vz/fleecing\"").And.Contain("\"nodes\":\"pve-node-01\"")
                .And.Contain("\"content\":\"images\""));
            Assert.That(created.FleecingStorages.Single(s => s.Storage == "fleecing").Nodes, Is.EqualTo(new[] { "pve-node-01" }), "relu avec ses nœuds");
            Assert.That((int)taken.StatusCode, Is.EqualTo(400), "nom de stockage déjà pris");
            Assert.That((int)uncovered.StatusCode, Is.EqualTo(400), "dossier absent d'un hôte de la sauvegarde");
            Assert.That((int)notEverywhere.StatusCode, Is.EqualTo(400), "stockage d'un seul nœud pour toutes les VM");
            Assert.That(onItsNode.Jobs.Single(j => j.Id == "fleece5").FleecingStorage, Is.EqualTo("zfs-fast"), "sauvegarde limitée à ce nœud");
            Assert.That(audit.Items.Count(e => e.Success), Is.EqualTo(1), "stockage créé une fois, audité");
            Assert.That(onItsNode.Jobs.Select(j => j.Id), Does.Not.Contain("fleece3").And.Not.Contain("fleece4"), "rien d'écrit avant le refus");
            Assert.That(onItsNode.FleecingStorages.Select(s => s.Storage), Does.Not.Contain("fleecing9"), "stockage non créé après un refus");
        });
    }

    [Test]
    public async Task BackupJob_WhenProxmoxRefusesItAfterTheFleecingStorage_ShouldRemoveItThenReuseAnIdenticalOne()
    {
        var dc = await SetUpAsync();
        var url = $"/api/datacenters/{dc.Id}/cluster-config/backup-jobs";
        Assert.That((await GetAsync<BackupJobsDto>(url)).Storages, Does.Contain("nfs-backup"));
        var folder = new FleecingFolderRequest { Storage = "fleecing", Path = "/var/lib/vz/fleecing", Nodes = ["pve-node-01"] };
        var request = new BackupJobRequest
        {
            Id = "fleece", Schedule = "21:00", Storage = "nfs-backup", Selection = BackupSelection.All, Node = "pve-node-01", FleecingStorage = "fleecing",
            NewFleecingFolder = folder
        };
        // Backup storage removed on the Proxmox side after wilco's read: Proxmox refuses the backup.
        _Factory.FakePveState.DeleteStorage("nfs-backup");

        var refused = await _Client.PostAsJsonAsync(url, request, ApiFactory.Json);
        var afterRefusal = await GetAsync<BackupJobsDto>(url);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.StorageAdd}&datacenterId={dc.Id}");
        // Identical storage already there (missed removal): taken over, not refused like a taken name.
        _Factory.FakePveState.AddStorage(new Dictionary<string, string>
        {
            ["storage"] = "fleecing", ["type"] = "dir", ["path"] = "/var/lib/vz/fleecing", ["content"] = "images", ["nodes"] = "pve-node-01"
        });
        var reused = await SendAsync<BackupJobsDto>(HttpMethod.Post, url, request with { Storage = "pbs" });
        var other = await _Client.PostAsJsonAsync(url, request with { Id = "fleece2", Storage = "pbs", NewFleecingFolder = folder with { Path = "/srv/fleecing" } },
            ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(refused.IsSuccessStatusCode, Is.False);
            Assert.That(afterRefusal.FleecingStorages.Select(s => s.Storage), Does.Not.Contain("fleecing"), "stockage créé puis retiré");
            Assert.That(audit.Items.Count(e => e.Success), Is.EqualTo(2), "création puis retrait, audités");
            Assert.That(reused.Jobs.Single(j => j.Id == "fleece").FleecingStorage, Is.EqualTo("fleecing"));
            Assert.That((int)other.StatusCode, Is.EqualTo(400), "même nom, autre dossier : pris");
        });
    }

    [Test]
    public async Task BackupJob_WhenListsAreNullInJson_ShouldBeRefusedNotCrash()
    {
        var dc = await SetUpAsync();
        var url = $"/api/datacenters/{dc.Id}/cluster-config/backup-jobs";
        var storage = (await GetAsync<BackupJobsDto>(url)).Storages[0];

        async Task<int> PostAsync(string json)
        {
            using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            return (int)(await _Client.PostAsync(url, content)).StatusCode;
        }

        var nodes = await PostAsync($$$"""{"id":"a1","schedule":"21:00","storage":"{{{storage}}}","fleecingStorage":"fleecing","newFleecingFolder":{"storage":"fleecing","path":"/var/lib/vz/f","nodes":null}}""");
        var vmIds = await PostAsync($$"""{"id":"a2","schedule":"21:00","storage":"{{storage}}","selection":1,"vmIds":null}""");
        var excluded = await PostAsync($$"""{"id":"a3","schedule":"21:00","storage":"{{storage}}","excluded":null}""");

        Assert.That((nodes, vmIds, excluded), Is.EqualTo((400, 400, 400)));
    }

    [Test]
    public async Task Folders_WhenNodeKeyIsTried_ShouldListFoldersFreeSpaceAndTheFolderToCreate()
    {
        var dc = await SetUpAsync(simulatedShell: true);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).IsSuccessStatusCode, Is.True);
        foreach (var node in new[] { "pve-node-01", "pve-node-03" })
            Assert.That((await SendAsync<NodeSshTestDto>(HttpMethod.Post, $"/api/node-ssh/test/{dc.Id}/{node}", new { })).Success, Is.True, node);
        var url = $"/api/datacenters/{dc.Id}/cluster-config/backup-jobs/folders";

        var vz = await GetAsync<HostFoldersDto>($"{url}?node=pve-node-01&path=/var/lib/vz");
        var missing = await GetAsync<HostFoldersDto>($"{url}?node=pve-node-03&path=/var/lib/vz/fleecing");
        var notJoined = await GetAsync<HostFoldersDto>($"{url}?node=pve-node-02&path=/var/lib/vz");
        var refused = await _Client.GetAsync($"{url}?node=pve-node-01&path=/var/../etc");

        Assert.Multiple(() =>
        {
            Assert.That(vz.Error, Is.Null);
            Assert.That((vz.Exists, vz.Disk), Is.EqualTo((true, HostDisk.Nvme)));
            Assert.That(vz.Folders.Select(f => f.Name), Is.EqualTo(new[] { "dump", "images", "template" }));
            Assert.That(vz.LowSpace, Is.False);
            Assert.That(missing.Exists, Is.False, "à créer : place du parent existant");
            Assert.That(missing.FreeBytes, Is.EqualTo(96L << 30));
            Assert.That(missing.LowSpace, Is.True, "96 Go sous les 100 Go conseillés");
            Assert.That(notJoined.Error, Is.Not.Null, "clé jamais essayée sur ce nœud : rien n'est lu");
            Assert.That((int)refused.StatusCode, Is.EqualTo(400));
        });
    }

    [Test]
    public async Task UpdateBackupJob_WhenItsStorageIsNoLongerListed_ShouldStillSaveButRefuseAnotherUnlistedOne()
    {
        var dc = await SetUpAsync();
        // Backup to a storage that is no longer (or not) offered for backups (content changed, storage disabled…).
        _Factory.FakePveState.SetBackupJob(null, new Dictionary<string, string>
        {
            ["id"] = "ancienne", ["schedule"] = "21:00", ["storage"] = "local-lvm", ["all"] = "1", ["mode"] = "snapshot", ["compress"] = "zstd"
        });
        var request = new BackupJobRequest { Id = "ancienne", Schedule = "21:00", Storage = "local-lvm", Selection = BackupSelection.All, Enabled = false };

        var disabled = await SendAsync<BackupJobsDto>(HttpMethod.Put, $"/api/datacenters/{dc.Id}/cluster-config/backup-jobs/ancienne", request);
        var other = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/cluster-config/backup-jobs/ancienne", request with { Storage = "ceph-vm" },
            ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(disabled.Jobs.Single(j => j.Id == "ancienne").Enabled, Is.False, "stockage inchangé : la sauvegarde se désactive");
            Assert.That((int)other.StatusCode, Is.EqualTo(400), "un autre stockage hors liste reste refusé");
        });
    }

    [Test]
    public async Task Options_WhenNetworkOnEveryNode_ShouldSaveMigrationAndLimits()
    {
        var dc = await SetUpAsync();
        var before = await GetAsync<ClusterOptionsDto>($"/api/datacenters/{dc.Id}/cluster-config/options");
        var network = before.Networks.First(n => n.Contains(".199.", StringComparison.Ordinal));

        var saved = await SendAsync<ClusterOptionsDto>(HttpMethod.Put, $"/api/datacenters/{dc.Id}/cluster-config/options",
            Migration(new ClusterOptionsValues { MigrationType = "insecure", MigrationNetwork = network }));
        var missing = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/cluster-config/options",
            Migration(new ClusterOptionsValues { MigrationNetwork = "192.168.250.0/24" }), ApiFactory.Json);
        var missingBody = await missing.Content.ReadFromJsonAsync<ApiResponse<ClusterOptionsDto>>(ApiFactory.Json);
        var cleared = await SendAsync<ClusterOptionsDto>(HttpMethod.Put, $"/api/datacenters/{dc.Id}/cluster-config/options", Migration(new ClusterOptionsValues()));

        Assert.Multiple(() =>
        {
            Assert.That(before.Values.MigrationType, Is.Null, "rien de réglé au départ");
            Assert.That((saved.Values.MigrationType, saved.Values.MigrationNetwork), Is.EqualTo(("insecure", network)));
            Assert.That((int)missing.StatusCode, Is.EqualTo(400));
            Assert.That(missingBody?.Error?.Message, Does.Contain("192.168.250.0/24").And.Contain("pve-node-01"), "nœuds sans ce réseau nommés");
            Assert.That((cleared.Values.MigrationType, cleared.Values.MigrationNetwork), Is.EqualTo(((string?)null, (string?)null)));
        });

        static ClusterOptionsRequest Migration(ClusterOptionsValues values) => new() { Group = ClusterOptionsGroup.Migration, Values = values };
    }

    [Test]
    public async Task Options_WhenGroupSaved_ShouldSendOnlyChangedKeysDeleteDefaultsAndAuditTheDiff()
    {
        var dc = await SetUpAsync();
        var url = $"/api/datacenters/{dc.Id}/cluster-config/options";
        var read = (await GetAsync<ClusterOptionsDto>(url)).Values;

        var tags = await SendAsync<ClusterOptionsDto>(HttpMethod.Put, url, new ClusterOptionsRequest
        {
            Group = ClusterOptionsGroup.Tags,
            // A field of another group changed in the request: ignored (only the group's keys are sent).
            Values = read with { TagShape = "dense", RegisteredTags = ["prod", "sql"], UserTagAllow = "existing", Keyboard = "de" }
        });
        var misc = await SendAsync<ClusterOptionsDto>(HttpMethod.Put, url, new ClusterOptionsRequest
        {
            Group = ClusterOptionsGroup.Misc, Values = tags.Values with { MacPrefix = "02:00:00", MaxWorkers = 8, EmailFrom = "proxmox@lyon.example.com" }
        });
        var reset = await SendAsync<ClusterOptionsDto>(HttpMethod.Put, url, new ClusterOptionsRequest { Group = ClusterOptionsGroup.Misc, Values = misc.Values with { MaxWorkers = null } });
        var refused = await _Client.PutAsJsonAsync(url, new ClusterOptionsRequest { Group = ClusterOptionsGroup.Misc, Values = reset.Values with { MacPrefix = "BD:24:11" } },
            ApiFactory.Json);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.ClusterOptions}&datacenterId={dc.Id}");
        var support = await _Hosts.GetAsync(UserRoles.Support);
        using var supportClient = support.CreateClient();
        var forbidden = await supportClient.PutAsJsonAsync(url, new ClusterOptionsRequest { Group = ClusterOptionsGroup.Console, Values = new() }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That((tags.Values.TagShape, tags.Values.UserTagAllow), Is.EqualTo(("dense", "existing")), "relues après l'écriture");
            Assert.That(tags.Values.RegisteredTags, Is.EqualTo(new[] { "prod", "sql" }));
            Assert.That(_Factory.FakePveState.ClusterOption("keyboard"), Is.EqualTo("fr"), "clavier (autre groupe) non écrit");
            Assert.That((misc.Values.MacPrefix, misc.Values.MaxWorkers, misc.Values.EmailFrom), Is.EqualTo(("02:00:00", (int?)8, "proxmox@lyon.example.com")));
            Assert.That(_Factory.FakePveState.ClusterOption("max_workers"), Is.Null, "« Remettre le défaut » : clé retirée (delete)");
            Assert.That(reset.Values.MacPrefix, Is.EqualTo("02:00:00"), "le reste du groupe gardé");
            Assert.That((int)refused.StatusCode, Is.EqualTo(400), "préfixe MAC impair refusé par l'API");
            Assert.That(audit.Items, Has.Count.EqualTo(3));
            Assert.That(audit.Items.Select(i => i.Details), Has.Some.Contains("mac_prefix : — → 02:00:00").And.Some.Contains("max_workers : 8 → —")
                .And.Some.Contains("tag-style : — → shape=dense"));
            Assert.That(audit.Items.Single(i => i.Details!.Contains("tag-style", StringComparison.Ordinal)).Details, Does.Not.Contain("keyboard"));
            Assert.That(forbidden.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.Forbidden), "Support : lecture seule");
        });
    }

    [Test]
    public async Task BackupJob_WhenDisabledThenDeleted_ShouldWarnInHealthAndAuditBeforeAfterAndContent()
    {
        var dc = await SetUpAsync();
        var storage = (await GetAsync<BackupJobsDto>($"/api/datacenters/{dc.Id}/cluster-config/backup-jobs")).Storages[0];
        var request = new BackupJobRequest { Id = "hebdo", Schedule = "sat 03:00", Storage = storage, Selection = BackupSelection.All };

        await SendAsync<BackupJobsDto>(HttpMethod.Post, $"/api/datacenters/{dc.Id}/cluster-config/backup-jobs", request);
        await SendAsync<BackupJobsDto>(HttpMethod.Put, $"/api/datacenters/{dc.Id}/cluster-config/backup-jobs/hebdo",
            request with { Schedule = "sun 03:00", Enabled = false });
        var health = await GetAsync<HealthReportDto>("/api/health?refresh=true");
        await SendAsync<BackupJobsDto>(HttpMethod.Delete, $"/api/datacenters/{dc.Id}/cluster-config/backup-jobs/hebdo?confirm=hebdo", null);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.BackupJob}&datacenterId={dc.Id}");

        var disabled = health.Findings.SingleOrDefault(f => f.Check == "backup-job-disabled");
        Assert.Multiple(() =>
        {
            Assert.That(disabled?.Severity, Is.EqualTo(HealthSeverity.Warning), "sauvegarde programmée désactivée : avertissement");
            Assert.That(disabled?.Items.Select(i => i.Label), Is.EqualTo(new[] { "hebdo" }));
            Assert.That(audit.Items.Select(e => e.Details), Has.Some.Matches<string?>(d => d is not null && d.Contains("schedule : sat 03:00 → sun 03:00", StringComparison.Ordinal)
                                                     && d.Contains("enabled : 1 → 0", StringComparison.Ordinal)),
                "modification : avant et après");
            Assert.That(audit.Items.Select(e => e.Details), Has.Some.Matches<string?>(d => d is not null && d.StartsWith("Supprimé", StringComparison.Ordinal)
                                                     && d.Contains("schedule=sun 03:00", StringComparison.Ordinal)), "suppression : contenu décrit");
        });
    }

    [Test]
    public async Task BackupJob_WhenReenabled_ShouldClearItsHealthPointWithoutWaitingForTheNextCheck()
    {
        var dc = await SetUpAsync();
        var storage = (await GetAsync<BackupJobsDto>($"/api/datacenters/{dc.Id}/cluster-config/backup-jobs")).Storages[0];
        var request = new BackupJobRequest { Id = "hebdo", Schedule = "sat 03:00", Storage = storage, Selection = BackupSelection.All, Enabled = false };
        await SendAsync<BackupJobsDto>(HttpMethod.Post, $"/api/datacenters/{dc.Id}/cluster-config/backup-jobs", request);
        var before = await GetAsync<HealthReportDto>("/api/health?refresh=true");

        // "Backups tab: re-enable it" (Health help): Health follows in the background, without a manual rerun.
        await SendAsync<BackupJobsDto>(HttpMethod.Put, $"/api/datacenters/{dc.Id}/cluster-config/backup-jobs/hebdo", request with { Enabled = true });
        var after = before;
        for (var i = 0; i < 50 && after.Findings.Any(f => f.Check == "backup-job-disabled"); i++)
        {
            await Task.Delay(200);
            after = await GetAsync<HealthReportDto>("/api/health");
        }

        Assert.Multiple(() =>
        {
            Assert.That(before.Findings.Select(f => f.Check), Does.Contain("backup-job-disabled"));
            Assert.That(after.Findings.Select(f => f.Check), Does.Not.Contain("backup-job-disabled"), "réactivée : le point disparaît aussitôt");
        });
    }

    [Test]
    public async Task Options_WhenTheGroupChangedSinceTheWindowWasOpened_ShouldRefuseInsteadOfOverwriting()
    {
        var dc = await SetUpAsync();
        var url = $"/api/datacenters/{dc.Id}/cluster-config/options";
        // Two tabs open on the same values; the first saves, the second saves another field of the same group.
        var seen = (await GetAsync<ClusterOptionsDto>(url)).Values;
        var first = await SendAsync<ClusterOptionsDto>(HttpMethod.Put, url,
            new ClusterOptionsRequest { Group = ClusterOptionsGroup.Misc, Values = seen with { MaxWorkers = 8 }, Seen = seen });

        var stale = await _Client.PutAsJsonAsync(url,
            new ClusterOptionsRequest { Group = ClusterOptionsGroup.Misc, Values = seen with { EmailFrom = "proxmox@lyon.example.com" }, Seen = seen }, ApiFactory.Json);
        var otherGroup = await SendAsync<ClusterOptionsDto>(HttpMethod.Put, url,
            new ClusterOptionsRequest { Group = ClusterOptionsGroup.Tags, Values = seen with { TagShape = "dense" }, Seen = seen });
        var reopened = await SendAsync<ClusterOptionsDto>(HttpMethod.Put, url,
            new ClusterOptionsRequest { Group = ClusterOptionsGroup.Misc, Values = first.Values with { EmailFrom = "proxmox@lyon.example.com" }, Seen = first.Values });

        Assert.Multiple(() =>
        {
            Assert.That((int)stale.StatusCode, Is.EqualTo(409), "fenêtre périmée : refus, sinon max_workers reviendrait au défaut");
            Assert.That(_Factory.FakePveState.ClusterOption("max_workers"), Is.EqualTo("8"), "le changement du premier onglet reste");
            Assert.That(otherGroup.Values.TagShape, Is.EqualTo("dense"), "un autre groupe, pas touché ailleurs, s'enregistre");
            Assert.That((reopened.Values.MaxWorkers, reopened.Values.EmailFrom), Is.EqualTo(((int?)8, "proxmox@lyon.example.com")), "fenêtre rouverte : accepté");
        });
    }

    [Test]
    public async Task Options_WhenCrsHasAutoRebalanceKeys_ShouldKeepThemWhenTheHaCardIsSaved()
    {
        var dc = await SetUpAsync();
        var url = $"/api/datacenters/{dc.Id}/cluster-config/options";
        const string others = "ha-auto-rebalance=1,ha-auto-rebalance-hold-duration=5,ha-auto-rebalance-margin=10,ha-auto-rebalance-method=bruteforce,ha-auto-rebalance-threshold=30";
        _Factory.FakePveState.SetClusterOptions(new Dictionary<string, string> { ["crs"] = $"ha=dynamic,{others}" });
        var seen = (await GetAsync<ClusterOptionsDto>(url)).Values;

        var onStart = await SendAsync<ClusterOptionsDto>(HttpMethod.Put, url,
            new ClusterOptionsRequest { Group = ClusterOptionsGroup.Ha, Values = seen with { CrsRebalanceOnStart = true }, Seen = seen });
        var afterStart = _Factory.FakePveState.ClusterOption("crs");
        // Client that does not send back the keys it does not know: the server keeps those of Proxmox.
        var blind = await SendAsync<ClusterOptionsDto>(HttpMethod.Put, url,
            new ClusterOptionsRequest { Group = ClusterOptionsGroup.Ha, Values = onStart.Values with { CrsHa = "static", CrsOther = null }, Seen = onStart.Values });

        Assert.Multiple(() =>
        {
            Assert.That(afterStart, Is.EqualTo($"ha=dynamic,ha-rebalance-on-start=1,{others}"));
            Assert.That(_Factory.FakePveState.ClusterOption("crs"), Is.EqualTo($"ha=static,ha-rebalance-on-start=1,{others}"));
            Assert.That(blind.Values.CrsHa, Is.EqualTo("static"));
        });
    }

    [Test]
    public async Task Options_WhenProductionNotArmed_ShouldBeRefusedAndAuditedAsFailure()
    {
        var dc = await SetUpAsync(protection: DatacenterProtection.Production);

        var response = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/cluster-config/options",
            new ClusterOptionsRequest { Group = ClusterOptionsGroup.Bandwidth, Values = new ClusterOptionsValues { BwDefault = 51_200 } }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<ClusterOptionsDto>>(ApiFactory.Json);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.ClusterOptions}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(body?.Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(audit.Items.Single().Success, Is.False);
        });
    }

    [Test]
    public async Task Fix_WhenHaPlacementIsBasic_ShouldSetStaticArmedAuditedAndDropThePoint()
    {
        var dc = await SetUpAsync(protection: DatacenterProtection.Production);
        _Factory.FakePveState.SetClusterOptions(new Dictionary<string, string> { ["crs"] = "ha=basic,ha-auto-rebalance=1" });
        var url = $"/api/health/fix/{HealthCheckIds.HaCrsBasic}?target={dc.Id}";
        async Task<bool> PointAsync() =>
            (await GetAsync<HealthReportDto>("/api/health?refresh=true")).Sections.Single(s => s.Id == dc.Id).Findings.Any(f => f.Check == HealthCheckIds.HaCrsBasic);
        var shown = await PointAsync();

        var refused = await _Client.PostAsJsonAsync(url, new { }, ApiFactory.Json);
        var untouched = _Factory.FakePveState.ClusterOption("crs");
        await _Client.ArmAsync(dc.Id);
        var applied = await _Client.PostAsJsonAsync(url, new { }, ApiFactory.Json);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.ClusterOptions}&datacenterId={dc.Id}");

        Assert.Multiple(async () =>
        {
            Assert.That(shown, Is.True, "point montré : HA en basic, 3 nœuds");
            Assert.That(refused.IsSuccessStatusCode, Is.False, "production non armée : refusé");
            Assert.That(untouched, Is.EqualTo("ha=basic,ha-auto-rebalance=1"), "rien écrit sans armement");
            Assert.That(applied.IsSuccessStatusCode, Is.True);
            Assert.That(_Factory.FakePveState.ClusterOption("crs"), Is.EqualTo("ha=static,ha-auto-rebalance=1"), "autres sous-clés gardées");
            Assert.That(audit.Items.Any(e => e.Success), Is.True, "options du cluster : succès audité");
            Assert.That(await PointAsync(), Is.False, "point disparu à la vérification suivante");
        });
    }

    private async Task<DatacenterDto> SetUpAsync(Func<FakePveOptions, FakePveOptions>? pve = null, DatacenterProtection protection = DatacenterProtection.Test,
        bool simulatedShell = false)
    {
        _Factory = await _Hosts.GetAsync(settings: simulatedShell ? new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" } : null);
        await _Factory.InitializeFakePveAsync(pve);
        _Client = _Factory.CreateClient();
        return await ApiFactory.CreateDatacenterAsync(_Client, protection);
    }

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object? payload)
    {
        using var message = new HttpRequestMessage(method, url) { Content = payload is null ? null : JsonContent.Create(payload, options: ApiFactory.Json) };
        var response = await _Client.SendAsync(message);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        return body!.Data!;
    }
}
