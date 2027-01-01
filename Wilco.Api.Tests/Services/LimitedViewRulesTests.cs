using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>What somebody who sees only a few VMs is told: the state, never the names, addresses or people behind it.</summary>
[TestFixture]
public sealed class LimitedViewRulesTests
{
    [Test]
    public void Reduced_WhenSeenThroughAVmOnly_ShouldKeepTheStateAndTheNumbersWithoutNames()
    {
        var status = new InfraStatusDto
        {
            Id = "dc", Name = "Paris", State = InfraState.Degraded, ClusterName = "cluster-a", Version = "9.0.3", NodesOnline = 2, NodesTotal = 3,
            NodesOffline = ["pve-node-03"], ActiveUrl = "https://pve.example"
        };

        var (whole, partial) = (ConnectivityRules.Reduced(status, partial: false), ConnectivityRules.Reduced(status, partial: true));

        Assert.Multiple(() =>
        {
            Assert.That(whole is { ActiveUrl: null, ClusterName: "cluster-a", Version: "9.0.3", NodesOffline.Count: 1 }, Is.True, "a right on the whole datacenter");
            Assert.That(partial is { ActiveUrl: null, ClusterName: null, Version: null, NodesOffline.Count: 0 }, Is.True);
            Assert.That(partial is { State: InfraState.Degraded, NodesOnline: 2, NodesTotal: 3 }, Is.True);
        });
    }

    [Test]
    public void LockShown_WhenTheViewIsPartial_ShouldSayThatTheClientIsBusyWithoutWhoNorHowMany()
    {
        var running = ClientLockRules.Sequence("Redémarrage", DateTimeOffset.UnixEpoch, 1, 4, "UPID:x", "dc", "ada@example.test");

        Assert.That(ClientLockRules.Shown(running, partial: false), Is.EqualTo(running));
        Assert.That(ClientLockRules.Shown(running, partial: true) is { Title: "Redémarrage", User: null, Upid: null, Done: null, Total: null }, Is.True);
        Assert.That(ClientLockRules.Shown(null, partial: true), Is.Null);
    }

    [TestCase(null, true)]
    [TestCase("acme", false)]
    public void ErrorForOne_WhenSomeWorkspacesFail_ShouldNeverNameTheOnesOfTheOthers(string? workspace, bool said)
    {
        var client = new DetectedClientDto { Datacenter = new DatacenterRef("dc", "Paris", DatacenterProtection.Test), Workspace = workspace };

        Assert.That(ClientEnvironmentService.ErrorForOne("beta : 500", true, client), Is.EqualTo(said ? Messages.Terrakube_Error_SomeStates : null));
        Assert.That(ClientEnvironmentService.ErrorForOne("Terrakube : 500", false, client), Is.EqualTo("Terrakube : 500"), "Terrakube itself: everybody is concerned");
    }
}
