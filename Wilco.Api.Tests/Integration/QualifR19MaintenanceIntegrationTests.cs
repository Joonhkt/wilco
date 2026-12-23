using System.Globalization;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Qualification R19 (V16A breakage): maintenance of a node (evacuation, shutdown, reboot, return), the VM to shut down refuses and the
///     question is displayed; during the question, its number is destroyed then recreated stopped under the same name (less than 60 s after the
///     shutdown note). The return never powers on the new machine: the gate taken at plan time is passed again before the start
///     (qmdestroy/qmcreate in the history), the step says so as a warning. Control: without recreation, the VM shut down is powered back on,
///     step green. Real clock (×1), like the proof.
/// </summary>
[TestFixture]
public sealed class QualifR19MaintenanceIntegrationTests
{
    [TestCase(true)]
    [TestCase(false)]
    public async Task Return_WhenTheVmidIsRecreatedDuringTheStopQuestion_ShouldNeverStartTheNewMachine(bool recreate)
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(o => o with { CephFlags = [], CephRecovery = TimeSpan.Zero, NodeCount = 5, Seed = 2 });
        await using var api = factory.WithClock(new ScalableTimeProvider { Speed = 1 });
        using var client = api.CreateClient();
        using var pve = factory.CreateFakePveClient();
        (await client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" }, ApiFactory.Json)).Dispose();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);

        var vm = (await client.GetDataAsync<DashboardDto>($"/api/dashboard?datacenterId={dc.Id}")).Guests.First(g => g is { IsRunning: true, Type: GuestType.Qemu });
        var vmId = vm.VmId.ToString(CultureInfo.InvariantCulture);
        var path = $"api2/json/nodes/{vm.Node}/qemu/{vmId}";
        factory.FakePveState.FailPower(vm.VmId, shutdowns: 2, stops: 1);
        var started = (await (await client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{vm.Node}", new MaintenanceRequest
        {
            Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot | MaintenanceOperations.Return, Reboot = MaintenanceRebootMode.Always,
            NonMigratable = MaintenanceNonMigratable.Shutdown, ShutdownVmIds = [vm.VmId]
        }, ApiFactory.Json)).Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(started.Success, Is.True, started.Error?.Message);
        var job = started.Data!.Id;

        // Each question gets "Retry" (gate: lifted); on the first one about the VM, its number is first destroyed then recreated stopped.
        var answered = new HashSet<int>();
        var deadline = DateTime.UtcNow.AddSeconds(300);
        JobDto now;
        while (true)
        {
            now = await client.WaitJobAsync(job, Math.Max(5, (int)(deadline - DateTime.UtcNow).TotalSeconds),
                j => j.IsFinished || j.Steps.Any(s => s is { State: JobState.Waiting, Manual: not null } && !answered.Contains(s.Index)));
            if (now.IsFinished || DateTime.UtcNow > deadline)
                break;
            var asked = now.Steps.First(s => s is { State: JobState.Waiting, Manual: not null } && !answered.Contains(s.Index));
            answered.Add(asked.Index);
            if (recreate && answered.Count == 1 && asked.Label.Contains(vmId, StringComparison.Ordinal))
                await RecreateStoppedAsync(pve, vm, path, vmId);
            (await client.PostAsJsonAsync($"/api/jobs/{job}/steps/{asked.Index}/manual",
                new JobManualRequest { Resolution = JobManualResolution.Done, Choice = asked.Manual!.Gate ? null : GuestStopRules.Retry }, ApiFactory.Json)).Dispose();
        }

        var status = await pve.GetStringAsync($"{path}/status/current");
        var restart = now.Steps.SingleOrDefault(s => s.Label == string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_Restart, vm.Name, vm.VmId));
        var steps = string.Join("\n", now.Steps.Select(s => $"[{s.Index}] {s.State} {s.Label} | {s.Message}"));
        var notOurs = string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_RestartNotOurs, vm.Name, vm.VmId, "").TrimEnd();
        Assert.Multiple(() =>
        {
            Assert.That(now.IsFinished, Is.True, steps);
            Assert.That(restart, Is.Not.Null, steps);
            Assert.That(now.Steps.Where(s => s.State == JobState.Error), Is.Empty, steps);
            if (recreate)
            {
                Assert.That(status, Does.Contain("\"stopped\""), $"machine recréée laissée arrêtée, jamais rallumée par le retour\n{steps}");
                Assert.That(restart?.State, Is.EqualTo(JobState.Warning), steps);
                Assert.That(restart?.Message ?? "", Does.StartWith(notOurs), steps);
            }
            else
            {
                Assert.That(status, Does.Contain("\"running\""), $"VM inchangée rallumée\n{steps}");
                Assert.That(restart?.State, Is.EqualTo(JobState.Ok), steps);
            }
        });
    }

    /// <summary>Number destroyed then recreated stopped under the same name (qmdestroy, qmcreate), as an admin would during the question.</summary>
    private static async Task RecreateStoppedAsync(HttpClient pve, GuestSummary vm, string path, string vmId)
    {
        for (var i = 0; i < 6 && !(await pve.GetStringAsync($"{path}/status/current")).Contains("\"stopped\"", StringComparison.Ordinal); i++)
        {
            (await pve.PostAsync($"{path}/status/stop", null)).Dispose();
            await Task.Delay(700);
        }

        (await pve.DeleteAsync(path)).Dispose();
        for (var i = 0; i < 160; i++)
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["vmid"] = vmId, ["name"] = vm.Name, ["memory"] = "512", ["net0"] = "virtio,bridge=vmbr0", ["start"] = "0"
            });
            using var created = await pve.PostAsync($"api2/json/nodes/{vm.Node}/qemu", form);
            if (created.IsSuccessStatusCode)
                return;
            await Task.Delay(500);
        }

        Assert.Fail($"n° {vmId} non recréé");
    }
}
