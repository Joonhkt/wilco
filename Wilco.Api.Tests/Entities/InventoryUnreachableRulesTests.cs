using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class InventoryUnreachableRulesTests
{
    private static DatacenterHealth Health(string id, bool reachable, bool slow = false) => new()
    {
        Datacenter = new DatacenterRef(id, "Nom " + id, DatacenterProtection.Test), Reachable = reachable, Slow = slow
    };

    [Test]
    public void Unreachable_WhenAllIsShown_ShouldListEveryDatacenterThatDoesNotAnswer()
    {
        var down = InventoryViewRules.Unreachable([Health("a", true), Health("b", false), Health("c", false, true)], InventoryViewRules.All);

        Assert.That(down.Select(d => d.Datacenter.Id), Is.EqualTo(new[] { "b", "c" }));
    }

    [Test]
    public void Unreachable_WhenOneTabIsShown_ShouldListOnlyThatDatacenter()
    {
        DatacenterHealth[] all = [Health("a", true), Health("b", false), Health("c", false)];

        Assert.Multiple(() =>
        {
            Assert.That(InventoryViewRules.Unreachable(all, "b").Select(d => d.Datacenter.Id), Is.EqualTo(new[] { "b" }));
            Assert.That(InventoryViewRules.Unreachable(all, "a"), Is.Empty);
        });
    }
}
