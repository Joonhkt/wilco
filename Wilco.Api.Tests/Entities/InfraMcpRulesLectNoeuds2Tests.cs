using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Touch-ups of the node reads among MCP reads: missing management card, network card speed, like the API.</summary>
[TestFixture]
public sealed class InfraMcpRulesLectNoeuds2Tests
{
    private static NodeOverviewDto Node(string name) => new() { Summary = new NodeSummary { DatacenterId = "dc1", DatacenterName = "Lab", Name = name, Status = "online" } };

    private static DatacenterNodesDto Page(params string[] names) => new()
    {
        Datacenter = new DatacenterDto { Id = "dc1", Name = "Lab", ApiUrl = "https://pve:8006", TokenId = "t@pve!t" },
        Health = new DatacenterHealth { Datacenter = new DatacenterRef("dc1", "Lab", DatacenterProtection.Test), Reachable = true },
        Nodes = [.. names.Select(Node)]
    };

    [Test]
    public void WithManagementCards_WhenSomeNodesHaveNoCard_ShouldMarkOnlyThose()
    {
        var marked = InfraMcpRules.WithManagementCards(Page("pve1", "pve2"), new HashSet<string> { "pve1" });

        Assert.That(marked.Nodes.Select(n => (n.Summary.Name, n.NoManagementCard)), Is.EqualTo(new[] { ("pve1", false), ("pve2", true) }));
    }

    [Test]
    public void WithManagementCards_WhenThereIsNoNode_ShouldGiveTheSamePage()
    {
        var page = Page();

        Assert.That(InfraMcpRules.WithManagementCards(page, new HashSet<string>()), Is.SameAs(page));
    }

    [Test]
    public void WithLinkSpeeds_WhenASpeedIsKnown_ShouldSetItOnPhysicalCardsOnly()
    {
        var interfaces = new[] { new NodeInterfaceDto { Name = "nic0", Type = "eth" }, new NodeInterfaceDto { Name = "nic1", Type = "eth" }, new NodeInterfaceDto { Name = "vmbr0", Type = "bridge" } };

        var read = InfraMcpRules.WithLinkSpeeds(interfaces, new Dictionary<string, int> { ["nic0"] = 10000, ["vmbr0"] = 1000 });

        Assert.Multiple(() =>
        {
            Assert.That(read.Select(i => i.LinkSpeedMbps), Is.EqualTo(new int?[] { 10000, null, null }));
            Assert.That(InfraMcpRules.WithLinkSpeeds(interfaces, new Dictionary<string, int>()), Is.SameAs(interfaces));
        });
    }
}
