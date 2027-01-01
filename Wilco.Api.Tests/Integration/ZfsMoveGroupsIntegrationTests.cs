using System.Net.Http.Json;
using Entities.Models;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>VMs on ZFS that move several at a time, under HA, or because their node is evacuated: only what Proxmox accepts is offered.</summary>
[TestFixture]
[Category("Integration")]
public sealed class ZfsMoveGroupsIntegrationTests : ZfsMoveTest
{
    private static readonly DateTimeOffset _Synced = DateTimeOffset.UtcNow.AddMinutes(-20);

    private async Task<MigrationCandidate> BulkCandidateAsync(string node)
    {
        var plan = await _Client.PostDataAsync<BulkMigrationPlanDto>("/api/guests/bulk-migration-plan",
            new BulkMigrationPlanRequest { Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = _Vm, Name = _Guest.Name }] });
        return plan.Candidates.Single(c => c.Node == node);
    }

    private async Task<MigrationCandidate> CandidateAsync(string node) =>
        (await _Client.GetDataAsync<MigrationPlanDto>($"/api/datacenters/{_Datacenter.Id}/guests/{_Vm}/migration-plan")).Candidates.Single(c => c.Node == node);

    private async Task<ToolItemDto> EvacuatedAsync() =>
        (await _Client.GetDataAsync<ToolPreviewDto>($"/api/datacenters/{_Datacenter.Id}/tools/evacuate/preview?choice={_First}&option=true")).Items.Single(i => i.VmId == _Vm);

    [TestCase(true)]
    [TestCase(false)]
    public async Task BulkPlan_WhenAZfsVmIsOff_ShouldOnlyOfferZfsStorages(bool running)
    {
        _State.AddLocalStorage("lvmthin", "thin", [_Third]);
        _Guest.Status = running ? "running" : "stopped";
        var choices = (await BulkCandidateAsync(_Third)).StorageChoices.Select(s => s.Storage).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(choices, Does.Contain("other"));
            Assert.That(choices.Contains("thin"), Is.EqualTo(running), "allumée, Proxmox recopie vers tout ; éteinte, un ZFS ne va que vers un ZFS");
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Plan_WhenUnderHaAndThePoolIsMissing_ShouldRefuseTheNodeBeforeAStorageIsChosen(bool running)
    {
        _Guest.Status = running ? "running" : "stopped";
        _State.PutUnderHa(_Guest.Sid);
        var (same, other) = (await CandidateAsync(_Second), await CandidateAsync(_Third));
        using var chosen = await _Client.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/{_Vm}/migrate",
            new MigrateRequest { TargetNode = _Second, TargetStorage = "small" }, ApiFactory.Json);
        var refused = await chosen.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        Assert.Multiple(() =>
        {
            Assert.That(refused?.Error?.Message, Does.Contain("Proxmox ignorerait le stockage choisi"), "le pool est là : seul un autre choix est refusé");
            Assert.That(same.Allowed, Is.True, string.Join('\n', same.Reasons));
            Assert.That(other.Allowed, Is.False);
            Assert.That(string.Join('\n', other.Reasons), Does.Contain("sous HA").And.Contain("tank").And.Contain("Retirez-la de la HA"));
        });
    }

    [Test]
    public async Task Evacuation_WhenAZfsVmIsOffWithASnapshot_ShouldTakeItWithItsSnapshot()
    {
        _Guest.Status = "stopped";
        _Guest.Snapshots.Add(new FakeSnapshot("avant", null, 0, false, null));
        var item = await EvacuatedAsync();
        Assert.Multiple(() =>
        {
            Assert.That(item.Applicable, Is.True, item.Reason);
            Assert.That(item.Snapshots, Is.Empty, "aucun snapshot à supprimer");
            Assert.That(item.Argument, Is.EqualTo(_Second).Or.EqualTo(_Third));
        });
    }

    [TestCase(_Second)]
    [TestCase(_Third)]
    public async Task Evacuation_WhenReplicatedAndRunning_ShouldGoToTheNodeThatHasTheCopyWithItsSnapshots(string target)
    {
        _State.AddZfsStorage("everywhere");
        _State.PutDisksOn(_Vm, "everywhere");
        _Guest.Snapshots.Add(new FakeSnapshot("avant", null, 0, false, null));
        _State.SetReplication(_Vm, target, new FakeReplicationRun(_Synced, _Synced));
        var item = await EvacuatedAsync();
        Assert.Multiple(() =>
        {
            Assert.That(item.Argument, Is.EqualTo(target), item.Reason);
            Assert.That(item.Applicable, Is.True, item.Reason);
            Assert.That(item.Snapshots, Is.Empty, "ils sont déjà répliqués");
        });
    }
}
