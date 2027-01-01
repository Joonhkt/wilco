using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using static Wilco.Api.Tests.Integration.RelocationIntegrationTests;

namespace Wilco.Api.Tests.Integration;

/// <summary>Moving a VM never loses data: backup of a resume, disks left out of the backup, two moves at once, copy that is not one.</summary>
[TestFixture]
public sealed class RelocationLossIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();
    private static readonly RelocationNicChoice[] _Nics = [new() { VmId = VmId, Key = "net0", Network = "vnet40", Ip = "172.22.40.21" }];

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Answer_WhenTheOriginalWorkedSinceTheFailedRestore_ShouldBackItUpAgain()
    {
        var (factory, client, paris, lyon) = await ThroughPbsAsync();
        var job = await StoppedOnRestoreAsync(factory, client, paris, lyon);
        // Original changed since its backup, half-done copy cleaned up by hand.
        await ConfigureAsync(factory.CreateFakePveClient(), "memory", "4096");
        factory.FakePve2State.Forget(VmId);

        var answered = await client.PostAsJsonAsync($"/api/relocations/job/{job.Id}/steps/0/answer", new RelocationAnswerRequest { Resume = true }, ApiFactory.Json);
        Assert.That(answered.IsSuccessStatusCode, Is.True, await answered.Content.ReadAsStringAsync());
        var finished = await client.PollJobAsync(job.Id, 60, j => j.IsFinished);

        Assert.That(finished.State, Is.EqualTo(JobState.Ok), Steps(finished));
        Assert.That((await GuestAsync(factory.CreateFakePve2Client(), VmId)).Config["memory"], Is.EqualTo("4096"));
    }

    [Test]
    public async Task Answer_WhenTheOriginalRanSinceItsWholeCopy_ShouldRefuseToFinishAndToDeleteIt()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeTwoFakePvesAsync(o => o with { PbsNamespace = "commun" },
            o => o with { PbsNamespace = "commun", DeniedPrivileges = [RelocationRulesPrivilege, "VM.Config.Cloudinit"] });
        var client = factory.CreateClient();
        await PrepareAsync(factory);
        var (paris, lyon) = await DatacentersAsync(client);
        // The copy arrives whole, then its new address is refused.
        var job = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon))).Id);
        Assert.That(job.IsWaiting, Is.True, Steps(job));
        Assert.That(await DeleteRefusalAsync(client, lyon), Is.EqualTo(Moving(lyon)), "a whole copy stays as long as the move is open");
        using var pve = factory.CreateFakePveClient();
        foreach (var (action, status) in new[] { ("start", "running"), ("stop", "stopped") })
        {
            var node = (await GuestAsync(pve, VmId)).Node;
            Assert.That((await pve.PostAsync($"api2/json/nodes/{node}/qemu/{VmId}/status/{action}", null)).IsSuccessStatusCode, Is.True, action);
            for (var i = 0; i < 100 && (await GuestAsync(pve, VmId)).Status != status; i++)
                await Task.Delay(100);
        }

        await client.PostAsJsonAsync($"/api/relocations/job/{job.Id}/steps/0/answer", new RelocationAnswerRequest { Resume = true }, ApiFactory.Json);
        var finished = await client.PollJobAsync(job.Id, 60, j => j.IsFinished);
        var row = (await client.GetDataAsync<IReadOnlyList<RelocationDto>>($"/api/relocations/job/{job.Id}")).Single();
        var delete = await client.PostAsJsonAsync("/api/relocations/delete-kept", new RelocationIdsRequest { Ids = [row.Id] }, ApiFactory.Json);

        Assert.That(finished.State, Is.Not.EqualTo(JobState.Ok), Steps(finished));
        Assert.That(row.Reason, Does.Contain($"db-01 a tourné à {paris.Name} depuis sa copie"));
        Assert.That(delete.IsSuccessStatusCode, Is.False);
        Assert.That(factory.FakePveState.GuestExists(VmId), Is.True);
        Assert.That((await GuestAsync(factory.CreateFakePve2Client(), VmId)).Status, Is.EqualTo("stopped"), "the copy is not started");
    }

    [Test]
    public async Task Delete_WhenTheMoveWaitsAfterAFailedCopy_ShouldOnlyLetGoOfWhatItLeftOnArrival()
    {
        var (factory, client, paris, lyon) = await ThroughPbsAsync();
        var job = await StoppedOnRestoreAsync(factory, client, paris, lyon);
        factory.FakePve2State.SetLock(VmId, null);
        factory.Services.GetRequiredService<Wilco.Api.Services.IInventoryService>().Invalidate(lyon.Id);

        var original = await DeleteRefusalAsync(client, paris);
        using var refused = await client.PostAsJsonAsync("/api/guests/delete", Delete(paris), ApiFactory.Json);
        var deleted = await client.PollJobAsync((await client.PostDataAsync<JobDto>("/api/guests/delete", Delete(lyon))).Id, 60, j => j.IsFinished);

        Assert.That(original, Is.EqualTo(Moving(lyon)));
        Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), await refused.Content.ReadAsStringAsync());
        Assert.That(deleted.State, Is.EqualTo(JobState.Ok), Steps(deleted));
        Assert.That(factory.FakePve2State.GuestExists(VmId), Is.False);
        Assert.That(factory.FakePveState.GuestExists(VmId), Is.True);

        // The number is free again: the move goes to its end.
        using var answered = await client.PostAsJsonAsync($"/api/relocations/job/{job.Id}/steps/0/answer", new RelocationAnswerRequest { Resume = true }, ApiFactory.Json);
        Assert.That(answered.IsSuccessStatusCode, Is.True, await answered.Content.ReadAsStringAsync());
        var finished = await client.PollJobAsync(job.Id, 60, j => j.IsFinished);
        Assert.That(finished.State, Is.EqualTo(JobState.Ok), Steps(finished));
    }

    [Test]
    public async Task DeleteKept_WhenTheOriginalRanInTheSecondOfItsComparison_ShouldRefuse()
    {
        var (factory, client, row) = await MovedAsync();
        var node = (await GuestAsync(factory.CreateFakePveClient(), VmId)).Node;
        var second = AfterTheMove();
        foreach (var run in new[] { "qmstart", "qmrollback" })
        {
            factory.FakePveState.History(node, run, VmId, "root@pam", second, TimeSpan.FromSeconds(1), "OK");
            using var refused = await DeleteKeptAsync(factory, client, row, second.AddMilliseconds(900));

            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), run);
            Assert.That(await refused.Content.ReadAsStringAsync(), Does.Contain("Rien n'a été supprimé"), run);
            Assert.That(factory.FakePveState.GuestExists(VmId), Is.True, run);
            second = second.AddSeconds(10);
        }

        // Both ran before this comparison: nothing is missing from the copy.
        using var deleted = await DeleteKeptAsync(factory, client, row, second);
        Assert.That(deleted.IsSuccessStatusCode, Is.True, await deleted.Content.ReadAsStringAsync());
    }

    [Test]
    public async Task DeleteKept_WhenTheCopyRanInTheSecondOfItsReturn_ShouldDeleteIt()
    {
        var (factory, client, row) = await MovedAsync();
        var back = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations/return", new RelocationIdsRequest { Ids = [row.Id] })).Id);
        Assert.That(back.State, Is.EqualTo(JobState.Ok), Steps(back));
        var node = (await GuestAsync(factory.CreateFakePve2Client(), VmId)).Node;
        var second = AfterTheMove();
        factory.FakePve2State.History(node, "qmstart", VmId, "root@pam", second, TimeSpan.FromSeconds(1), "OK");

        // The copy ran until "Back" stopped it: that second is not a run since.
        using var deleted = await DeleteKeptAsync(factory, client, row, second.AddMilliseconds(900));

        Assert.That(deleted.IsSuccessStatusCode, Is.True, await deleted.Content.ReadAsStringAsync());
    }

    [Test]
    public async Task Relocate_WhenADiskIsLeftOutOfTheBackup_ShouldRefuseThePbsNamingIt()
    {
        var (factory, client, paris, lyon) = await ThroughPbsAsync();
        await ConfigureAsync(factory.CreateFakePveClient(), "scsi1", "ceph-vm:4,backup=0");

        var response = await client.PostAsJsonAsync("/api/relocations", Request(paris, lyon), ApiFactory.Json);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("scsi1"));
    }

    [Test]
    public async Task Relocate_WhenTheVmIsAlreadyMoving_ShouldRefuseTheSecondMove()
    {
        var (factory, client, paris, lyon) = await ThroughPbsAsync();
        await StoppedOnRestoreAsync(factory, client, paris, lyon);

        var second = await client.PostAsJsonAsync("/api/relocations", Request(paris, lyon) with { VmIds = [new RelocationVmIdChoice { VmId = VmId, TargetVmId = 4399 }] },
            ApiFactory.Json);

        Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), await second.Content.ReadAsStringAsync());
    }

    [Test]
    public async Task DeleteKept_WhenAVmOfTheSameNameIsNotTheCopy_ShouldKeepTheOriginal()
    {
        var factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await factory.InitializeTwoFakePvesAsync();
        var client = factory.CreateClient();
        await PrepareAsync(factory, start: false);
        var (paris, lyon) = await DatacentersAsync(client);
        await SshAsync(client, paris.Id);
        var moved = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon))).Id);
        Assert.That(moved.State, Is.EqualTo(JobState.Ok), Steps(moved));
        var row = (await client.GetDataAsync<IReadOnlyList<RelocationDto>>($"/api/relocations/job/{moved.Id}")).Single();
        // Same number, same name, another network card: another VM.
        await ConfigureAsync(factory.CreateFakePve2Client(), "net0", "virtio=BC:24:11:FF:00:99,bridge=vnet40");
        factory.Services.GetRequiredService<Wilco.Api.Services.IInventoryService>().Invalidate(lyon.Id);

        var delete = await client.PostAsJsonAsync("/api/relocations/delete-kept", new RelocationIdsRequest { Ids = [row.Id] }, ApiFactory.Json);

        Assert.That(delete.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), await delete.Content.ReadAsStringAsync());
        Assert.That(factory.FakePveState.GuestExists(VmId), Is.True);
    }

    /// <summary>A move through the PBS that reached its end.</summary>
    private async Task<(ApiFactory Factory, HttpClient Client, RelocationDto Row)> MovedAsync()
    {
        var (factory, client, paris, lyon) = await ThroughPbsAsync();
        var job = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon))).Id);
        Assert.That(job.State, Is.EqualTo(JobState.Ok), Steps(job));
        return (factory, client, (await client.GetDataAsync<IReadOnlyList<RelocationDto>>($"/api/relocations/job/{job.Id}")).Single());
    }

    /// <summary>A whole second that no task of the move can share: the tests write their times, they never measure them.</summary>
    private static DateTimeOffset AfterTheMove() => DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30);

    /// <summary>"Delete the kept VM", kept since this time.</summary>
    private static async Task<HttpResponseMessage> DeleteKeptAsync(ApiFactory factory, HttpClient client, RelocationDto row, DateTimeOffset kept)
    {
        await factory.Services.GetRequiredService<IRelocationStore>().UpdateAsync(row.Id, r => r.FinishedAt = kept, CancellationToken.None);
        return await client.PostAsJsonAsync("/api/relocations/delete-kept", new RelocationIdsRequest { Ids = [row.Id] }, ApiFactory.Json);
    }

    /// <summary>Two clusters without a direct link, sharing a PBS; the VM runs in Paris.</summary>
    private async Task<(ApiFactory Factory, HttpClient Client, DatacenterDto Paris, DatacenterDto Lyon)> ThroughPbsAsync()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeTwoFakePvesAsync(o => o with { PbsNamespace = "commun" },
            o => o with { PbsNamespace = "commun", DeniedPrivileges = [RelocationRulesPrivilege] });
        var client = factory.CreateClient();
        await PrepareAsync(factory);
        var (paris, lyon) = await DatacentersAsync(client);
        return (factory, client, paris, lyon);
    }

    /// <summary>Move whose restore fails halfway: the job waits for "Resume" or "Leave".</summary>
    private static async Task<JobDto> StoppedOnRestoreAsync(ApiFactory factory, HttpClient client, DatacenterDto paris, DatacenterDto lyon)
    {
        factory.FakePve2State.FailNextRestoreHalfway();
        var job = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon))).Id);
        Assert.That(job.IsWaiting, Is.True, Steps(job));
        return job;
    }

    internal static GuestDeleteRequest Delete(DatacenterDto datacenter) => new()
    {
        Targets = [new GuestTarget { DatacenterId = datacenter.Id, VmId = VmId }], Confirm = "db-01", StopFirst = true, ForceStop = true
    };

    /// <summary>Why the deletion window refuses the VM of this datacenter; null: it does not.</summary>
    internal static async Task<string?> DeleteRefusalAsync(HttpClient client, DatacenterDto datacenter) =>
        (await client.PostDataAsync<GuestDeletePlanDto>("/api/guests/delete-plan", Delete(datacenter))).Guests.Single().Refusal;

    internal static string Moving(DatacenterDto lyon) => string.Format(CultureInfo.CurrentCulture, Messages.Relocation_Error_AlreadyMoving, "db-01", lyon.Name);

    private static RelocateRequest Request(DatacenterDto paris, DatacenterDto lyon) => new()
    {
        Targets = [new GuestTarget { DatacenterId = paris.Id, VmId = VmId }], DestinationId = lyon.Id, Storage = "ceph-vm", Nics = _Nics
    };

    private static async Task ConfigureAsync(HttpClient pve, string key, string value)
    {
        using (pve)
        {
            var guest = await GuestAsync(pve, VmId);
            var response = await pve.PutAsync($"api2/json/nodes/{guest.Node}/qemu/{VmId.ToString(CultureInfo.InvariantCulture)}/config",
                new FormUrlEncodedContent(new Dictionary<string, string> { [key] = value }));
            Assert.That(response.IsSuccessStatusCode, Is.True, await response.Content.ReadAsStringAsync());
        }
    }

    private static string Steps(JobDto job) => string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}"));
}
