using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

[TestFixture]
public sealed class ClusterIdentityTests
{
    private static PveClusterStatusItem Cluster(string name) => new() { Type = "cluster", Name = name };

    private static PveClusterStatusItem Node(string name, string? ip) => new() { Type = "node", Name = name, Ip = ip };

    [Test]
    public void SameAs_WhenTheSameClusterIsReachedByAnotherNode_ShouldBeTheSame()
    {
        var first = ClusterIdentity.From([Cluster("pve-a"), Node("n1", "10.0.0.1"), Node("n2", "10.0.0.2")], "AA");
        var second = ClusterIdentity.From([Cluster("pve-a"), Node("n1", "10.0.0.1"), Node("n2", "10.0.0.2"), Node("n3", "10.0.0.3")], "BB");

        Assert.That(first!.SameAs(second!), Is.True);
    }

    [Test]
    public void SameAs_WhenTwoClustersShareANameButNoNode_ShouldDiffer()
    {
        var first = ClusterIdentity.From([Cluster("pve"), Node("n1", "10.0.0.1")], null);
        var second = ClusterIdentity.From([Cluster("pve"), Node("n1", "10.9.0.1")], null);

        Assert.That(first!.SameAs(second!), Is.False);
    }

    [Test]
    public void SameAs_WhenTwoStandaloneNodesHaveTheSameNameAndAddressButOtherCertificates_ShouldDiffer()
    {
        var first = ClusterIdentity.From([Node("pve", "192.168.1.10")], "AA:01");
        var same = ClusterIdentity.From([Node("pve", "192.168.1.10")], "aa:01");
        var other = ClusterIdentity.From([Node("pve", "192.168.1.10")], "BB:02");

        Assert.Multiple(() =>
        {
            Assert.That(first!.SameAs(same!), Is.True);
            Assert.That(first.SameAs(other!), Is.False);
            Assert.That(first.SameAs(ClusterIdentity.From([Cluster("pve"), Node("pve", "192.168.1.10")], "AA:01")!), Is.False, "nœud seul ≠ cluster");
        });
    }

    [Test]
    public void From_WhenAStandaloneNodeHasNoAddress_ShouldBeUnknown() =>
        Assert.That(ClusterIdentity.From([Node("pve", null)], null), Is.Null);
}
