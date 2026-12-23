using Entities.Models;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Small fixes: cores without database or Proxmox.</summary>
[TestFixture]
public sealed class SmallCoreRulesTests
{
    [Test]
    public async Task ShutdownEachAsync_WhenOneVmRefusesItsShutdown_ShouldStillAskTheOthersAndNameIt()
    {
        LaboVmRow[] running =
        [
            new() { EnvironmentId = "e1", Name = "a", VmId = 101 }, new() { EnvironmentId = "e1", Name = "b", VmId = 102 },
            new() { EnvironmentId = "e1", Name = "c", VmId = 103 }
        ];
        var asked = new List<int>();

        var refused = await LaboService.ShutdownEachAsync(running, vm =>
        {
            asked.Add(vm.VmId);
            return vm.VmId == 102 ? throw ApiException.InvalidState("VM verrouillée") : Task.CompletedTask;
        });

        Assert.Multiple(() =>
        {
            Assert.That(asked, Is.EqualTo(new[] { 101, 102, 103 }), "le refus d'une VM n'arrête pas la boucle");
            Assert.That(refused, Is.EqualTo(new[] { "b" }));
        });
    }

    [Test]
    public void Changes_WhenOnlyTheGatusHostOrFileChanges_ShouldSayItInTheAudit()
    {
        var before = Gatus(new IntegrationOptions { GatusDatacenterId = "dc1", GatusVmId = 120, GatusConfigPath = "/opt/gatus/config/wilco.yaml" });
        var host = before with { Options = before.Options with { GatusVmId = 130 } };
        var file = before with { Options = before.Options with { GatusConfigPath = "/srv/wilco.yaml" } };

        Assert.Multiple(() =>
        {
            Assert.That(IntegrationService.Changes(before, host), Does.Contain("Hôte Docker").And.Contain("120").And.Contain("130"));
            Assert.That(IntegrationService.Changes(before, file), Does.Contain("Fichier").And.Contain("/srv/wilco.yaml"));
            Assert.That(IntegrationService.Changes(before, before), Is.EqualTo("Aucun changement"));
        });
    }

    [Test]
    public void KeptEnded_WhenTheKeptVmEndedAfterTheRelocation_ShouldForgetOnlyThatRow()
    {
        var closed = DateTimeOffset.Parse("2026-11-10T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

        Assert.Multiple(() =>
        {
            Assert.That(global::Entities.Services.RelocationRules.KeptEnded("dc1", 141, closed, "dc1", [141], closed.AddHours(2)), Is.True, "VM gardée finie après le déménagement");
            Assert.That(global::Entities.Services.RelocationRules.KeptEnded("dc1", 141, closed, "dc1", [141], closed.AddHours(-2)), Is.False,
                "fin d'une vie d'avant (copie créée pendant le déménagement)");
            Assert.That(global::Entities.Services.RelocationRules.KeptEnded("dc1", 141, closed, "dc2", [141], closed.AddHours(2)), Is.False, "autre datacenter");
            Assert.That(global::Entities.Services.RelocationRules.KeptEnded("dc1", 141, closed, "dc1", [142], closed.AddHours(2)), Is.False, "autre n°");
        });
    }

    [Test]
    public void Nodes_WhenTheSameNodesAreWrittenDifferently_ShouldGiveOneView()
    {
        Assert.Multiple(() =>
        {
            Assert.That(LoadSnapshotRules.View("pve2, pve1", "hour", "MAX", 10, 0.8, "z"), Is.EqualTo(LoadSnapshotRules.View("pve1,pve2,pve1", "hour", "MAX", 10, 0.8, "z")));
            Assert.That(LoadSnapshotRules.Nodes(null), Is.Empty);
            Assert.That(LoadSnapshotRules.Nodes(" , "), Is.Empty);
        });
    }

    [Test]
    public void ToEvict_WhenTheListIsFull_ShouldDropTheSmallestCountsAndKeepTheTarget()
    {
        var refusals = Enumerable.Range(0, 10).Select(i => KeyValuePair.Create($"random{i}", 1)).Append(KeyValuePair.Create("admin", 7)).ToList();

        var evicted = LocalLoginNotifier.ToEvict(refusals, 5);

        Assert.Multiple(() =>
        {
            Assert.That(evicted, Has.Count.EqualTo(6));
            Assert.That(evicted, Does.Not.Contain("admin"), "l'identifiant visé garde son compte");
        });
    }

    [Test]
    public void StaleEnds_WhenALaterReadStartedOrTheDatacenterIsGone_ShouldDropTheEnd()
    {
        var t0 = DateTimeOffset.UnixEpoch.AddDays(1);
        KeyValuePair<(string, int), DateTimeOffset>[] ended = [new(("dc1", 101), t0), new(("dc1", 102), t0.AddHours(2)), new(("gone", 103), t0)];

        var stale = NetworkService.StaleEnds(ended, new HashSet<string>(["dc1"]), _ => t0.AddHours(1));

        Assert.That(stale.Select(e => e.Key.VmId), Is.EquivalentTo(new[] { 101, 103 }), "102 finie après la dernière lecture : encore utile");
    }

    [Test]
    public void CloneRefusal_WhenTheNameOrTheTargetNodeIsMalformed_ShouldRefuseBeforeTheJob()
    {
        Assert.Multiple(() =>
        {
            Assert.That(GuestOperationsService.CloneRefusal(new CloneRequest { Name = "web-02", VmId = 141, Octet = 12 }), Is.Null);
            Assert.That(GuestOperationsService.CloneRefusal(new CloneRequest { Name = "web 02 ;", VmId = 141, Octet = 12 }), Is.Not.Null, "nom");
            Assert.That(GuestOperationsService.CloneRefusal(new CloneRequest { Name = "web-02", VmId = 141, Octet = 12, TargetNode = "pve1;reboot" }), Is.Not.Null, "nœud");
            Assert.That(GuestOperationsService.CloneRefusal(new CloneRequest { Name = "web-02", Octet = 12, VmId = 5 }), Is.Not.Null, "n°");
        });
    }

    private static IntegrationSettings Gatus(IntegrationOptions options) =>
        new() { Type = IntegrationType.Gatus, Url = "http://gatus.test", Options = options, UpdatedAt = DateTimeOffset.UnixEpoch };
}
