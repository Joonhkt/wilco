using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     "Prune" of a PBS datastore goes through the preview like the pruning of a storage; the identifier changes
///     as soon as one backup more or less would be removed.
/// </summary>
[TestFixture]
public sealed class InfraMcpRulesSPbsTests
{
    [Test]
    public void PbsPrunePreviewId_WhenWhatThePruneRemovesChanges_ShouldChangeAndBeGivenInTheAsk()
    {
        PbsPruneSimulationDto Simulation(params long[] removed) => new()
        {
            RemovedCount = removed.Length, Groups = [new PbsPruneGroupDto { BackupType = "vm", BackupId = "100", Removed = removed }]
        };
        var id = InfraMcpRules.PbsPrunePreviewId("pbs1", "store", Simulation(1, 2));

        Assert.Multiple(() =>
        {
            Assert.That(InfraMcpRules.PbsPrunePreviewId("pbs1", "store", Simulation(2, 1)), Is.EqualTo(id), "même liste dans un autre ordre");
            Assert.That(InfraMcpRules.PbsPrunePreviewId("pbs1", "store", Simulation(1, 2, 3)), Is.Not.EqualTo(id), "une sauvegarde de plus");
            Assert.That(InfraMcpRules.PbsPrunePreviewId("pbs1", "other", Simulation(1, 2)), Is.Not.EqualTo(id), "un autre datastore");
            Assert.That(InfraMcpRules.PbsPruneAsk("pbs1", "store", Simulation(1, 2), false, 10), Does.Contain(id));
        });
    }

    [Test]
    public void PbsGroups_WhenWrittenAsTheAskGivesThem_ShouldCarryWhatThePersonSaw()
    {
        var last = DateTimeOffset.FromUnixTimeSeconds(1793700000);
        var asked = InfraMcpRules.PbsGroups(["vm/100"], "acme")!;
        PbsGroupDto held = new() { Namespace = "acme", BackupType = "vm", BackupId = "100", Count = 12, LastBackup = last };

        var (text, missing) = InfraMcpRules.PbsGroupsAsk(asked, [held]);
        var seen = InfraMcpRules.PbsGroups(["vm/100@12@1793700000"], "acme")!.Single();

        Assert.Multiple(() =>
        {
            Assert.That(asked.Single().SeenCount, Is.Null);
            Assert.That(missing, Is.Null);
            Assert.That(text, Does.Contain("vm/100@12@1793700000"));
            Assert.That((seen.BackupId, seen.SeenCount, seen.SeenLast), Is.EqualTo(("100", (int?)12, (DateTimeOffset?)last)));
            Assert.That(InfraMcpRules.PbsGroupsAsk(asked, [held with { Namespace = "" }]).Missing, Is.EqualTo("vm/100"));
            Assert.That(InfraMcpRules.PbsGroups(["vm/100@many"], ""), Is.Null);
        });
    }
}
