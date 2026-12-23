using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class HealthGroupingTests
{
    private static HealthFindingDto Point(string check, string? subject, HealthSeverity severity = HealthSeverity.Warning, string dc = "dc1", string title = "t") =>
        new() { Check = check, Subject = subject, Severity = severity, Category = "Nœud", Title = title, DatacenterName = dc, Key = $"{dc}|{check}|{subject}" };

    [Test]
    public void Rows_WhenSameCheckSeverityAndBlock_ShouldGatherThemInOneRowAtTheFirstPlace()
    {
        var rows = HealthGrouping.Rows([Point("node-updates", "a"), Point("node-ram", "a"), Point("node-updates", "b"), Point("node-updates", "c")]);
        Assert.That(rows.Select(r => r.Findings.Count), Is.EqualTo(new[] { 3, 1 }));
        Assert.That(rows[0].Findings.Select(f => f.Subject), Is.EqualTo(new[] { "a", "b", "c" }));
        Assert.That(rows[0].IsGroup, Is.True);
        Assert.That(rows[1].IsGroup, Is.False);
    }

    [Test]
    public void Rows_WhenSeverityOrBlockDiffers_ShouldKeepThemApart()
    {
        var rows = HealthGrouping.Rows([Point("node-updates", "a"), Point("node-updates", "b", HealthSeverity.Critical), Point("node-updates", "c", dc: "dc2")]);
        Assert.That(rows.Select(r => r.Findings.Count), Is.EqualTo(new[] { 1, 1, 1 }));
    }

    [Test]
    public void Rows_WhenNoCheckOrNoSubject_ShouldNeverGroup()
    {
        var rows = HealthGrouping.Rows([Point("x", null), Point("x", null), Point("", "a"), Point("", "b")]);
        Assert.That(rows, Has.Count.EqualTo(4));
    }

    [Test]
    public void Rows_WhenAnIgnoredPointIsAbsent_ShouldCountOnlyTheOthers()
    {
        var rows = HealthGrouping.Rows([Point("node-updates", "a"), Point("node-updates", "b")]);
        var without = HealthGrouping.Rows(rows[0].Findings.Skip(1));
        Assert.That(rows[0].IsGroup, Is.True);
        Assert.That(without.Single().IsGroup, Is.False, "un seul point restant : ligne comme avant");
    }

    [Test]
    public void Title_WhenGroup_ShouldSayTheCount()
    {
        var group = HealthGrouping.Rows([Point("node-updates", "a"), Point("node-updates", "b"), Point("node-updates", "c")])[0];
        Assert.That(HealthGrouping.Title(group), Is.EqualTo("Mises à jour en attente sur 3 hôtes"));
    }

    [Test]
    public void Title_WhenCheckHasNoWording_ShouldFallBackOnFamilyAndCount()
    {
        var group = HealthGrouping.Rows([Point("unknown-check", "a"), Point("unknown-check", "b")])[0];
        Assert.That(HealthGrouping.Title(group), Is.EqualTo("Nœud : 2 points du même type"));
    }

    [Test]
    public void Title_WhenSingle_ShouldBeTheFindingTitle()
    {
        Assert.That(HealthGrouping.Title(HealthGrouping.Rows([Point("node-updates", "a", title: "pve1 : 3 paquets")])[0]), Is.EqualTo("pve1 : 3 paquets"));
    }

    [TestCase("node-updates", true)]
    [TestCase("node-reboot", true)]
    [TestCase("node-kernels", true)]
    [TestCase("node-boot-space", true)]
    [TestCase("balloon-unused", false)]
    [TestCase("vm-locked", false)]
    [TestCase("service-failed", false)]
    [TestCase("storage-full", false)]
    [TestCase("node-ram", false)]
    [TestCase("", false)]
    [TestCase(null, false)]
    public void OffersDatacenterMaintenance_WhenTheFixIsPartOfTheNodeMaintenance_ShouldBeTrueOnlyForThoseChecks(string? check, bool expected)
    {
        Assert.That(HealthGrouping.FixedByDatacenterMaintenance(check), Is.EqualTo(expected));
    }

    [Test]
    public void OffersDatacenterMaintenance_WhenARowIsASingleMaintenancePoint_ShouldNotOfferIt()
    {
        var single = HealthGrouping.Rows([Point("node-updates", "a")])[0];
        var group = HealthGrouping.Rows([Point("node-updates", "a"), Point("node-updates", "b")])[0];
        Assert.Multiple(() =>
        {
            Assert.That(HealthGrouping.OffersDatacenterMaintenance(single), Is.False, "un point seul garde son Régler");
            Assert.That(HealthGrouping.OffersDatacenterMaintenance(group), Is.True);
            Assert.That(HealthGrouping.OffersDatacenterMaintenance(HealthGrouping.Rows([Point("balloon-unused", "a"), Point("balloon-unused", "b")])[0]), Is.False);
        });
    }

    [Test]
    public void GroupRow_WhenMarkedUp_ShouldOpenTheWholeClusterMaintenanceOnlyForThePersonWhoHoldsIt()
    {
        var razor = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Health", "HealthPage.razor"));
        Assert.Multiple(() =>
        {
            Assert.That(razor, Does.Contain("HealthGrouping.OffersDatacenterMaintenance(row)"));
            Assert.That(razor, Does.Contain("MaintenancePlanner.WizardPath(groupDc, MaintenancePlanner.ClusterChoice)"), "l'assistant existant, « Tout le cluster »");
            Assert.That(razor, Does.Contain("_Access.CanOnDatacenter(Capabilities.NodesMaintenance, groupDc)"), "même droit que l'outil");
            Assert.That(razor, Does.Contain("T(\"Maintenance de tout le datacenter\")"));
        });
    }
}
