using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>Container on ZFS: Proxmox gives no plan for it, wilco reads its configuration and says the same things before leaving.</summary>
[TestFixture]
[Category("Integration")]
public sealed class ZfsMoveContainerIntegrationTests : ZfsMoveTest
{
    private int _Number;
    private FakeGuest _Container = null!;

    [SetUp]
    public void OnTheFirstNode()
    {
        var found = _State.Resources().First(r => r.GetValueOrDefault("type") is "lxc" && r.GetValueOrDefault("template") is not 1);
        _Number = (int)found["vmid"]!;
        _Container = _State.Guest((string)found["node"]!, "lxc", _Number);
        _State.TakeOutOfHa(_Container.Sid);
        _Container.Node = _First;
        _Container.Status = "running";
        _State.PutDisksOn(_Number, "tank");
    }

    private async Task<MigrationPlanDto> PlanAsync() =>
        await _Client.GetDataAsync<MigrationPlanDto>($"/api/datacenters/{_Datacenter.Id}/guests/{_Number}/migration-plan");

    private async Task<ToolItemDto> EvacuatedAsync() =>
        (await _Client.GetDataAsync<ToolPreviewDto>($"/api/datacenters/{_Datacenter.Id}/tools/evacuate/preview?choice={_First}&option=true")).Items.Single(i => i.VmId == _Number);

    private async Task<string?> MigrateAsync(string target)
    {
        using var response = await _Client.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/{_Number}/migrate", new MigrateRequest { TargetNode = target }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!;
        if (body.Success)
            await ApiCalls.WaitUntilAsync(() => Task.FromResult(_State.Tasks(null, _Number, 50).All(t => t.ContainsKey("endtime"))), 30 * ApiFactory.SlowMachineFactor, "tâche en cours");
        return body.Error?.Message;
    }

    [Test]
    public async Task Plan_WhenThePoolIsMissingThere_ShouldRefuseTheNodeBeforeStoppingTheContainer()
    {
        var plan = await PlanAsync();
        var (same, other) = (plan.Candidates.Single(c => c.Node == _Second), plan.Candidates.Single(c => c.Node == _Third));
        var error = await MigrateAsync(_Third);
        var (stayed, status) = (_Container.Node, _Container.Status);
        var arrived = await MigrateAsync(_Second);
        Assert.Multiple(() =>
        {
            Assert.That(same.Allowed, Is.True, string.Join('\n', same.Reasons));
            Assert.That(other.Allowed, Is.False);
            Assert.That(string.Join('\n', other.Reasons), Does.Contain($"{_Third} n'a pas le stockage tank"));
            Assert.That(error, Does.Contain($"{_Third} n'a pas le stockage tank"));
            Assert.That((stayed, status), Is.EqualTo((_First, "running")));
            Assert.That(arrived, Is.Null);
            Assert.That((_Container.Node, _Container.Status), Is.EqualTo((_Second, "running")));
            Assert.That(_State.VolumesOf(_Number), Is.Not.Empty.And.All.StartsWith(_Second + "/tank:"));
        });
    }

    [Test]
    public async Task Plan_WhenReplicated_ShouldSayThatTheCopyIsThere()
    {
        _State.SetReplication(_Number, _Second, new FakeReplicationRun(DateTimeOffset.UtcNow.AddMinutes(-20), DateTimeOffset.UtcNow.AddMinutes(-20)));
        var candidate = (await PlanAsync()).Candidates.Single(c => c.Node == _Second);
        Assert.That(candidate.Move.Reasons.Select(r => r.Code), Is.EqualTo(new[] { MoveCodes.CopyThere }));
    }

    [Test]
    public async Task Plan_WhenAFolderOfTheNodeIsMounted_ShouldSayThatItStays()
    {
        _Container.Config["mp7"] = "/srv/data,mp=/data";
        var own = await PlanAsync();
        var item = await EvacuatedAsync();
        _Container.Config["mp7"] = "/srv/data,mp=/data,shared=1";
        var shared = await PlanAsync();
        Assert.Multiple(() =>
        {
            Assert.That(own.LocalResources, Has.One.Contains("/srv/data"));
            Assert.That(item.Applicable, Is.False);
            Assert.That(shared.LocalResources, Is.Empty, "monté sur tous les nœuds : Proxmox l'accepte");
        });
    }

    [Test]
    public async Task Evacuation_WhenOnlyOneNodeHasThePool_ShouldGoThere()
    {
        var item = await EvacuatedAsync();
        Assert.That((item.Applicable, item.Argument), Is.EqualTo((true, _Second)), item.Reason);
    }

    [Test]
    public async Task Plan_WhenASnapshotCannotLeaveItsStorage_ShouldSayItBeforeStoppingTheContainer()
    {
        _State.AddLocalStorage("lvmthin", "thin");
        _State.PutDisksOn(_Number, "thin");
        _Container.Snapshots.Add(new FakeSnapshot("before-update", null, 1, false, null, new Dictionary<string, string>(_Container.Config)));

        var plan = await PlanAsync();
        var item = await EvacuatedAsync();
        var error = await MigrateAsync(_Second);

        Assert.Multiple(() =>
        {
            Assert.That((plan.SnapshotsStuck, string.Join(',', plan.Snapshots)), Is.EqualTo((true, "before-update")));
            Assert.That(item.Applicable, Is.False);
            Assert.That(item.Reason, Does.Contain("before-update"));
            Assert.That(item.Snapshots, Is.EqualTo(new[] { "before-update" }), "the maintenance can offer to delete it");
            Assert.That(error, Does.Contain("before-update"));
            Assert.That((_Container.Node, _Container.Status), Is.EqualTo((_First, "running")), "never stopped for nothing");
        });
    }

    /// <summary>What to do with the snapshots is asked during the analysis; without an answer, a node that restarts is refused and nothing is touched.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task Maintenance_WhenASnapshotHoldsTheContainer_ShouldAskBeforeTheLaunchThenDeleteItAndMoveIt(bool answered)
    {
        _State.AddLocalStorage("lvmthin", "thin");
        _State.PutDisksOn(_Number, "thin");
        _Container.Snapshots.Add(new FakeSnapshot("before-update", null, 1, false, null, new Dictionary<string, string>(_Container.Config)));
        var url = $"/api/datacenters/{_Datacenter.Id}/maintenance/{_First}";
        const MaintenanceOperations Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot;

        var shown = (await _Client.GetDataAsync<MaintenancePreviewDto>($"{url}/preview?operations={(int)Operations}&reboot={MaintenanceRebootMode.Always}")).Guests.Single(g => g.VmId == _Number);
        using var launched = await _Client.PostAsJsonAsync(url, new MaintenanceRequest
        {
            Operations = Operations, Reboot = MaintenanceRebootMode.Always, DeleteSnapshotVmIds = answered ? [_Number] : [],
            SnapshotsSeen = new Dictionary<int, IReadOnlyList<string>> { [_Number] = ["before-update"] }
        }, ApiFactory.Json);
        var body = (await launched.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        if (answered && body.Success)
            await ApiCalls.WaitUntilAsync(() => Task.FromResult(_Container.Node != _First), 90 * ApiFactory.SlowMachineFactor, "conteneur toujours sur son nœud");

        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceBlockerRules.Choices(shown.Blocker, shown.ForceTarget is not null, nodeGoesDown: true), Does.Contain(MaintenanceBlockerRules.DeleteSnapshots), "the analysis asks");
            Assert.That(body.Success, Is.EqualTo(answered), body.Error?.Message);
            Assert.That(body.Error?.Message, answered ? Is.Null : Does.Contain("supprimer ses snapshots"), "the refusal says what can be done");
            Assert.That(_Container.Snapshots, Has.Count.EqualTo(answered ? 0 : 1));
            Assert.That(_Container.Node, answered ? Is.Not.EqualTo(_First) : Is.EqualTo(_First));
        });
    }

    [Test]
    public async Task Plan_WhenTheSnapshotIsOnZfs_ShouldLetItLeaveWithTheContainer()
    {
        _Container.Snapshots.Add(new FakeSnapshot("before-update", null, 1, false, null, new Dictionary<string, string>(_Container.Config)));

        var plan = await PlanAsync();

        Assert.That((plan.SnapshotsStuck, plan.Snapshots.Count), Is.EqualTo((false, 0)));
        Assert.That((await EvacuatedAsync()).Applicable, Is.True);
    }
}
