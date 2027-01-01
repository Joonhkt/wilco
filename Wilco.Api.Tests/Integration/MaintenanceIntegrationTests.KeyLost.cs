using System.Globalization;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>API key revoked or renewed while the maintenance it started waits for the update by hand: noout is set, the node is in HA maintenance.</summary>
public sealed partial class MaintenanceIntegrationTests
{
    [Test]
    public async Task Maintenance_WhenItsKeyIsRevokedHalfway_ShouldNotRebootButRemoveNooutAndLeaveHaMaintenance()
    {
        var dc = await SetUpAsync();
        var before = await NodeAsync(dc.Id);
        var (job, key) = await StartByKeyAsync(dc.Id);

        var revoked = await _Client.DeleteAsync($"/api/me/tokens/{key}");
        var done = await ToTheEndAsync(job.Id);

        var after = await NodeAsync(dc.Id);
        var flags = await AuditAsync($"action={AuditActions.CephFlag}&datacenterId={dc.Id}");
        Assert.Multiple(() =>
        {
            Assert.That(revoked.IsSuccessStatusCode, Is.True);
            Assert.That(done.Steps.Any(s => s.State == JobState.Error && s.Message?.Contains("révoquée", StringComparison.Ordinal) == true), Is.True, "la suite est refusée");
            Assert.That(after.UptimeSeconds, Is.GreaterThanOrEqualTo(before.UptimeSeconds), "nœud jamais redémarré");
            Assert.That(flags.Items.Where(e => e.Success).Select(e => e.Details!.Split(" (clé")[0]), Is.EquivalentTo(new[] { $"noout = 1 ({Node})", $"noout = 0 ({Node})" }), Failures(done));
            Assert.That(HaExit(done) is { State: JobState.Ok, Manual: null }, Is.True, Failures(done));
        });
    }

    [Test]
    public async Task Maintenance_WhenItsKeyIsRenewedHalfway_ShouldGoToItsEnd()
    {
        var dc = await SetUpAsync();
        var before = await NodeAsync(dc.Id);
        var (job, key) = await StartByKeyAsync(dc.Id);

        var renewed = await _Client.PostAsync($"/api/me/tokens/{key}/renew", null);
        var done = await ToTheEndAsync(job.Id);

        var after = await NodeAsync(dc.Id);
        Assert.Multiple(() =>
        {
            Assert.That(renewed.IsSuccessStatusCode, Is.True);
            Assert.That(done.Steps.Where(s => s.State == JobState.Error), Is.Empty, Failures(done));
            Assert.That(after.UptimeSeconds, Is.LessThan(before.UptimeSeconds), "nœud redémarré");
        });
    }

    /// <summary>Full maintenance started by a new API key, brought to the update by hand; returns the job and the number of the key.</summary>
    private async Task<(JobDto Job, long Key)> StartByKeyAsync(string dcId)
    {
        // With the maintenance SSH key: wilco enters and leaves HA maintenance itself.
        await _Client.PostAsync("/api/node-ssh/key", null);
        Assert.That((await PostAsync<NodeSshTestDto>($"/api/node-ssh/test/{dcId}/{Node}")).Success, Is.True);
        var created = await (await _Client.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = "nuit-" + Guid.NewGuid().ToString("N")[..6], Days = 1 }, ApiFactory.Json))
            .Content.ReadFromJsonAsync<ApiResponse<ApiTokenCreatedDto>>(ApiFactory.Json);
        Assert.That(created?.Success, Is.True, created?.Error?.Message);
        var key = created!.Data!.Info.Id;
        var user = new AppUser(DevAuthenticationHandler.PrincipalId("tester@example.com"), "tester@example.com", [UserRoles.DevOps], null, null) { TokenId = key };
        JobDto job;
        await using (var scope = _Api.Services.CreateAsyncScope())
            job = await scope.ServiceProvider.GetRequiredService<IMaintenanceService>().StartAsync(dcId, Node,
                new MaintenanceRequest { UpdateMode = MaintenanceUpdateMode.Manual, Reboot = MaintenanceRebootMode.Always }, user, CancellationToken.None);
        await WaitAsync(job.Id, j => j.Steps.Any(ByHand));
        return (job, key);
    }

    private static bool ByHand(JobStepDto step) => step is { State: JobState.Waiting, Manual.Command: "apt update && apt full-upgrade" };

    private static JobStepDto? HaExit(JobDto job) =>
        job.Steps.SingleOrDefault(s => s.Label == string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_HaDisable, Node));

    /// <summary>To the end of the job: manual actions done, and "continue" after a subtask that failed.</summary>
    private async Task<JobDto> ToTheEndAsync(string id)
    {
        while (true)
        {
            var job = await WaitAsync(id, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision) || j.Steps.Any(s => s is { State: JobState.Waiting, Manual: not null }), 150);
            if (job.IsFinished)
                return job;
            if (job.Steps.FirstOrDefault(s => s is { State: JobState.Waiting, Manual: not null }) is { } step)
                await ResolveAsync(id, step.Index, JobManualResolution.Done);
            else
                await _Client.PostAsync($"/api/jobs/{id}/continue", null);
            await Task.Delay(200);
        }
    }
}
