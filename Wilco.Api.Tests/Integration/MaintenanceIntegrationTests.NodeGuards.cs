using System.Net;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Protections of "Zone by zone": the maintenance of a single node receives the protections given to the group. Ceph is never believed
///     absent just because the job's checks could read nothing, and a replayed reboot reads its guard again.
/// </summary>
public sealed partial class MaintenanceIntegrationTests
{
    [Test]
    public async Task Start_WhenTheChecksCannotReadTheClusterAndAnAdminContinues_ShouldStillSetNooutAndKeepTheCephGuards()
    {
        var dc = await SetUpAsync(o => o);
        var state = _Factory.FakePveState;
        // As soon as the launch reading is over (its last read of the cluster: the HA shutdown policy), the cluster state can no longer be read:
        // the reading of the job's checks fails, the rest is suspended.
        state.UnreadableThen = "/cluster/status";
        state.UnreadableAfter = "/cluster/options";
        var job = await StartAsync(dc.Id, new MaintenanceRequest { Operations = MaintenanceOperations.Prepare });
        var suspended = await WaitAsync(job.Id, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision));

        // Cluster readable again, "Continue anyway": the maintenance knows Ceph from the launch reading.
        state.UnreadablePath = null;
        var decision = await _Client.PostAsync($"/api/jobs/{job.Id}/continue", null);
        var done = await WaitAsync(job.Id, j => j.IsFinished);

        var noout = done.Steps.Where(s => s.Label == Messages.Maintenance_Step_NooutSet).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(suspended.Phases.FirstOrDefault(p => p.AwaitingDecision)?.Label, Is.EqualTo(Messages.Maintenance_Op_Checks), Failures(suspended));
            Assert.That(JobPhases.StepsOf(suspended, 0).Select(s => s.Label),
                Is.EqualTo(new[] { string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.SousTaches_PlanFailed, Messages.Maintenance_Op_Checks) }),
                "les vérifications du job n'ont rien pu lire");
            Assert.That(decision.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(noout.Select(s => s.Message), Is.EqualTo(new[] { Messages.Maintenance_NooutSet }), "jamais « pas de Ceph » : noout est posé");
            Assert.That(done.Steps.Select(s => s.Message), Has.Some.EqualTo(Messages.Maintenance_NooutUnset), "puis retiré par « Contrôler »");
            Assert.That(done.Steps.Select(s => s.Label), Has.Some.EqualTo(Messages.Maintenance_Step_CephHealthy), "« Ceph sain » n'est pas sauté");
        });
    }

    [Test]
    public async Task RetryPhase_WhenTheRebootOfANodeWasNotSent_ShouldReadTheGuardAgainBeforeSendingIt()
    {
        // As for a group, "Fixed, try again" replayed the failed reboot of a single node without reading
        // its quorum / Ceph guard again, passed long before.
        var dc = await SetUpAsync(o => o);
        await SetGuardAsync(maxWaitSeconds: 3);
        var state = _Factory.FakePveState;
        state.PowerRefused.Add(Node);
        var job = await StartRebootAsync(dc.Id);
        var suspended = await WaitAsync(job.Id, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision), seconds: 120 * ApiFactory.SlowMachineFactor);
        var failed = suspended.Steps.Single(s => s.State == JobState.Error);

        // The refusal is lifted, but an OSD went down in the meantime: the guard read again waits, then refuses; the reboot is not sent.
        state.PowerRefused.Clear();
        state.SetCephIncident(FakeCephIncident.OneOsdDown);
        var retry = await _Client.PostAsync($"/api/jobs/{job.Id}/retry-phase", null);
        // Retry finished as the screen sees it (banner buttons given back): no step of the subtask left "to run", "running" or
        // "pending" (the steps held back by the guard go back to "not started" after its failure).
        var again = await WaitAsync(job.Id, j => j.IsFinished || j.Steps.First(s => s.Index == failed.Index) is { State: JobState.Ok or JobState.Warning }
                                                 || (j.Phases.Any(p => p.AwaitingDecision) && j.Steps.First(s => s.Index == failed.Index) is { State: JobState.Error, Message: var m }
                                                     && m != failed.Message
                                                     && !j.Steps.Any(s => s.Phase == failed.Phase && s.State is JobState.Pending or JobState.Running or JobState.Waiting)),
            seconds: 120 * ApiFactory.SlowMachineFactor);
        var blocked = await AuditAsync($"action={AuditActions.NodeReboot}&datacenterId={dc.Id}");

        // Ceph restored: replayed again, the guard read again passes and the node reboots, once.
        state.SetCephIncident();
        await SetGuardAsync(maxWaitSeconds: 120);
        var resumed = await _Client.PostAsync($"/api/jobs/{job.Id}/retry-phase", null);
        var done = await WaitAsync(job.Id, j => j.IsFinished, seconds: 150 * ApiFactory.SlowMachineFactor);
        var reboots = await AuditAsync($"action={AuditActions.NodeReboot}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(failed.Label, Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Step_Reboot, Node)), Failures(suspended));
            Assert.That(retry.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(resumed.StatusCode, Is.EqualTo(HttpStatusCode.OK), "relance acceptée dès que le bandeau revient");
            Assert.That(again.Steps.First(s => s.Index == failed.Index).State, Is.EqualTo(JobState.Error), "garde relue en échec : le redémarrage rejoué n'est pas envoyé");
            Assert.That(again.Steps.First(s => s.Index == failed.Index).Message, Does.Contain("OSD"));
            Assert.That(blocked.Items.Where(r => r.Success), Is.Empty, "aucun redémarrage tant que la garde ne passe pas");
            Assert.That(done.State, Is.AnyOf(JobState.Ok, JobState.Warning), Failures(done));
            Assert.That(reboots.Items.Count(r => r.Success), Is.EqualTo(1), "redémarré une fois, la garde repassée");
        });
    }
}
