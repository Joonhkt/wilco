using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "Zone by zone" of whole-cluster maintenance, on a fake cluster of 4 nodes in 2 CRUSH zones with a QDevice: the
///     groups stated before launch, the reboot of a zone as one subtask (group guard first), never two zones down,
///     the fallback to node by node when Ceph refuses, and resumption in the middle of a zone reboot (nothing is sent again).
/// </summary>
public sealed partial class MaintenanceIntegrationTests
{
    private static readonly string[] _ZoneA = ["pve-node-01", "pve-node-02"];
    private static readonly string[] _ZoneB = ["pve-node-03", "pve-node-04"];

    [Test]
    public async Task StartCluster_WhenZoneByZone_ShouldRebootAZoneTogetherAfterItsGuardAndNeverTwoZonesAtOnce()
    {
        var dc = await SetUpZonesAsync();
        var request = new ClusterUpdateRequest { Action = ClusterMaintenanceAction.Reboot, ByZone = true, ArrivalStorages = _CephEverywhere };
        var plain = await GetAsync<ClusterUpdatePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/cluster/preview?action=Reboot");
        var preview = await GetAsync<ClusterUpdatePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/cluster/preview?action=Reboot&byZone=true");
        var simulated = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster/simulate", request, ApiFactory.Json);
        var simulation = (await simulated.Content.ReadFromJsonAsync<ApiResponse<ClusterSimulationDto>>(ApiFactory.Json))!.Data!;
        var refusedMove = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster", request with { Action = ClusterMaintenanceAction.MoveOnly }, ApiFactory.Json);

        var start = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster", request, ApiFactory.Json);
        var started = await start.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        Assert.That(started!.Success, Is.True, started.Error?.Message);
        var (done, offline) = await DriveZonesAsync(started.Data!.Id, j => j.IsFinished);
        var reboots = await AuditAsync($"action={AuditActions.NodeReboot}&datacenterId={dc.Id}");

        var groups = JobPhases.Groups(done);
        var zonePhases = done.Phases.Where(p => p.Label.EndsWith(MaintenancePlanner.Label(MaintenanceOperations.Reboot), StringComparison.Ordinal)
                                                && !p.Label.StartsWith("pve-node", StringComparison.Ordinal)).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(plain.Zones.Select(z => (z.Nodes.Count, z.Together)), Is.EqualTo(new[] { (2, false), (2, false) }), "sans l'option : les groupes seuls, rien n'est décidé");
            Assert.That(plain.ByZone, Is.False);
            Assert.That(preview.Zones.Select(z => (z.Together, z.Reason)), Is.EqualTo(new[] { (true, (string?)null), (true, null) }), "deux groupes « ensemble »");
            Assert.That(preview.Zones.Select(z => z.Name), Is.EquivalentTo(new[] { "paris/salle-a", "paris/salle-b" }));
            Assert.That(preview.Zones[^1].Nodes, Does.Contain(preview.HaMaster), "le groupe du maître HA en dernier");
            Assert.That(simulation.Lines.Count(l => l.Reason == Messages.Zone_Together), Is.EqualTo(2), "la simulation liste les groupes");
            Assert.That(refusedMove.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "pas avec « Déplacer seulement »");
            Assert.That(done.State, Is.AnyOf(JobState.Ok, JobState.Warning), Failures(done));
            Assert.That(groups.Select(g => g.Group), Is.EqualTo(preview.Zones.Select(z => $"{z.Name} : {string.Join(", ", z.Nodes)}")), "un groupe de sous-tâches par zone, dans l'ordre");
            Assert.That(groups.Select(g => JobPhases.IsZoneGroup(g.Group, g.Phases)), Is.All.True, "titres de zone, pas de serveur");
            Assert.That(zonePhases, Has.Count.EqualTo(2), "une seule sous-tâche de redémarrage par zone");
            Assert.That(reboots.Items.Count(r => r.Success), Is.EqualTo(4), "chaque nœud redémarré une fois");
            // Never two zones down at the same time, never more than the nodes of one zone.
            Assert.That(offline, Has.None.Matches<IReadOnlyCollection<string>>(set => set is not null && set.Intersect(_ZoneA).Any() && set.Intersect(_ZoneB).Any()),
                string.Join(" | ", offline.Select(s => string.Join("+", s))));
            foreach (var (phase, zone) in zonePhases.Zip(preview.Zones))
            {
                // In the subtask: each node empty, THE group guard, then the reboots sent one after the other, before any wait.
                var labels = JobPhases.StepsOf(done, phase.Index).Select(s => s.Label).ToList();
                var guard = labels.IndexOf(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Zone_Step_Guard, zone.Name));
                var sent = zone.Nodes.Select(n => labels.IndexOf(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Step_Reboot, n))).ToList();
                var waits = zone.Nodes.Select(n => labels.IndexOf(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Step_WaitDown, n))).ToList();
                var empties = zone.Nodes.Select(n => labels.IndexOf(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Step_Empty, n))).ToList();

                Assert.That(guard, Is.GreaterThan(empties.Max()).And.LessThan(sent.Min()), $"{zone.Name} : nœuds vides, garde du groupe, puis redémarrages ({string.Join(" | ", labels)})");
                Assert.That(empties.Min(), Is.GreaterThanOrEqualTo(0));
                Assert.That(sent.Max(), Is.LessThan(waits.Min()), $"{zone.Name} : les redémarrages partent ensemble, les attentes viennent après");
                Assert.That(JobPhases.StepsOf(done, phase.Index).Select(s => s.State), Is.All.AnyOf(JobState.Ok, JobState.Warning));
            }
        });
    }

    [Test]
    public async Task PreviewCluster_WhenCephRefusesToStopAZoneTogether_ShouldSayNodeByNodeWithTheReasonBeforeLaunch()
    {
        // An OSD of zone A that Ceph refuses to stop: zone A goes node by node, said before launching; zone B stays together.
        var first = await SetUpZonesAsync(join: false);
        var osd = (await GetAsync<CephOverviewDto>($"/api/datacenters/{first.Id}/ceph/overview")).Hosts.Single(h => h.Name == _ZoneA[0]).Osds[0].Id;
        var dc = await SetUpZonesAsync(o => o with { CephNotOkToStop = [$"osd.{osd}"] });
        var request = new ClusterUpdateRequest { Action = ClusterMaintenanceAction.Reboot, ByZone = true, ArrivalStorages = _CephEverywhere };

        var planned = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster/plan", request, ApiFactory.Json);
        var plan = (await planned.Content.ReadFromJsonAsync<ApiResponse<ClusterPlanDto>>(ApiFactory.Json))!.Data!;
        var simulated = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster/simulate", request, ApiFactory.Json);
        var simulation = (await simulated.Content.ReadFromJsonAsync<ApiResponse<ClusterSimulationDto>>(ApiFactory.Json))!.Data!;

        var a = plan.Zones.Single(z => z.Name == "paris/salle-a");
        Assert.Multiple(() =>
        {
            Assert.That(a.Together, Is.False);
            Assert.That(a.Reason, Is.EqualTo("Ceph refuse d'arrêter toute la zone paris/salle-a d'un coup"), "raison courte en français");
            Assert.That(a.Detail, Is.Not.Empty, "réponse brute de Ceph au survol");
            Assert.That(plan.Zones.Single(z => z.Name == "paris/salle-b").Together, Is.True, "l'autre zone reste ensemble");
            Assert.That(plan.Steps.Select(s => s.Node), Is.EqualTo(plan.Zones.SelectMany(z => z.Nodes)), "le plan suit l'ordre des groupes");
            Assert.That(simulation.Lines.Select(l => l.Reason), Has.Some.StartWith(Messages.Zone_OneByOne).And.Contain("Ceph refuse"), "la simulation dit le repli et sa raison");
        });
    }

    [Test]
    public async Task StartCluster_WhenTheZoneGuardFails_ShouldAskAndNeverRebootThatZoneEvenOnContinueAnyway()
    {
        var dc = await SetUpZonesAsync();
        await SetGuardAsync(maxWaitSeconds: 3);
        var request = new ClusterUpdateRequest { Action = ClusterMaintenanceAction.Reboot, ByZone = true, ArrivalStorages = _CephEverywhere };
        var start = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster", request, ApiFactory.Json);
        var job = (await start.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!;
        var zonePhases = job.Phases.Where(p => p.Label.StartsWith("paris/", StringComparison.Ordinal)).ToList();
        var first = zonePhases[0];
        var firstZone = first.Label.Split(' ')[0];

        // An OSD goes down during the last evacuation before the reboot of the first zone (followed by its HA maintenance mode): the
        // zone guard waits, then asks.
        await DriveZonesAsync(job.Id, j => j.Phases[first.Index - 2].State != JobState.Pending);
        _Factory.FakePveState.SetCephIncident(FakeCephIncident.OneOsdDown);
        var (suspended, _) = await DriveZonesAsync(job.Id, j => j.Phases.Any(p => p.AwaitingDecision));
        var before = await AuditAsync($"action={AuditActions.NodeReboot}&datacenterId={dc.Id}");
        // Ceph restored, "Continue anyway": the rest is done, the reboots of this zone are never sent; the other zone follows normally.
        _Factory.FakePveState.SetCephIncident();
        var decision = await _Client.PostAsync($"/api/jobs/{job.Id}/continue", null);
        var (done, offline) = await DriveZonesAsync(job.Id, j => j.IsFinished);
        var reboots = await AuditAsync($"action={AuditActions.NodeReboot}&datacenterId={dc.Id}");

        var guard = JobPhases.StepsOf(suspended, first.Index).Single(s => s.Label == string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Zone_Step_Guard, firstZone));
        var members = firstZone == "paris/salle-a" ? _ZoneA : _ZoneB;
        Assert.Multiple(() =>
        {
            Assert.That(zonePhases, Has.Count.EqualTo(2));
            Assert.That(suspended.Phases.Single(p => p.AwaitingDecision).Index, Is.EqualTo(first.Index), "suite suspendue sur le redémarrage de la zone");
            Assert.That(guard.State, Is.EqualTo(JobState.Error));
            Assert.That(guard.Message, Does.StartWith("Pas de retour à la normale après").And.Contain("OSD"), guard.Message);
            Assert.That(before.Items, Is.Empty, "garde en échec : aucun redémarrage envoyé");
            Assert.That(decision.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(JobPhases.StepsOf(done, first.Index).Where(s => members.Any(n => s.Label == string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Step_Reboot, n)))
                .Select(s => s.State), Is.All.Not.AnyOf(JobState.Ok, JobState.Warning), "« Continuer quand même » ne lance jamais les redémarrages de la zone");
            Assert.That(reboots.Items.Where(r => r.Success).Select(r => r.EntityId), Is.EquivalentTo(_ZoneA.Concat(_ZoneB).Except(members)), "seule l'autre zone a redémarré");
            Assert.That(offline, Has.None.Matches<IReadOnlyCollection<string>>(set => set is not null && set.Intersect(members).Any()), "aucun serveur de la zone refusée n'est tombé");
        });
    }

    [Test]
    public async Task StartCluster_WhenTheChecksOfAZoneAreRefusedAndAnAdminContinues_ShouldKeepTheCephGuardsAndNeverRebootTheZone()
    {
        // Checks refused (Ceph degraded) then "Continue anyway": the maintenance had never noted Ceph and
        // believed it absent (initial value); no more noout, and the group guard passed on quorum alone.
        var dc = await SetUpZonesAsync();
        await SetGuardAsync(maxWaitSeconds: 3);
        var request = new ClusterUpdateRequest { Action = ClusterMaintenanceAction.Reboot, ByZone = true, ArrivalStorages = _CephEverywhere };
        var start = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster", request, ApiFactory.Json);
        var job = (await start.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!;
        var second = job.Phases.Where(p => p.Label.StartsWith("paris/", StringComparison.Ordinal)).ElementAt(1);
        var members = second.Label.Split(' ')[0] == "paris/salle-a" ? _ZoneA : _ZoneB;
        var others = _ZoneA.Concat(_ZoneB).Except(members).ToList();
        string Phase(string node, string gesture) => string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.ClusterUpdate_Phase, node, gesture);

        // An OSD goes down once the first zone is checked (its VMs come back): the checks of the second zone refuse it.
        await DriveZonesAsync(job.Id, j => others.All(n => j.Phases.Single(p => p.Label == Phase(n, MaintenancePlanner.Label(MaintenanceOperations.Control))).State
            is JobState.Ok or JobState.Warning or JobState.Skipped));
        _Factory.FakePveState.SetCephIncident(FakeCephIncident.OneOsdDown);
        JobDto current;
        while (true)
        {
            (current, _) = await DriveZonesAsync(job.Id, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision));
            if (current.IsFinished || current.Phases.First(p => p.AwaitingDecision).Index >= second.Index)
                break;
            var asked = current.Phases.First(p => p.AwaitingDecision).Index;
            await _Client.PostAsync($"/api/jobs/{job.Id}/continue", null);
            await DriveZonesAsync(job.Id, j => j.IsFinished || j.Phases.All(p => !p.AwaitingDecision || p.Index != asked));
        }

        var reboots = await AuditAsync($"action={AuditActions.NodeReboot}&datacenterId={dc.Id}");
        _Factory.FakePveState.SetCephIncident();
        if (!current.IsFinished)
        {
            await _Client.PostAsync($"/api/jobs/{job.Id}/cancel", null);
            await WaitAsync(job.Id, j => j.IsFinished, seconds: 60);
        }

        var refusedChecks = current.Phases.Where(p => members.Any(n => p.Label == Phase(n, Messages.Maintenance_Op_Checks))).ToList();
        var guard = JobPhases.StepsOf(current, second.Index)
            .SingleOrDefault(s => s.Label == string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Zone_Step_Guard, second.Label.Split(' ')[0]));
        Assert.Multiple(() =>
        {
            Assert.That(refusedChecks.Select(p => JobPhases.StepsOf(current, p.Index).Any(s => s.State == JobState.Error)), Is.EqualTo(new[] { true, true }),
                "les vérifications des deux serveurs de la zone ont refusé (Ceph dégradé)");
            Assert.That(current.IsFinished, Is.False, Failures(current));
            Assert.That(current.Phases.FirstOrDefault(p => p.AwaitingDecision)?.Index, Is.EqualTo(second.Index), "suite suspendue sur le redémarrage de la zone");
            Assert.That(guard?.State, Is.EqualTo(JobState.Error), "la garde du groupe demande toujours Ceph");
            Assert.That(guard?.Message, Does.Contain("OSD"));
            Assert.That(current.Steps.Where(s => s.Phase > refusedChecks.Min(p => p.Index)).Select(s => s.Message), Has.None.EqualTo(Messages.Maintenance_Plan_NooutNoCeph),
                "Ceph noté avant le refus : jamais « pas de Ceph » ensuite");
            Assert.That(reboots.Items.Where(r => r.Success).Select(r => r.EntityId), Is.EquivalentTo(others), "aucun serveur de la zone refusée n'a redémarré");
        });
    }

    [Test]
    public async Task RetryPhase_WhenARebootOfTheZoneWasNotSent_ShouldReadTheZoneGuardAgainBeforeSendingIt()
    {
        // "Fixed, try again" replayed the failed reboot without reading the group guard again, passed long before.
        var dc = await SetUpZonesAsync();
        await SetGuardAsync(maxWaitSeconds: 3);
        string Reboot(string node) => string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Step_Reboot, node);
        // The second server of each zone refuses its reboot: the first of the zone is gone, the rest is suspended.
        string[] refused = [_ZoneA[1], _ZoneB[1]];
        foreach (var node in refused)
            _Factory.FakePveState.PowerRefused.Add(node);
        var request = new ClusterUpdateRequest { Action = ClusterMaintenanceAction.Reboot, ByZone = true, ArrivalStorages = _CephEverywhere };
        var start = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster", request, ApiFactory.Json);
        var job = (await start.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!;
        var (suspended, _) = await DriveZonesAsync(job.Id, j => j.Phases.Any(p => p.AwaitingDecision));
        var failed = suspended.Steps.Single(s => s.State == JobState.Error && refused.Any(n => s.Label == Reboot(n)));

        // The refusal is lifted, but Ceph has degraded in the meantime: the guard read again waits, then refuses; the reboot is not sent.
        _Factory.FakePveState.PowerRefused.Clear();
        _Factory.FakePveState.SetCephIncident(FakeCephIncident.OneOsdDown);
        var retry = await _Client.PostAsync($"/api/jobs/{job.Id}/retry-phase", null);
        var (again, _) = await DriveZonesAsync(job.Id, j => j.Steps.First(s => s.Index == failed.Index) is { State: JobState.Ok or JobState.Warning }
                                                             || (j.Phases.Any(p => p.AwaitingDecision) && j.Steps.First(s => s.Index == failed.Index) is { State: JobState.Error, Message: var m }
                                                                 && m != failed.Message));
        var blocked = await AuditAsync($"action={AuditActions.NodeReboot}&datacenterId={dc.Id}");

        // Ceph restored: replayed again, the guard read again passes (it waits if needed for the first server to return) and the zone finishes, then the
        // other.
        _Factory.FakePveState.SetCephIncident();
        await SetGuardAsync(maxWaitSeconds: 120);
        // The replayed step is already in failure while the previous retry is still finishing (409 "relance déjà en cours"): we replay as soon as it
        // is free.
        var retried = await RetryPhaseWhenFreeAsync(job.Id);
        var (done, offline) = await DriveZonesAsync(job.Id, j => j.IsFinished);
        var reboots = await AuditAsync($"action={AuditActions.NodeReboot}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(retry.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(retried.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(again.Steps.First(s => s.Index == failed.Index).State, Is.EqualTo(JobState.Error), "garde relue en échec : le redémarrage rejoué n'est pas envoyé");
            Assert.That(again.Steps.First(s => s.Index == failed.Index).Message, Does.Contain("OSD"));
            Assert.That(blocked.Items.Where(r => r.Success).Select(r => r.EntityId), Has.None.AnyOf(refused), "aucun redémarrage du serveur refusé tant que la garde ne passe pas");
            Assert.That(done.State, Is.AnyOf(JobState.Ok, JobState.Warning), Failures(done));
            Assert.That(reboots.Items.Where(r => r.Success).GroupBy(r => r.EntityId).Select(g => g.Count()), Is.All.EqualTo(1), "chaque nœud redémarré une fois");
            Assert.That(reboots.Items.Count(r => r.Success), Is.EqualTo(4));
            Assert.That(offline, Has.None.Matches<IReadOnlyCollection<string>>(set => set is not null && set.Intersect(_ZoneA).Any() && set.Intersect(_ZoneB).Any()));
        });
    }

    [Test]
    public async Task Resume_WhenInterruptedDuringAZoneReboot_ShouldNeverSendTheRebootsAgainAndWaitForTheNodes()
    {
        var dc = await SetUpZonesAsync();
        var request = new ClusterUpdateRequest { Action = ClusterMaintenanceAction.Reboot, ByZone = true, ArrivalStorages = _CephEverywhere };
        var start = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster", request, ApiFactory.Json);
        var job = (await start.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!;
        string Reboot(string node) => string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Step_Reboot, node);

        // Interrupted as soon as both reboots of the first zone are sent (its nodes are down or coming back).
        var (sent, _) = await DriveZonesAsync(job.Id, j => j.Steps.Count(s => s.State == JobState.Ok && j.Phases[s.Phase].Label.EndsWith(MaintenancePlanner.Label(MaintenanceOperations.Reboot), StringComparison.Ordinal)
                                                                              && s.Label.StartsWith(Reboot("").TrimEnd(), StringComparison.Ordinal)) == 2);
        var firstZone = sent.Steps.Where(s => s.State == JobState.Ok && s.Label.StartsWith(Reboot("").TrimEnd(), StringComparison.Ordinal)).Select(s => s.Label).ToList();
        await _Client.PostAsync($"/api/jobs/{job.Id}/cancel", null);
        var stopped = await WaitAsync(job.Id, j => j.IsFinished, seconds: 60);

        var resume = await _Client.PostAsync($"/api/datacenters/{dc.Id}/maintenance/resume/{job.Id}", null);
        var body = await resume.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        var (done, offline) = await DriveZonesAsync(job.Id, j => j.IsFinished);
        var reboots = await AuditAsync($"action={AuditActions.NodeReboot}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(firstZone, Has.Count.EqualTo(2));
            Assert.That(job.Phases.Count(p => p.Label.StartsWith("paris/", StringComparison.Ordinal)), Is.EqualTo(2), "deux zones redémarrées ensemble, chacune en une sous-tâche");
            Assert.That(JobResume.CanResume(stopped), Is.True, Failures(stopped));
            Assert.That(done.State, Is.AnyOf(JobState.Ok, JobState.Warning), Failures(done));
            Assert.That(reboots.Items.Where(r => r.Success).GroupBy(r => r.EntityId).Select(g => g.Count()), Is.All.EqualTo(1), "aucun redémarrage renvoyé à la reprise");
            Assert.That(reboots.Items.Count(r => r.Success), Is.EqualTo(4), "les quatre nœuds redémarrés une fois chacun");
            Assert.That(offline, Has.None.Matches<IReadOnlyCollection<string>>(set => set is not null && set.Intersect(_ZoneA).Any() && set.Intersect(_ZoneB).Any()));
        });
    }

    [Test]
    public async Task StartCluster_WhenAZoneVerdictIsNoLongerTheOneSeen_ShouldStartNothingAndSayTheVerdictOfNow()
    {
        // The verdict was recomputed at launch without being compared with the one shown (a zone seen as "node by node" could go
        // "together", and the reverse). Seen "together"; Ceph then refuses an OSD of zone A: nothing is started, the new verdict is stated.
        var dc = await SetUpZonesAsync();
        var request = new ClusterUpdateRequest { Action = ClusterMaintenanceAction.Reboot, ByZone = true, ArrivalStorages = _CephEverywhere };
        var planned = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster/plan", request, ApiFactory.Json);
        var seen = (await planned.Content.ReadFromJsonAsync<ApiResponse<ClusterPlanDto>>(ApiFactory.Json))!.Data!.Zones;
        var osd = (await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview")).Hosts.Single(h => h.Name == _ZoneA[0]).Osds[0].Id;
        _Factory.FakePveState.CephBusyNow = [$"osd.{osd}"];

        var refused = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster", request with { ZonesSeen = seen }, ApiFactory.Json);
        var refusal = await refused.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var audited = await AuditAsync($"action={AuditActions.RunTool}&datacenterId={dc.Id}");
        // The plan read again right after (as the wizard does on this refusal) shows the launch verdict, not an answer kept from before.
        var replanned = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster/plan", request, ApiFactory.Json);
        var now = (await replanned.Content.ReadFromJsonAsync<ApiResponse<ClusterPlanDto>>(ApiFactory.Json))!.Data!.Zones;
        // Restarted with what is shown now: it goes, zone A one server at a time.
        var start = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster", request with { ZonesSeen = now }, ApiFactory.Json);
        var started = await start.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        if (started?.Data is { } job)
        {
            await _Client.PostAsync($"/api/jobs/{job.Id}/cancel", null);
            await WaitAsync(job.Id, j => j.IsFinished, seconds: 60);
        }

        Assert.Multiple(() =>
        {
            Assert.That(seen.Select(z => z.Together), Is.EqualTo(new[] { true, true }), "vu : deux groupes « ensemble »");
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "verdict différent : refusé avant tout geste");
            Assert.That(refusal?.Error?.Message, Does.StartWith("Zone par zone : le verdict a changé")
                .And.Contain("paris/salle-a : nœud par nœud : Ceph refuse d'arrêter toute la zone paris/salle-a d'un coup").And.Contain("paris/salle-b : ensemble"));
            Assert.That(audited.Items.Where(e => !e.Success).Select(e => e.Details), Has.Some.Contains("le verdict a changé"), "refus tracé");
            Assert.That(now.Single(z => z.Name == "paris/salle-a").Together, Is.False, "le plan relu après le refus dit le repli");
            Assert.That(started?.Success, Is.True, started?.Error?.Message);
            Assert.That(started?.Data?.Phases.Count(p => p.Label.StartsWith("paris/", StringComparison.Ordinal)), Is.EqualTo(1), "seule la zone B redémarre ensemble");
        });
    }

    [Test]
    public async Task PreviewCluster_WhenZoneByZoneIsAskedAgainWithinTheKeptTime_ShouldNotAskCephAgain()
    {
        // The preview (GET, byZone) read Ceph again over SSH on each call (3 commands per zone), at the "standard" rate limit.
        var dc = await SetUpZonesAsync();
        var state = _Factory.FakePveState;
        var url = $"/api/datacenters/{dc.Id}/maintenance/cluster/preview?action=Reboot&byZone=true";
        // "Readings kept between two previews" setting at 0: nothing is kept, each preview queries Ceph.
        await SetSettingAsync(MaintenanceSettings.PreviewReuseSeconds.Key, "0");
        var before = state.CephOkToStopCalls;
        await GetAsync<ClusterUpdatePreviewDto>(url);
        var unkept = state.CephOkToStopCalls;
        await GetAsync<ClusterUpdatePreviewDto>(url);
        var unkeptAgain = state.CephOkToStopCalls;
        // Default setting (60 s): the first preview queries Ceph, the next one keeps its answer.
        await SetSettingAsync(MaintenanceSettings.PreviewReuseSeconds.Key, MaintenanceSettings.PreviewReuseSeconds.Default);
        var first = await GetAsync<ClusterUpdatePreviewDto>(url);
        var asked = state.CephOkToStopCalls;
        var second = await GetAsync<ClusterUpdatePreviewDto>(url);
        var kept = state.CephOkToStopCalls;
        var policy = typeof(Wilco.Api.Controllers.MaintenanceController).GetMethod(nameof(Wilco.Api.Controllers.MaintenanceController.PreviewClusterAsync))!
            .GetCustomAttributes(typeof(Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute), false)
            .Cast<Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute>().SingleOrDefault()?.PolicyName;

        Assert.Multiple(() =>
        {
            Assert.That(first.Zones.Select(z => z.Together), Is.EqualTo(new[] { true, true }));
            Assert.That(unkept, Is.GreaterThan(before), "Ceph interrogé pour les groupes");
            Assert.That(unkeptAgain, Is.GreaterThan(unkept), "délai à 0 : relu à chaque aperçu");
            Assert.That(asked, Is.GreaterThan(unkeptAgain), "délai remis : relu une fois");
            Assert.That(kept, Is.EqualTo(asked), "aperçu suivant dans le délai : la réponse de Ceph est gardée");
            Assert.That(second.Zones.Select(z => z.Together), Is.EqualTo(new[] { true, true }));
            Assert.That(policy, Is.EqualTo("strict"), "débit « strict », comme le plan");
        });
    }

    /// <summary>Fake cluster of 4 nodes with a QDevice (256 GB each: a zone empties in one go), arranged in two CRUSH zones of two nodes (site "paris", rooms a and b).</summary>
    private async Task<DatacenterDto> SetUpZonesAsync(Func<FakePveOptions, FakePveOptions>? variant = null, bool join = true)
    {
        var dc = await SetUpAsync(o => (variant ?? (x => x))(o with { NodeCount = 4, QDeviceHost = "10.0.0.5", NodeMemoryGb = 256 }));
        // Ceph is queried through the maintenance SSH key (without it, every group goes node by node: "not read means no").
        if (join)
            await _Factory.JoinNodesAsync(_Client, dc.Id);
        foreach (var node in _ZoneA)
            _Factory.FakePveState.CephMoveToSite(node, "paris", "salle-a");
        foreach (var node in _ZoneB)
            _Factory.FakePveState.CephMoveToSite(node, "paris", "salle-b");
        return dc;
    }

    /// <summary>"Fixed, try again" replayed while the previous retry is still finishing (409), 30 s at most.</summary>
    private async Task<HttpResponseMessage> RetryPhaseWhenFreeAsync(string id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var response = await _Client.PostAsync($"/api/jobs/{id}/retry-phase", null);
            if (response.StatusCode != HttpStatusCode.Conflict || DateTime.UtcNow > deadline)
                return response;
            await Task.Delay(150);
        }
    }

    /// <summary>Drives the job until <paramref name="until" />, recording on each pass the nodes offline together (no question ever expected).</summary>
    private async Task<(JobDto Job, IReadOnlyList<IReadOnlyCollection<string>> Offline)> DriveZonesAsync(string id, Func<JobDto, bool> until)
    {
        var offline = new List<IReadOnlyCollection<string>>();
        var deadline = DateTime.UtcNow.AddSeconds(600);
        while (DateTime.UtcNow < deadline)
        {
            var down = _ZoneA.Concat(_ZoneB).Where(_Factory.FakePveState.IsOffline).ToList();
            if (down.Count > 0)
                offline.Add(down);
            var job = await GetAsync<JobDto>($"/api/jobs/{id}");
            if (until(job))
                return (job, offline);
            Assert.That(job.IsFinished, Is.False, $"job fini avant : {Failures(job)}");
            Assert.That(job.Steps.Where(s => s is { State: JobState.Waiting, Manual: not null }).Select(s => $"{s.Label} : {s.Manual!.Instruction}"), Is.Empty, "question inattendue");
            await Task.Delay(150);
        }

        var last = await GetAsync<JobDto>($"/api/jobs/{id}");
        Assert.Fail($"Le job {id} n'est pas arrivé à temps : " + string.Join(" | ", last.Phases.Select(p => $"{p.Label}={p.State}")) + " ; " + Failures(last));
        throw new InvalidOperationException("inaccessible");
    }
}
