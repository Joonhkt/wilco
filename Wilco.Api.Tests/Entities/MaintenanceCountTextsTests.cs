using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Maintenance: "1 éteinte", "1 VM still running", "none leaves": singular and plural follow the language.</summary>
[TestFixture]
public sealed class MaintenanceCountTextsTests
{
    [TestCase("en-GB", 1, "1 VM still running on pve1: db1.")]
    [TestCase("en-GB", 3, "3 VMs still running on pve1: db1.")]
    [TestCase("fr-FR", 1, "1 VM encore en marche sur pve1 : db1.")]
    [TestCase("fr-FR", 3, "3 VM encore en marche sur pve1 : db1.")]
    public void StillRunning_WhenCounted_ShouldAgreeInEachLanguage(string culture, int count, string expected)
    {
        using var _ = new CultureScope(culture);

        Assert.That(MaintenanceCountTexts.StillRunning(count, "pve1", "db1"), Does.StartWith(expected));
    }

    [TestCase("en-GB", 1, "1 HA VM still running on pve1")]
    [TestCase("en-GB", 2, "2 HA VMs still running on pve1")]
    public void HaStillRunning_WhenEnglish_ShouldAgreeVm(string culture, int count, string expected)
    {
        using var _ = new CultureScope(culture);

        Assert.That(MaintenanceCountTexts.HaStillRunning(count, "pve1", "db1"), Does.StartWith(expected));
    }

    [TestCase("fr-FR", 0, "0 éteinte")]
    [TestCase("fr-FR", 1, "1 éteinte")]
    [TestCase("fr-FR", 2, "2 éteintes")]
    [TestCase("en-GB", 1, "1 stopped")]
    public void Stopped_WhenCounted_ShouldAgreeInEachLanguage(string culture, int count, string expected)
    {
        using var _ = new CultureScope(culture);

        Assert.That(MaintenanceCountTexts.Stopped(count), Is.EqualTo(expected));
    }

    [TestCase("fr-FR", 0, "VM et conteneurs du nœud (4) : aucun ne part")]
    [TestCase("fr-FR", 1, "VM et conteneurs du nœud (4) : 1 partira")]
    [TestCase("fr-FR", 3, "VM et conteneurs du nœud (4) : 3 partiront")]
    [TestCase("en-GB", 0, "VMs and containers of the node (4): none will leave")]
    public void Leaving_WhenCounted_ShouldNeverSayZeroWillLeave(string culture, int moving, string expected)
    {
        using var _ = new CultureScope(culture);

        Assert.That(MaintenanceCountTexts.Leaving(4, moving), Is.EqualTo(expected));
    }

    // "Confirm" a node: a missing or unknown destination storage blocks, with the line the cluster already gives.
    [Test]
    public void Node_WhenArrivalStorageIsMissingOrUnknown_ShouldBlockWithTheArrivalLine()
    {
        using var _ = new CultureScope("fr-FR");
        var preview = new MaintenancePreviewDto { Datacenter = new DatacenterRef("dc", "Labo", DatacenterProtection.Test), Node = "pve1" };

        var missing = ClusterSimulationRules.Node("pve1", true, null, preview, false, true, ClusterSimulationRules.ArrivalMissing("pve2"));
        var unknown = ClusterSimulationRules.Node("pve1", true, null, preview, false, true, ClusterSimulationRules.ArrivalMissing("pve2", "zzz-nope"));
        var passes = ClusterSimulationRules.Node("pve1", true, null, preview, false);

        Assert.Multiple(() =>
        {
            Assert.That(missing.Status, Is.EqualTo(MaintenanceCheckStatus.Blocking));
            Assert.That(missing.Summary, Does.Contain("Choisissez le stockage d'arrivée"));
            Assert.That(unknown.Status, Is.EqualTo(MaintenanceCheckStatus.Blocking));
            Assert.That(unknown.Lines.Select(l => l.Reason), Has.Some.Contain("zzz-nope"));
            Assert.That(passes.Status, Is.Not.EqualTo(MaintenanceCheckStatus.Blocking));
        });
    }
}
