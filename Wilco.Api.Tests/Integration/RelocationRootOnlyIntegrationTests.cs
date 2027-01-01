using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Wilco.FakePve;
using static Wilco.Api.Tests.Integration.RelocationIntegrationTests;

namespace Wilco.Api.Tests.Integration;

/// <summary>Options that Proxmox keeps to root@pam: named by the plan, refused at the launch and at "Resume", before anything is sent.</summary>
[TestFixture]
public sealed class RelocationRootOnlyIntegrationTests
{
    private const int ContainerId = 200;
    // Its number is taken in Lyon.
    private const int ArrivalId = 4322;
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Relocate_WhenDirectAndTheVmHasRootOnlyOptions_ShouldNameThemAndSendNothing()
    {
        var (factory, client, paris, lyon) = await StartAsync(direct: true);
        var guest = factory.FakePveState.Guest(VmId)!;
        (guest.Config["args"], guest.Config["serial0"], guest.Config["serial1"]) = ("-device foo", "socket", "/dev/ttyS0");
        // Removed at the next start only: the VM that runs still has it, and Proxmox copies that one.
        guest.Pending["args"] = null;
        var before = Tasks(factory, VmId);

        var refusal = await RefusalAsync(client, paris, lyon, VmId, RelocationMode.Direct);
        using var launched = await client.PostAsJsonAsync("/api/relocations", Request(paris, lyon, VmId), ApiFactory.Json);

        Assert.That(refusal, Does.Contain("args").And.Contain("serial1").And.Not.Contain("serial0"));
        Assert.That(launched.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(await launched.Content.ReadAsStringAsync(), Does.Contain("args").And.Contain("serial1"));
        Assert.That(Tasks(factory, VmId), Is.EqualTo(before), "neither copy, nor stop");
        Assert.That((guest.Status, guest.Lock), Is.EqualTo(("running", (string?)null)));
    }

    [Test]
    public async Task Plan_WhenTheOptionOnlyWaitsForTheNextStartOrIsRestored_ShouldNotRefuse()
    {
        var (factory, client, paris, lyon) = await StartAsync(direct: true);
        factory.FakePveState.Guest(VmId)!.Pending["args"] = "-device foo";
        Assert.That(await RefusalAsync(client, paris, lyon, VmId, RelocationMode.Direct), Is.Null, "left behind by Proxmox");
        Assert.That((await PlanAsync(client, paris, lyon, VmId)).Guests.Single().PendingLeft, Is.EqualTo(new[] { "args" }), "named, never lost without a word");

        (factory, client, paris, lyon) = await StartAsync(direct: false);
        factory.FakePveState.Guest(VmId)!.Config["args"] = "-device foo";
        Assert.That(await RefusalAsync(client, paris, lyon, VmId, RelocationMode.Pbs), Is.Null, "a restore takes it back");
    }

    [Test]
    public async Task Relocate_WhenThroughThePbsAndTheContainerHasRawLines_ShouldNameThemAndSendNothing()
    {
        var (factory, client, paris, lyon) = await StartAsync(direct: false);
        var container = Container(factory);
        container.RawLxc.Add(["lxc.mount.entry", "/dev/dri dev/dri none bind,optional,create=dir"]);
        var before = Tasks(factory, container.VmId);

        var refusal = await RefusalAsync(client, paris, lyon, container.VmId, RelocationMode.Pbs);
        using var launched = await client.PostAsJsonAsync("/api/relocations", Request(paris, lyon, container.VmId), ApiFactory.Json);

        Assert.That(refusal, Does.Contain("lxc.*"));
        Assert.That(launched.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(await launched.Content.ReadAsStringAsync(), Does.Contain("lxc.*"));
        Assert.That(Tasks(factory, container.VmId), Is.EqualTo(before), "neither stop, nor backup");
        Assert.That(container.Status, Is.EqualTo("running"));
    }

    [Test]
    public async Task Answer_WhenTheOptionWasAddedSinceTheLaunch_ShouldRefuseBeforeStoppingTheContainer()
    {
        var (factory, client, paris, lyon) = await StartAsync(direct: false);
        var container = Container(factory);
        factory.FakePve2State.FailNextRestoreHalfway();
        var job = await WaitForJobAsync(client, (await client.PostDataAsync<JobDto>("/api/relocations", Request(paris, lyon, container.VmId))).Id);
        Assert.That(job.IsWaiting, Is.True, Steps(job));
        factory.FakePve2State.Forget(ArrivalId);
        container.RawLxc.Add(["lxc.apparmor.profile", "unconfined"]);
        var backups = Backups();

        using var answered = await client.PostAsJsonAsync($"/api/relocations/job/{job.Id}/steps/0/answer", new RelocationAnswerRequest { Resume = true }, ApiFactory.Json);
        Assert.That(answered.IsSuccessStatusCode, Is.True, await answered.Content.ReadAsStringAsync());
        var finished = await client.PollJobAsync(job.Id, 60, j => j.IsFinished);

        Assert.That(finished.State, Is.Not.EqualTo(JobState.Ok));
        Assert.That(Steps(finished), Does.Contain("lxc.*"));
        Assert.That(Backups(), Is.EqualTo(backups), "no other backup");

        int Backups() => factory.FakePveState.Tasks(null, container.VmId, 1000, "vzdump").Count;
    }

    /// <summary>Two clusters, with the direct link or only a shared PBS; the VM runs in Paris.</summary>
    private async Task<(ApiFactory Factory, HttpClient Client, DatacenterDto Paris, DatacenterDto Lyon)> StartAsync(bool direct)
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeTwoFakePvesAsync(o => o with { PbsNamespace = "commun" },
            o => o with { PbsNamespace = "commun", DeniedPrivileges = direct ? [] : [RelocationRulesPrivilege] });
        var client = factory.CreateClient();
        await PrepareAsync(factory);
        var (paris, lyon) = await DatacentersAsync(client);
        return (factory, client, paris, lyon);
    }

    /// <summary>A running container of Paris, without network card.</summary>
    private static FakeGuest Container(ApiFactory factory)
    {
        var container = factory.FakePveState.Guest(ContainerId)!;
        container.Config.Remove("net0");
        return container;
    }

    private static async Task<string?> RefusalAsync(HttpClient client, DatacenterDto paris, DatacenterDto lyon, int vmId, RelocationMode mode)
    {
        var plan = await PlanAsync(client, paris, lyon, vmId);
        Assert.That(plan.Mode, Is.EqualTo(mode));
        return plan.Guests.Single().Refusal;
    }

    private static Task<RelocationPlanDto> PlanAsync(HttpClient client, DatacenterDto paris, DatacenterDto lyon, int vmId) =>
        client.PostDataAsync<RelocationPlanDto>("/api/relocations/plan",
            new RelocationPlanRequest { Targets = Request(paris, lyon, vmId).Targets, DestinationId = lyon.Id });

    private static List<string> Tasks(ApiFactory factory, int vmId) => [.. factory.FakePveState.Tasks(null, vmId, 1000).Select(t => (string)t["upid"]!)];

    private static RelocateRequest Request(DatacenterDto paris, DatacenterDto lyon, int vmId) => new()
    {
        Targets = [new GuestTarget { DatacenterId = paris.Id, VmId = vmId }], DestinationId = lyon.Id, Storage = vmId == VmId ? "ceph-vm" : null,
        Nics = vmId == VmId ? [new RelocationNicChoice { VmId = VmId, Key = "net0", Network = "vnet40", Ip = "172.22.40.21" }] : [],
        VmIds = [new RelocationVmIdChoice { VmId = vmId, TargetVmId = vmId == VmId ? VmId : ArrivalId }]
    };

    private static string Steps(JobDto job) => string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message} {s.Manual?.Instruction}"));
}
