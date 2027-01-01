using Entities.Models;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Register of the maintenances in progress: one server at a time per cluster job, or a whole group ("Zone by zone").</summary>
[TestFixture]
public sealed class MaintenanceRegistryTests
{
    [Test]
    public void MoveToGroup_ShouldHoldTheWholeGroupAndReleaseTheOtherServersOfThatJobOnly()
    {
        var jobs = Substitute.For<IJobRunner>();
        jobs.Get(Arg.Any<string>()).Returns(call => new JobDto
        {
            Id = call.Arg<string>(), Tool = ToolIds.Maintenance, Title = call.Arg<string>(), DatacenterId = "dc", DatacenterName = "DC", RequestedBy = "tester@example.com"
        });
        var registry = new MaintenanceRegistry(jobs, Substitute.For<IProxmoxClientFactory>());
        registry.Register("dc", "x1", "other");

        registry.MoveToGroup("dc", ["a1", "a2"], "cluster");
        var first = registry.TitlesIn("dc").Keys.Order(StringComparer.Ordinal).ToList();
        registry.MoveToGroup("dc", ["b1", "b2"], "cluster");
        var second = registry.TitlesIn("dc").Keys.Order(StringComparer.Ordinal).ToList();
        registry.MoveTo("dc", "c1", "cluster");

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.EqualTo(new[] { "a1", "a2", "x1" }), "tout le groupe est en maintenance : aucun ne reçoit les VM d'un autre");
            Assert.That(second, Is.EqualTo(new[] { "b1", "b2", "x1" }), "le groupe d'avant est rendu, la maintenance d'un autre job reste");
            Assert.That(registry.TitlesIn("dc").Keys.Order(StringComparer.Ordinal), Is.EqualTo(new[] { "c1", "x1" }), "un serveur seul ensuite : le groupe est rendu");
        });
    }


    [Test]
    public void ForQuorum_WhenACardWasAskedToStopANode_ShouldShowItOfflineUntilItIsSeenOff()
    {
        var registry = new MaintenanceRegistry(Substitute.For<IJobRunner>(), Substitute.For<IProxmoxClientFactory>());
        static NodeSummary Node(string name, string status) => new() { DatacenterId = "dc", DatacenterName = "DC", Name = name, Status = status, UptimeSeconds = 400_000 };
        NodeSummary[] nodes = [Node("a", "online"), Node("b", "online"), Node("c", "online")];
        static string[] Online(IEnumerable<NodeSummary> list) => [.. list.Where(n => n.Online).Select(n => n.Name)];

        registry.CardStopSent("dc", "a");
        var going = Online(registry.ForQuorum("dc", nodes));
        var itself = Online(registry.ForQuorum("dc", nodes, "a"));
        var elsewhere = Online(registry.ForQuorum("autre", nodes));
        registry.ForQuorum("dc", [Node("a", "offline"), nodes[1], nodes[2]]);
        var after = Online(registry.ForQuorum("dc", nodes));

        Assert.Multiple(() =>
        {
            Assert.That(going, Is.EqualTo(new[] { "b", "c" }));
            Assert.That(itself, Is.EqualTo(new[] { "a", "b", "c" }), "celui que l'on arrête est déjà compté par le contrôle");
            Assert.That(elsewhere, Is.EqualTo(new[] { "a", "b", "c" }), "autre datacenter");
            Assert.That(after, Is.EqualTo(new[] { "a", "b", "c" }), "vu éteint puis revenu : l'ordre est oublié");
        });
    }
}
