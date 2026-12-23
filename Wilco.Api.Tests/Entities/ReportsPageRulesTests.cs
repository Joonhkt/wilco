using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Pure rules of the Reports page: reread with nothing to read, PBS list, address fragment of a section.</summary>
[TestFixture]
public sealed class ReportsPageRulesTests
{
    [TestCase("pra", null, 0, true)]
    [TestCase("pra", 0, 0, true)]
    [TestCase("pra", 0, 2, true)]
    [TestCase("updates", 0, 0, true)]
    [TestCase("updates", null, 1, true)]
    [TestCase("updates", 0, 1, false)]
    [TestCase("updates", 2, 0, false)]
    [TestCase("pra", 2, 0, false)]
    [TestCase("services", 0, 0, false)]
    [TestCase("network", null, 0, false)]
    public void Refresh_WhenNoDatacenter_ShouldReenableButton(string report, int? datacenters, int pbs, bool expected) =>
        Assert.That(ReportsPageRules.NothingToRead(report, datacenters, pbs), Is.EqualTo(expected));

    [Test]
    public void PbsKey_WhenTheListChanges_ShouldChange()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ReportsPageRules.PbsKey([]), Is.Not.EqualTo(ReportsPageRules.PbsKey(["p1"])));
            Assert.That(ReportsPageRules.PbsKey(["p1", "p2"]), Is.EqualTo("p1|p2"));
            Assert.That(ReportsPageRules.PbsKey(["p1"]), Is.Not.EqualTo(ReportsPageRules.PbsKey(["p1", "p2"])));
        });
    }

    [TestCase("#site-paris", "site-paris", true)]
    [TestCase("site-paris-vlan", "site-paris", true)]
    [TestCase("#site-paris-vlan", "site-paris", true)]
    [TestCase("#site-paris-nord-vlan", "site-paris", false)]
    [TestCase("#site-lyon", "site-paris", false)]
    [TestCase("", "site-paris", false)]
    [TestCase(null, "site-paris", false)]
    public void FragmentTargets_ShouldMatchTheSectionAndItsVlanBlockOnly(string? fragment, string anchor, bool expected) =>
        Assert.That(ReportsPageRules.FragmentTargets(fragment, anchor), Is.EqualTo(expected));
}
