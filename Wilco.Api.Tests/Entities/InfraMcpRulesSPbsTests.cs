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
}
