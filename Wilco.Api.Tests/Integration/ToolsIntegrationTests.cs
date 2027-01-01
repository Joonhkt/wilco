using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Integration;

/// <summary>Tools (scripts), reports, health and PBS, end to end against the fake Proxmox VE and PBS.</summary>
[TestFixture]
public sealed class ToolsIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [SetUp]
    public async Task SetUp()
    {
        // A new fake cluster per test: the tools modify the state.
        _Factory = await _Hosts.GetAsync();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Onboot_PreviewThenApply_ShouldAlignOnbootOnState()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var preview = await PreviewAsync(dc.Id, ToolIds.Onboot);
        Assert.That(preview.Items.Select(i => i.VmId), Is.SupersetOf(new[] { 105, 111 }));

        var job = await ApplyAsync(dc.Id, ToolIds.Onboot, new ToolApplyRequest { Items = [new ToolTarget { VmId = 105 }, new ToolTarget { VmId = 111 }] });
        Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", job.Steps.Select(s => s.Message)));

        var after = await PreviewAsync(dc.Id, ToolIds.Onboot);
        Assert.That(after.Items.Select(i => i.VmId), Has.None.EqualTo(105).And.None.EqualTo(111));
    }

    [Test]
    public async Task Apply_WhenProductionNotArmed_ShouldRefuseTheWholeJob()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/tools/{ToolIds.Onboot}/apply",
            new ToolApplyRequest { Items = [new ToolTarget { VmId = 105 }] });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);

        Assert.That(body!.Error!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
    }

    [Test]
    public async Task Evacuate_ThenReturn_ShouldEmptyNodeAndBringGuestsBack()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var plan = await PreviewAsync(dc.Id, ToolIds.Evacuate, "pve-node-03", option: true);
        var movable = plan.Items.Where(i => i.Applicable).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(movable, Is.Not.Empty);
            Assert.That(movable.All(i => i.Argument is not null and not "pve-node-03"), Is.True);
            Assert.That(plan.Items.Single(i => i.VmId == 114).Applicable, Is.False, "hostpci0 : la VM ne peut pas migrer");
        });

        var job = await ApplyAsync(dc.Id, ToolIds.Evacuate, new ToolApplyRequest
        {
            Choice = "pve-node-03", Parallelism = 3, Items = movable.Select(i => new ToolTarget { VmId = i.VmId }).ToList()
        });
        Assert.That(job.Failed, Is.Zero, string.Join(" ; ", job.Steps.Where(s => s.State == JobState.Error).Select(s => s.Message)));

        var dashboard = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={dc.Id}", ApiFactory.Json))!.Data!;
        Assert.That(dashboard.Guests.Where(g => g.Node == "pve-node-03").Select(g => g.VmId), Is.EquivalentTo(new[] { 114 }));

        var back = await PreviewAsync(dc.Id, ToolIds.ReturnGuests, "pve-node-03");
        Assert.That(back.Items.Select(i => i.VmId), Is.EquivalentTo(movable.Select(i => i.VmId)));

        var returned = await ApplyAsync(dc.Id, ToolIds.ReturnGuests, new ToolApplyRequest
        {
            Choice = "pve-node-03", Parallelism = 3, Items = back.Items.Select(i => new ToolTarget { VmId = i.VmId }).ToList()
        });
        Assert.That(returned.Failed, Is.Zero);
        Assert.That((await PreviewAsync(dc.Id, ToolIds.ReturnGuests, "pve-node-03")).Items, Is.Empty);
    }

    [Test]
    public async Task Return_WhenTheVmIdNowCarriesAnotherVmOrTheVmWasDeleted_ShouldNeverOfferItAndForgetTheReturn()
    {
        // "Bring back" migrated another person's VM, which had reused the number of a VM evacuated then deleted.
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var plan = await PreviewAsync(dc.Id, ToolIds.Evacuate, "pve-node-03", option: true);
        var movable = plan.Items.Where(i => i.Applicable).ToList();
        var deleted = movable.First(i => i.Status != "running");
        var reused = movable.First(i => i.VmId != deleted.VmId);
        var job = await ApplyAsync(dc.Id, ToolIds.Evacuate, new ToolApplyRequest
        {
            Choice = "pve-node-03", Parallelism = 3, Items = movable.Select(i => new ToolTarget { VmId = i.VmId }).ToList()
        });
        Assert.That(job.Failed, Is.Zero, string.Join(" ; ", job.Steps.Where(s => s.State == JobState.Error).Select(s => s.Message)));

        var offered = await PreviewAsync(dc.Id, ToolIds.ReturnGuests, "pve-node-03");
        var contexts = _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        await using (var db = await contexts.CreateDbContextAsync())
        {
            var row = await db.Evacuations.SingleAsync(e => e.DatacenterId == dc.Id && e.VmId == reused.VmId && e.ReturnedAt == null);
            Assert.That(row.VmName, Is.EqualTo(reused.Name), "nom noté à l'évacuation");
            // After the preview, the number carries another VM: another name, another creation.
            row.VmName = "vm-test-6";
            row.VmCreatedAt = DateTimeOffset.UnixEpoch;
            await db.SaveChangesAsync();
        }

        await _Factory.Services.GetRequiredService<IGuestOperationsService>()
            .DestroyAsync(dc.Id, deleted.VmId, new AppUser("u1", "u1@example.org", [], null, null), CancellationToken.None);
        // "Bring back" reads the preview again at launch: the VM with the reused number is no longer in it (the return step also checks it again before
        // migrating).
        var returned = await ApplyAsync(dc.Id, ToolIds.ReturnGuests, new ToolApplyRequest
        {
            Choice = "pve-node-03", Parallelism = 3, Items = offered.Items.Where(i => i.VmId != deleted.VmId).Select(i => new ToolTarget { VmId = i.VmId }).ToList()
        });
        var dashboard = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={dc.Id}", ApiFactory.Json))!.Data!;
        var back = await PreviewAsync(dc.Id, ToolIds.ReturnGuests, "pve-node-03");

        await using var check = await contexts.CreateDbContextAsync();
        var forgotten = await check.Evacuations.Where(e => e.DatacenterId == dc.Id && (e.VmId == reused.VmId || e.VmId == deleted.VmId))
            .Select(e => new { e.VmId, e.ReturnedAt }).ToListAsync();
        Assert.Multiple(() =>
        {
            Assert.That(offered.Items.Select(i => i.VmId), Does.Contain(reused.VmId).And.Contain(deleted.VmId));
            Assert.That(returned.Steps.Select(st => st.Label), Has.None.Contains($"({reused.VmId})"), "relu au lancement : jamais une étape pour elle");
            Assert.That(returned.Failed, Is.Zero);
            Assert.That(dashboard.Guests.Single(g => g.VmId == reused.VmId).Node, Is.Not.EqualTo("pve-node-03"), "jamais migrée");
            Assert.That(back.Items, Is.Empty, "plus rien à ramener");
            Assert.That(forgotten.Select(f => (f.VmId, f.ReturnedAt is not null)), Is.EquivalentTo(new[] { (reused.VmId, true), (deleted.VmId, true) }),
                "retours oubliés (n° repris, VM supprimée)");
        });
    }

    [Test]
    public async Task Rebalance_WhenAnEvacuationRunsOnTheCluster_ShouldBeRefusedWithTheRunningGestureNamed()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        // Evacuation with HA maintenance: it waits for "Done", so it stays running for the duration of the test.
        var plan = await PreviewAsync(dc.Id, ToolIds.Evacuate, "pve-node-03", option: true, haMaintenance: true);
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/tools/{ToolIds.Evacuate}/apply", new ToolApplyRequest
        {
            Choice = "pve-node-03", HaMaintenance = true, Items = plan.Items.Where(i => i.Applicable).Select(i => new ToolTarget { VmId = i.VmId }).ToList()
        });
        var evacuation = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!;
        await WaitJobAsync(evacuation.Id, j => j.Steps.Any(s => s.State == JobState.Waiting));

        var rebalance = await PreviewAsync(dc.Id, ToolIds.Rebalance);
        var refused = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/tools/{ToolIds.Rebalance}/apply",
            new ToolApplyRequest { Items = [new ToolTarget { VmId = 101, Argument = "pve-node-02" }] });
        var body = await refused.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var maintenance = (await _Client.GetFromJsonAsync<ApiResponse<MaintenancePreviewDto>>($"/api/datacenters/{dc.Id}/maintenance/pve-node-01/preview",
            ApiFactory.Json))!.Data!;
        // Bulk migration from the Inventory: counted as a mass action, refused too.
        var migration = await _Client.PostAsJsonAsync("/api/guests/bulk-migrate",
            new BulkMigrateRequest { TargetNode = "pve-node-01", Targets = [await ApiFactory.TargetAsync(_Client, dc.Id, 101)] });
        var migrationBody = await migration.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        // Restart through migration: mass action, refused too.
        var qemu = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/tools/{ToolIds.QemuRefresh}/apply",
            new ToolApplyRequest { Items = [new ToolTarget { VmId = 101, Argument = "pve-node-02" }] });

        Assert.Multiple(() =>
        {
            Assert.That(migration.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "migration groupée pendant l'évacuation");
            Assert.That(qemu.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "relancer par migration pendant l'évacuation");
            Assert.That(migrationBody!.Error!.Message, Does.Contain(evacuation.Title));
            Assert.That(rebalance.Blocked, Does.Contain($"« {evacuation.Title} » en cours sur ce cluster : un geste de masse à la fois"));
            Assert.That(rebalance.BlockedJobId, Is.EqualTo(evacuation.Id), "lien vers le job en cours");
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "un appel direct est refusé aussi");
            Assert.That(body!.Error!.Message, Does.Contain(evacuation.Title));
            Assert.That(maintenance.Blocked, Does.Contain(evacuation.Title), "la maintenance d'un autre nœud est refusée pendant l'évacuation");
        });
    }

    [Test]
    public async Task Preview_WhenNoChoiceYet_ShouldGiveAHintForEveryChoice()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var evacuate = await PreviewAsync(dc.Id, ToolIds.Evacuate);
        var returning = await PreviewAsync(dc.Id, ToolIds.ReturnGuests);
        var disks = await PreviewAsync(dc.Id, ToolIds.DiskMove);

        Assert.Multiple(() =>
        {
            Assert.That(evacuate.Choices, Is.Not.Empty);
            Assert.That(evacuate.ChoiceHints.Keys, Is.EquivalentTo(evacuate.Choices));
            Assert.That(evacuate.ChoiceHints.Values, Has.All.Contain("VM en marche sur").And.Contain("RAM"));
            Assert.That(returning.ChoiceHints.Keys, Is.EquivalentTo(returning.Choices));
            Assert.That(returning.ChoiceHints.Values.All(h => h.StartsWith("rien à récupérer", StringComparison.Ordinal)), Is.True, "rien n'a encore été évacué");
            Assert.That(disks.ChoiceHints.Keys, Is.EquivalentTo(disks.Choices));
            Assert.That(disks.ChoiceHints.Values, Has.All.StartWith("Disques : "));
        });
    }

    [Test]
    public async Task Evacuate_WhenHaMaintenanceIsAsked_ShouldEvacuateThenAskForTheManualHaStep()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var plain = await PreviewAsync(dc.Id, ToolIds.Evacuate, "pve-node-03", option: true);
        var plan = await PreviewAsync(dc.Id, ToolIds.Evacuate, "pve-node-03", option: true, haMaintenance: true);
        var movable = plan.Items.Where(i => i.Applicable).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(plan.NodeHaManaged, Is.True, "vm:105 est sous HA sur pve-node-03");
            Assert.That(plan.NodeHaMaintenance, Is.False);
            Assert.That(plan.Notes, Has.Some.Contain("L'opération vide pve-node-03 selon le plan, puis le passe en maintenance HA"));
            Assert.That(plain.Notes, Has.None.Contain("Le job vide"), "sans l'option : le conseil habituel");
            Assert.That(plan.Items.Single(i => i.VmId == 105).Reason ?? "", Does.Not.Contain("déplacée par la HA"), "Wilco la migre vers la cible du plan");
            Assert.That(plan.Items.Single(i => i.VmId == 105).Argument, Is.Not.Null);
        });

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/tools/{ToolIds.Evacuate}/apply", new ToolApplyRequest
        {
            Choice = "pve-node-03", Parallelism = 3, HaMaintenance = true, Items = movable.Select(i => new ToolTarget { VmId = i.VmId }).ToList()
        });
        var started = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!;

        // Evacuate, then HA: migrations first, then HA maintenance, alone, waits for "Done".
        var waiting = await WaitJobAsync(started.Id, j => j.Steps.Any(s => s.State == JobState.Waiting));
        var ha = movable.Count;
        Assert.Multiple(() =>
        {
            Assert.That(waiting.Steps[ha].State, Is.EqualTo(JobState.Waiting));
            Assert.That(waiting.Steps[ha].Manual!.Command, Is.EqualTo("ha-manager crm-command node-maintenance enable pve-node-03"));
            Assert.That(waiting.Steps.Take(ha).Select(s => s.State), Has.All.EqualTo(JobState.Ok), "tout a migré avant la maintenance HA");
            Assert.That(waiting.Steps.Skip(ha + 1).Select(s => s.State), Has.All.EqualTo(JobState.Pending), "contrôles après la maintenance HA");
        });

        var resolved = await _Client.PostAsJsonAsync($"/api/jobs/{started.Id}/steps/{ha}/manual", new JobManualRequest { Resolution = JobManualResolution.Done },
            ApiFactory.Json);
        Assert.That(resolved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var done = await WaitJobAsync(started.Id, j => j.IsFinished);

        var audit = (await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?datacenterId={dc.Id}&action={AuditActions.RunTool}", ApiFactory.Json))!
            .Data!.Items.Select(a => a.Details ?? "").ToList();
        Assert.Multiple(() =>
        {
            Assert.That(done.Failed, Is.Zero, string.Join(" ; ", done.Steps.Where(s => s.State == JobState.Error).Select(s => s.Message)));
            Assert.That(done.Steps[ha].State, Is.EqualTo(JobState.Ok));
            Assert.That(audit, Has.Some.Contain("action manuelle demandée").And.Contain("Maintenance HA de pve-node-03"), "demande auditée");
            Assert.That(audit, Has.Some.Contain("action manuelle « Maintenance HA de pve-node-03 »"), "réponse auditée");
        });
    }

    [Test]
    public async Task Return_WhenTheNodeIsInHaMaintenance_ShouldStartByLeavingIt()
    {
        await ResetFakePveAsync(o => o with { HaMaintenanceNodes = ["pve-node-03"] });
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var plan = await PreviewAsync(dc.Id, ToolIds.Evacuate, "pve-node-03", option: true);
        Assert.That(plan.NodeHaMaintenance, Is.True);
        Assert.That(plan.Notes, Has.Some.Contain("est déjà en maintenance HA"));
        var evacuated = await ApplyAsync(dc.Id, ToolIds.Evacuate, new ToolApplyRequest
        {
            Choice = "pve-node-03", Parallelism = 3, Items = plan.Items.Where(i => i.Applicable).Select(i => new ToolTarget { VmId = i.VmId }).ToList()
        });
        Assert.That(evacuated.Failed, Is.Zero);

        var back = await PreviewAsync(dc.Id, ToolIds.ReturnGuests, "pve-node-03");
        Assert.Multiple(() =>
        {
            Assert.That(back.NodeHaMaintenance, Is.True, "l'option « Sortir le nœud de la maintenance HA » est proposée");
            Assert.That(back.Notes, Has.Some.Contain("pve-node-03 en maintenance HA"));
            Assert.That(back.ChoiceHints["pve-node-03"], Does.Contain("à récupérer").And.Contain("maintenance HA"));
        });

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/tools/{ToolIds.ReturnGuests}/apply", new ToolApplyRequest
        {
            Choice = "pve-node-03", Parallelism = 3, HaMaintenance = true, Items = back.Items.Select(i => new ToolTarget { VmId = i.VmId }).ToList()
        });
        var started = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!;
        var waiting = await WaitJobAsync(started.Id, j => j.Steps.Any(s => s.State == JobState.Waiting));
        Assert.That(waiting.Steps[0].Manual!.Command, Is.EqualTo("ha-manager crm-command node-maintenance disable pve-node-03"));

        await _Client.PostAsJsonAsync($"/api/jobs/{started.Id}/steps/0/manual", new JobManualRequest { Resolution = JobManualResolution.Skipped }, ApiFactory.Json);
        var done = await WaitJobAsync(started.Id, j => j.IsFinished);
        Assert.Multiple(() =>
        {
            Assert.That(done.Steps[0].State, Is.EqualTo(JobState.Skipped), "« Passer » : les retours continuent");
            Assert.That(done.Failed, Is.Zero);
        });
        Assert.That((await PreviewAsync(dc.Id, ToolIds.ReturnGuests, "pve-node-03")).Items, Is.Empty);
    }

    [Test]
    public async Task Return_WhenHaExitIsAskedButTheNodeIsNotInHaMaintenance_ShouldSayThereIsNothingToDo()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var plan = await PreviewAsync(dc.Id, ToolIds.Evacuate, "pve-node-03", option: true);
        await ApplyAsync(dc.Id, ToolIds.Evacuate, new ToolApplyRequest
        {
            Choice = "pve-node-03", Parallelism = 3, Items = plan.Items.Where(i => i.Applicable).Select(i => new ToolTarget { VmId = i.VmId }).ToList()
        });
        var back = await PreviewAsync(dc.Id, ToolIds.ReturnGuests, "pve-node-03");
        Assert.That(back.NodeHaMaintenance, Is.False);

        var done = await ApplyAsync(dc.Id, ToolIds.ReturnGuests, new ToolApplyRequest
        {
            Choice = "pve-node-03", Parallelism = 3, HaMaintenance = true, Items = back.Items.Select(i => new ToolTarget { VmId = i.VmId }).ToList()
        });

        Assert.Multiple(() =>
        {
            Assert.That(done.Failed, Is.Zero);
            Assert.That(done.Steps[0].Manual, Is.Null, "pas d'action manuelle");
            Assert.That(done.Steps[0].Message, Is.EqualTo("pve-node-03 n'est pas en maintenance HA : rien à faire."));
        });
    }

    [Test]
    public async Task OsType_ShouldFixOnlyRecognizedLinuxGuests()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var preview = await PreviewAsync(dc.Id, ToolIds.OsType);
        Assert.Multiple(() =>
        {
            Assert.That(preview.Items.Single(i => i.VmId == 112).Applicable, Is.True, "ostype=other + cloud-init");
            Assert.That(preview.Items.Single(i => i.VmId == 113).Applicable, Is.False, "sans indice Linux");
        });

        var job = await ApplyAsync(dc.Id, ToolIds.OsType, new ToolApplyRequest { Items = [new ToolTarget { VmId = 112 }] });
        Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", job.Steps.Select(s => s.Message)));

        var guest = (await _Client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>($"/api/datacenters/{dc.Id}/guests/112", ApiFactory.Json))!.Data!;
        Assert.Multiple(() =>
        {
            Assert.That(guest.OsType, Is.EqualTo("l26"));
            Assert.That(guest.Summary.Status, Is.EqualTo("running"));
            Assert.That(job.Phases, Is.Empty, "« Ne pas redémarrer » (par défaut) : une seule suite d'étapes");
            Assert.That(job.Steps.Select(s => s.Upid), Has.All.Null, "aucun redémarrage");
            Assert.That(preview.Notes, Has.Some.Contain("Sans redémarrage"));
        });
    }

    [Test]
    public async Task OsType_WhenRebootIsChosen_ShouldFixThenRebootTheRunningGuestsInASecondSubtask()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var preview = await PreviewAsync(dc.Id, ToolIds.OsType, option: true);
        var item = preview.Items.Single(i => i.VmId == 112);
        Assert.Multiple(() =>
        {
            Assert.That(item.Proposed, Is.EqualTo("ostype=l26 + redémarrage"));
            Assert.That(item.Reason, Does.Contain("redémarrée après la correction"));
            Assert.That(preview.Notes, Has.Some.Contain("VM en marche redémarrées"));
        });

        var job = await ApplyAsync(dc.Id, ToolIds.OsType, new ToolApplyRequest { Items = [new ToolTarget { VmId = 112 }], Option = true });
        var audit = (await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?datacenterId={dc.Id}&action={AuditActions.Reboot}", ApiFactory.Json))!
            .Data!.Items;
        var guest = (await _Client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>($"/api/datacenters/{dc.Id}/guests/112", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", job.Steps.Select(s => s.Message)));
            Assert.That(job.Phases.Select(p => p.Label), Is.EqualTo(new[] { "Corriger le système des VM Linux", "Redémarrer les VM en marche" }));
            Assert.That(job.Steps.Single(s => s.Phase == 1).Upid, Is.Not.Null, "redémarrage suivi comme tâche Proxmox");
            Assert.That(audit.Select(a => a.EntityId), Has.Some.EqualTo("112"), "redémarrage audité");
            Assert.That(guest.OsType, Is.EqualTo("l26"));
            Assert.That(guest.Summary.Status, Is.EqualTo("running"));
        });
    }

    /// <summary>Proxmox ends the restart task at the stop: a VM that does not start again is a failure, and Health keeps it.</summary>
    [Test]
    public async Task OsType_WhenTheVmDoesNotComeBackFromItsReboot_ShouldFailTheStepAndNoteTheVm()
    {
        (await _Client.PutAsJsonAsync($"/api/settings/{OperationsSettings.ShutdownTimeoutSeconds.Key}", new SettingUpdateRequest { Value = "10" })).EnsureSuccessStatusCode();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        _Factory.FakePveState.StartTaskFailures.Add(112);

        var job = await ApplyAsync(dc.Id, ToolIds.OsType, new ToolApplyRequest { Items = [new ToolTarget { VmId = 112 }], Option = true });
        var reboot = job.Steps.Single(s => s.Phase == 1);
        var notes = await _Factory.Services.GetRequiredService<IGuestStopStore>().PendingAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(reboot.State, Is.EqualTo(JobState.Error), reboot.Message);
            Assert.That(reboot.Message, Does.Contain("n'est pas revenue en marche"));
            Assert.That(notes.Select(n => n.VmId), Is.EqualTo(new[] { 112 }));
        });
    }

    [Test]
    public async Task DiskMove_WhenTheTargetOnlyTakesVmDisks_ShouldRefuseTheContainersInThePreviewAndAtLaunch()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        // ceph-bulk = "images" only (as on Proxmox for a pool reserved for VM disks): ceph-vm also carries containers.
        var preview = await PreviewAsync(dc.Id, ToolIds.DiskMove, "ceph-vm");
        var containers = preview.Items.Where(i => i.Type == GuestType.Lxc).ToList();
        var machines = preview.Items.Where(i => i.Type == GuestType.Qemu).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(preview.Choices, Does.Contain("ceph-bulk"));
            Assert.That(containers, Is.Not.Empty);
            Assert.That(containers.Select(i => i.RefusedFor("ceph-bulk")), Has.All.Not.Null.And.All.Contain("conteneurs"));
            Assert.That(machines.Select(i => i.RefusedFor("ceph-bulk")), Has.All.Null);
            Assert.That(containers.Select(i => i.RefusedFor("local-lvm")), Has.All.Null, "local-lvm prend aussi les conteneurs");
        });

        // A forced launch with containers: they are excluded before anything is sent, no step in error.
        var job = await ApplyAsync(dc.Id, ToolIds.DiskMove, new ToolApplyRequest
        {
            Choice = "ceph-bulk", Items = preview.Items.Select(i => new ToolTarget { VmId = i.VmId, Argument = i.Argument }).ToList()
        });
        Assert.Multiple(() =>
        {
            Assert.That(job.Failed, Is.Zero, string.Join(" ; ", job.Steps.Select(s => s.Message)));
            Assert.That(job.Steps, Has.Count.EqualTo(machines.Count));
            Assert.That(job.Steps.Select(s => s.Label), Has.None.StartWith("200 ").And.None.StartWith("201 ").And.None.StartWith("202 "));
        });
    }

    [Test]
    public async Task CloudInit_WhenAnotherApplyIsStillRunningOnTheVm_ShouldRefuseTheSecondOne()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var request = new ToolApplyRequest { Items = [new ToolTarget { VmId = 112 }] };
        _Factory.FakePveState.Latency = TimeSpan.FromMilliseconds(400);
        try
        {
            var first = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/tools/{ToolIds.CloudInit}/apply", request);
            var second = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/tools/{ToolIds.CloudInit}/apply", request);
            var firstBody = (await first.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
            var secondBody = (await second.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;

            Assert.Multiple(() =>
            {
                Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK), firstBody.Error?.Message);
                Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
                Assert.That(secondBody.Error?.Message, Is.EqualTo("Une opération est déjà en cours sur cette VM."));
            });
            await WaitJobAsync(firstBody.Data!.Id, j => j.IsFinished);
            // The first one finished, a new launch is no longer refused for this reason.
            var third = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/tools/{ToolIds.CloudInit}/apply", request);
            Assert.That(third.StatusCode, Is.Not.EqualTo(HttpStatusCode.Conflict));
        }
        finally
        {
            _Factory.FakePveState.Latency = TimeSpan.Zero;
        }
    }

    [Test]
    public async Task CloudInit_ShouldMoveDriveFromIdeToScsi()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var preview = await PreviewAsync(dc.Id, ToolIds.CloudInit);
        Assert.That(preview.Items.Select(i => i.VmId), Is.EquivalentTo(new[] { 108, 112 }));

        var job = await ApplyAsync(dc.Id, ToolIds.CloudInit, new ToolApplyRequest { Items = [new ToolTarget { VmId = 108 }] });
        Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", job.Steps.Select(s => s.Message)));

        var guest = (await _Client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>($"/api/datacenters/{dc.Id}/guests/108", ApiFactory.Json))!.Data!;
        Assert.Multiple(() =>
        {
            Assert.That(guest.Disks.Any(d => d.IsCloudInit && d.Key.StartsWith("scsi", StringComparison.Ordinal)), Is.True);
            Assert.That(guest.Disks.Any(d => d.Key == "ide2"), Is.False);
            Assert.That(guest.Summary.Status, Is.EqualTo("running"));
        });
    }

    [Test]
    public async Task CloudInit_WhenTheConfigurationIsRefusedAfterTheShutdown_ShouldRestartTheVmAndSayIt()
    {
        // Token without VM.Config.Cloudinit: the VM, stopped for the switchover, is restarted instead of staying stopped, and the step says so.
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync(o => o with { DeniedPrivileges = ["VM.Config.Cloudinit"] });
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);

        var job = await ApplyAsync(client, dc.Id, ToolIds.CloudInit, new ToolApplyRequest { Items = [new ToolTarget { VmId = 108 }] });

        var step = job.Steps.Single();
        var guest = (await WaitGuestAsync(client, dc.Id, 108, g => g.Summary.Status == "running"))!;
        Assert.Multiple(() =>
        {
            Assert.That(step.State, Is.EqualTo(JobState.Error), step.Message);
            Assert.That(step.Message, Does.Contain("VM.Config.Cloudinit").And.Contain("redémarrée"), "refus et redémarrage dits");
            Assert.That(guest.Summary.Status, Is.EqualTo("running"), "pas laissée arrêtée");
            Assert.That(guest.Disks.Any(d => d.IsCloudInit && d.Key.StartsWith("scsi", StringComparison.Ordinal)), Is.False, "rien recréé en SCSI");
        });
    }

    [Test]
    public async Task Evacuate_WhenTheTokenCannotReadTheNodeStats_ShouldSayTheRamOfTheTargetsIsUnknown()
    {
        // Token without Sys.Audit on the nodes: like a real Proxmox, /cluster/resources returns the online nodes without cpu, maxcpu, mem or
        // maxmem. The nodes are marked, and the evacuation says "RAM of target nodes unknown" instead of "Not enough RAM".
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync(o => o with { DeniedPrivileges = ["Sys.Audit"] });
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);

        var nodes = await client.GetFromJsonAsync<ApiResponse<DatacenterNodesDto>>($"/api/datacenters/{dc.Id}/nodes", ApiFactory.Json);
        var preview = await client.GetFromJsonAsync<ApiResponse<ToolPreviewDto>>(
            $"/api/datacenters/{dc.Id}/tools/{ToolIds.Evacuate}/preview?option=true&choice=pve-node-03", ApiFactory.Json);

        var stuck = preview!.Data!.Items.Where(i => i.VmId != 114).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(nodes?.Success, Is.True, nodes?.Error?.Message);
            Assert.That(nodes!.Data!.Nodes.Select(n => n.Summary.StatsUnavailable), Is.All.True);
            Assert.That(preview.Success, Is.True, preview.Error?.Message);
            Assert.That(stuck, Is.Not.Empty);
            Assert.That(stuck.Select(i => i.Applicable), Is.All.False, "aucune cible choisie à l'aveugle");
            Assert.That(stuck.Select(i => i.Reason), Is.All.EqualTo(Messages.Placement_TargetsRamUnknown));
        });
    }

    [Test]
    public async Task DiskMove_ShouldMoveEveryDiskOfSourceStorage()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var sources = await PreviewAsync(dc.Id, ToolIds.DiskMove);
        Assert.That(sources.Choices, Does.Contain("local-lvm"));

        var preview = await PreviewAsync(dc.Id, ToolIds.DiskMove, "local-lvm");
        Assert.That(preview.Choices, Does.Contain("ceph-vm").And.Not.Contain("zfs-fast"), "zfs-fast n'existe que sur un nœud");

        var job = await ApplyAsync(dc.Id, ToolIds.DiskMove, new ToolApplyRequest
        {
            Choice = "ceph-vm", Option = true, Items = preview.Items.Select(i => new ToolTarget { VmId = i.VmId, Argument = i.Argument }).ToList()
        });
        Assert.That(job.Failed, Is.Zero, string.Join(" ; ", job.Steps.Select(s => s.Message)));
        Assert.That((await PreviewAsync(dc.Id, ToolIds.DiskMove, "local-lvm")).Items, Is.Empty);
    }

    [Test]
    public async Task DiskMove_WhenThePreviewIsStale_ShouldOnlyMoveTheDisksThatAreStillMovable()
    {
        // Preview recomputed at launch: an invented disk, a vanished VM or a disk already on the target yield no step.
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var preview = await PreviewAsync(dc.Id, ToolIds.DiskMove, "local-lvm");
        var first = preview.Items[0];
        var targets = new List<ToolTarget>
        {
            new() { VmId = first.VmId, Argument = first.Argument }, new() { VmId = first.VmId, Argument = "scsi29" }, new() { VmId = 999_999, Argument = "scsi0" }
        };

        var job = await ApplyAsync(dc.Id, ToolIds.DiskMove, new ToolApplyRequest { Choice = "ceph-vm", Items = targets });
        var again = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/tools/{ToolIds.DiskMove}/apply",
            new ToolApplyRequest { Choice = "ceph-vm", Items = [new ToolTarget { VmId = first.VmId, Argument = first.Argument }] });

        Assert.Multiple(() =>
        {
            Assert.That(job.Steps.Select(s => s.Label), Is.EqualTo(new[] { $"{first.VmId} {first.Argument} → ceph-vm" }));
            Assert.That(job.Failed, Is.Zero, string.Join(" ; ", job.Steps.Select(s => s.Message)));
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "disque déjà déplacé : plus rien à lancer");
        });
    }

    [Test]
    public async Task Reports_ShouldReturnCapacityUpdatesAndCeph()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var capacity = (await _Client.GetFromJsonAsync<ApiResponse<CapacityReportDto>>($"/api/datacenters/{dc.Id}/capacity", ApiFactory.Json))!.Data!;
        var updates = (await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<NodeUpdatesDto>>>($"/api/datacenters/{dc.Id}/updates", ApiFactory.Json))!.Data!;
        var ceph = (await _Client.GetFromJsonAsync<ApiResponse<CephReportDto>>($"/api/datacenters/{dc.Id}/ceph", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(capacity.Nodes, Has.Count.EqualTo(3));
            Assert.That(capacity.ReadAt, Is.Not.Null, "heure de la lecture servie : celle en haut de la Capacité de PRA");
            Assert.That(updates.Single(u => u.Node == "pve-node-01").KernelUpdatePending, Is.True, "nouveau noyau dans les paquets en attente");
            Assert.That(updates.Single(u => u.Node == "pve-node-03").Packages, Is.Empty);
            Assert.That(updates[0].RunningKernel, Is.EqualTo("6.14.8-2-pve"));
            Assert.That(updates.Single(u => u.Node == "pve-node-01").PveVersion, Is.EqualTo("9.0.10"), "version seule, sans « pve-manager/ »");
            Assert.That(ceph.Available, Is.True);
            Assert.That(ceph.Health, Is.EqualTo("HEALTH_WARN"));
            Assert.That(ceph.Pools.Select(p => p.Name), Is.EquivalentTo(new[] { "ceph-vm", "ceph-bulk" }), "pools de donnees, sans .mgr");
            Assert.That(ceph.Pools.Single(p => p.Name == "ceph-bulk").RecommendedPg, Is.GreaterThan(32));
        });
    }

    /// <summary>The planned RAM of the rebalancing takes the Health thresholds of the datacenter (no more hard-coded 80 / 90).</summary>
    [Test]
    public async Task Rebalance_ShouldCarryTheHealthRamThresholdsOfTheDatacenter()
    {
        var request = ApiFactory.FakeDatacenter("DC " + Guid.NewGuid().ToString("N")[..6], DatacenterProtection.Test) with
        {
            HealthThresholds = new HealthThresholdsDto { RamWarningPercent = 70, RamCriticalPercent = 85 }
        };
        var created = await (await _Client.PostAsJsonAsync("/api/datacenters", request)).Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);
        var plain = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var own = await PreviewAsync(created!.Data!.Id, ToolIds.Rebalance);
        var global = await PreviewAsync(plain.Id, ToolIds.Rebalance);

        Assert.Multiple(() =>
        {
            Assert.That((own.RamWarningPercent, own.RamCriticalPercent), Is.EqualTo((70, 85)), "seuils du datacenter");
            Assert.That((global.RamWarningPercent, global.RamCriticalPercent), Is.EqualTo((80, 95)), "ceux des Paramètres");
        });
    }

    [Test]
    public async Task Rebalance_ShouldProposeLiveMigrationsAndApplyThemAsShown()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var preview = await PreviewAsync(dc.Id, ToolIds.Rebalance);
        Assert.Multiple(() =>
        {
            Assert.That(preview.Projection.Select(p => p.Node), Is.EquivalentTo(new[] { "pve-node-01", "pve-node-02", "pve-node-03" }));
            Assert.That(preview.Items.All(i => i is { Type: GuestType.Qemu, Status: "running" }), Is.True, "VM QEMU en marche seulement");
            Assert.That(preview.Items.All(i => i.Argument is not null && i.Argument != i.Node), Is.True);
        });
        if (preview.Items.Count == 0)
            Assert.Inconclusive("Faux cluster deja equilibre : rien a appliquer.");

        var job = await ApplyAsync(dc.Id, ToolIds.Rebalance,
            new ToolApplyRequest { Items = preview.Items.Select(i => new ToolTarget { VmId = i.VmId, Argument = i.Argument }).ToList() });
        Assert.That(job.Failed, Is.Zero, string.Join(" ; ", job.Steps.Select(s => s.Message)));

        var guests = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={dc.Id}", ApiFactory.Json))!.Data!.Guests
            .ToDictionary(g => g.VmId);
        Assert.That(preview.Items.All(i => guests[i.VmId].Node == i.Argument), Is.True, "chaque VM est sur le noeud propose");
    }

    [Test]
    public async Task Totals_WhenSeveralRbdPools_ShouldCountNetCephCapacityWithFreeSpaceOnce()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var overview = (await _Client.GetFromJsonAsync<ApiResponse<DatacenterOverviewDto>>($"/api/datacenters/{dc.Id}/overview", ApiFactory.Json))!.Data!;
        var distinct = overview.Storages.Where(s => s is { Active: true, Total: > 0 })
            .GroupBy(s => s.Shared ? s.Storage : $"{s.Node}/{s.Storage}").Select(g => g.First()).ToList();
        var nonCeph = distinct.Where(s => !InventoryMapper.IsCeph(s) && !InventoryMapper.IsNas(s)).ToList();
        var pools = distinct.Where(InventoryMapper.IsCeph).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(overview.Storages.Count(s => s.Type == "rbd" && s.Node == overview.Nodes[0].Name), Is.EqualTo(2), "deux pools RBD");
            Assert.That(overview.Totals.StorageTotal - nonCeph.Sum(s => s.Total), Is.EqualTo(pools.Sum(s => s.Used) + pools.Max(s => s.Total - s.Used)),
                "capacité nette des pools, espace libre compté une fois (jamais la brute du pgmap)");
            Assert.That(overview.Totals.StorageUsed - nonCeph.Sum(s => s.Used), Is.EqualTo(pools.Sum(s => s.Used)));
        });
    }

    [Test]
    public async Task Health_ShouldReportSeededProblems()
    {
        await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        await CreatePbsAsync();

        var report = (await _Client.GetFromJsonAsync<ApiResponse<HealthReportDto>>("/api/health?refresh=true", ApiFactory.Json))!.Data!;
        var categories = report.Findings.Select(f => f.Category).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(categories, Does.Contain("Tâches"), "vzdump en échec il y a 3 h");
            Assert.That(categories, Does.Contain("Certificats"), "certificat du dernier nœud dans 12 jours");
            Assert.That(categories, Does.Contain("Ceph"));
            Assert.That(categories, Does.Contain("Sauvegardes"));
            Assert.That(report.Findings.Where(f => f.Category == "PBS").Select(f => f.Title), Has.Some.Contains("archive"));
            Assert.That(report.Findings.Where(f => f.Category == "PBS").Select(f => f.Title), Has.Some.Contains("s-offsite"));
        });

        // Each VM, node or task cited leads to its page.
        var backups = report.Findings.First(f => f.Category == "Sauvegardes");
        var tasks = report.Findings.First(f => f.Category == "Tâches");
        Assert.Multiple(() =>
        {
            Assert.That(backups.Items, Is.Not.Empty);
            Assert.That(backups.Items.All(i => i.Link!.Contains("/vms/", StringComparison.Ordinal) && i.Link.EndsWith("?tab=backups", StringComparison.Ordinal)), Is.True);
            Assert.That(tasks.Items, Is.Not.Empty);
            Assert.That(tasks.Items.All(i => i.Note is not null), Is.True, "le message d'erreur de la tache est repris");
            Assert.That(backups.InventoryLink, Does.StartWith("/inventory?dc=").And.Contains("&ids="), "selection multiple dans l'inventaire");
            Assert.That(backups.InventoryLink!.Split("ids=")[1].Split(',').Length, Is.EqualTo(backups.Items.Count));
            Assert.That(report.Findings.Where(f => f.Link is not null).Select(f => f.Link), Has.None.StartsWith("/capacity"));
            var cephLinks = report.Findings.Where(f => f.Category == "Ceph").ToList();
            Assert.That(cephLinks.Select(f => f.Link), Is.Not.Empty.And.All.StartsWith("/datacenters/").And.All.Contains("?tab=ceph"), "onglet Ceph du datacenter");
            // Only the SED dot (disk view) and the msgr2 network dot (window) add a parameter; all the others stay on the tab alone.
            Assert.That(cephLinks.Where(f => f.Check != HealthCheckIds.DiskEncryption && f.Check != HealthCheckIds.CephNetworkEncryption).Select(f => f.Link),
                Has.All.EndsWith("?tab=ceph"), "onglet Ceph du datacenter, sans paramètre");
            Assert.That(cephLinks.Where(f => f.Check == HealthCheckIds.DiskEncryption).Select(f => f.Link), Has.All.EndsWith("?tab=ceph&view=disques"));
        });
    }

    [Test]
    public async Task Pbs_ShouldReadDatastoresGroupsAndRunGarbageCollection()
    {
        var server = await CreatePbsAsync();

        var overview = (await _Client.GetFromJsonAsync<ApiResponse<PbsOverviewDto>>($"/api/pbs/{server.Id}/overview", ApiFactory.Json))!.Data!;
        Assert.Multiple(() =>
        {
            Assert.That(overview.Reachable, Is.True, overview.Error?.Message);
            Assert.That(overview.Version, Is.EqualTo("4.2.1"));
            Assert.That(overview.Datastores.Select(d => d.Name), Is.EquivalentTo(new[] { "backups", "archive" }));
            Assert.That(overview.Datastores.Single(d => d.Name == "archive").LastGcStatus, Does.Contain("no space"));
            Assert.That(overview.Jobs.Any(j => j is { Type: "sync", Failed: true }), Is.True);
        });

        var groups = (await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<PbsGroupDto>>>(
            $"/api/pbs/{server.Id}/datastores/backups/groups?ns=pve-paris", ApiFactory.Json))!.Data!;
        var snapshots = (await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<PbsSnapshotDto>>>(
            $"/api/pbs/{server.Id}/datastores/backups/snapshots?type=vm&backupId=104&ns=pve-paris", ApiFactory.Json))!.Data!;
        Assert.Multiple(() =>
        {
            Assert.That(groups.Single(g => g is { BackupType: "vm", BackupId: "100" }).Count, Is.EqualTo(28), "14 quotidiens, 8 hebdomadaires, 6 mensuels");
            Assert.That(groups.All(g => g.Namespace == "pve-paris"), Is.True);
            Assert.That(snapshots[0].Verification, Is.EqualTo("failed"));
            Assert.That(snapshots[0].Owner, Is.EqualTo("bkp@pbs"));
        });

        var gc = await _Client.PostAsync($"/api/pbs/{server.Id}/datastores/backups/gc", null);
        var body = await gc.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        Assert.That(body!.Data!.Upid, Does.StartWith("UPID:pbs:"));

        var deadline = DateTime.UtcNow.AddSeconds(10);
        TaskDto? task = null;
        while (DateTime.UtcNow < deadline && task is not { IsFinished: true })
        {
            task = (await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<TaskDto>>>("/api/tasks/tracked", ApiFactory.Json))!.Data!
                .FirstOrDefault(t => t.Upid == body.Data.Upid);
            await Task.Delay(100);
        }

        Assert.That(task?.State, Is.EqualTo(TaskState.Ok));
        var log = await _Client.GetFromJsonAsync<ApiResponse<TaskLogDto>>(
            $"/api/tasks/log?datacenterId={server.Id}&upid={Uri.EscapeDataString(body.Data.Upid!)}", ApiFactory.Json);
        Assert.That(log!.Data!.Lines, Is.Not.Empty);
    }

    [Test]
    public async Task Pbs_WhenWrongTokenFormat_ShouldBeRejectedByServer()
    {
        var response = await _Client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer() with { TokenSecret = "wrong" });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    private async Task<DatacenterDto> CreatePbsAsync()
    {
        var response = await _Client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer());
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        Assert.That(body.Data!.Kind, Is.EqualTo(EndpointKind.Pbs));
        return body.Data;
    }

    /// <summary>Fake Proxmox rebuilt with these options (node in HA maintenance…), client included.</summary>
    private async Task ResetFakePveAsync(Func<Wilco.FakePve.FakePveOptions, Wilco.FakePve.FakePveOptions> options)
    {
        _Client.Dispose();
        _Factory = await _Hosts.GetAsync();
        await _Factory.InitializeFakePveAsync(options);
        _Client = _Factory.CreateClient();
    }

    /// <summary>Job read again until the condition (at most 30 s).</summary>
    private Task<JobDto> WaitJobAsync(string id, Func<JobDto, bool> until) => _Client.WaitJobAsync(id, 30, until);

    private async Task<ToolPreviewDto> PreviewAsync(string dcId, string tool, string? choice = null, bool option = false, bool haMaintenance = false)
    {
        var url = $"/api/datacenters/{dcId}/tools/{tool}/preview?option={option}&haMaintenance={haMaintenance}"
                  + (choice is null ? "" : $"&choice={Uri.EscapeDataString(choice)}");
        var body = await _Client.GetFromJsonAsync<ApiResponse<ToolPreviewDto>>(url, ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private Task<JobDto> ApplyAsync(string dcId, string tool, ToolApplyRequest request) => ApplyAsync(_Client, dcId, tool, request);

    /// <summary>VM page read again until the condition (at most 30 s): otherwise the last one read.</summary>
    private static async Task<GuestDetailDto?> WaitGuestAsync(HttpClient client, string dcId, int vmId, Func<GuestDetailDto, bool> until)
    {
        GuestDetailDto? guest = null;
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            guest = (await client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>($"/api/datacenters/{dcId}/guests/{vmId}", ApiFactory.Json))!.Data;
            if (guest is not null && until(guest))
                return guest;
            await Task.Delay(150);
        }

        return guest;
    }

    private static async Task<JobDto> ApplyAsync(HttpClient client, string dcId, string tool, ToolApplyRequest request)
    {
        var response = await client.PostAsJsonAsync($"/api/datacenters/{dcId}/tools/{tool}/apply", request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);

        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            var job = (await client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{body.Data!.Id}", ApiFactory.Json))!.Data!;
            if (job.IsFinished)
                return job;
            await Task.Delay(150);
        }

        Assert.Fail("Le job n'est pas terminé à temps");
        throw new InvalidOperationException("inaccessible");
    }
}
