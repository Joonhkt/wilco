using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>MCP write tools on the infrastructure: reading of text arguments (nodes of an HA rule, options as JSON), name of an ISO, retyped name of an object.</summary>
[TestFixture]
public sealed class InfraMcpRulesEcrInfraTests
{
    [Test]
    public void HaNodes_WhenNodeOrNodeAndPriority_ShouldGiveTheListOfTheScreen()
    {
        var (nodes, error) = InfraMcpRules.HaNodes(["pve1:2", " pve2 ", ""]);

        Assert.Multiple(() =>
        {
            Assert.That(error, Is.Null);
            Assert.That(nodes, Is.EqualTo(new[] { new HaNodePriorityDto("pve1", 2), new HaNodePriorityDto("pve2", 0) }));
        });
    }

    [TestCase("pve1:x")]
    [TestCase(":3")]
    [TestCase("pve1:-1")]
    [TestCase("pve1:5000")]
    public void HaNodes_WhenUnreadable_ShouldNameTheNode(string node)
    {
        var (nodes, error) = InfraMcpRules.HaNodes([node]);

        Assert.Multiple(() =>
        {
            Assert.That(nodes, Is.Empty);
            Assert.That(error, Does.Contain(node));
        });
    }

    [Test]
    public void MergeOptions_WhenSomeFieldsAreGiven_ShouldKeepTheOthers()
    {
        var current = new ClusterOptionsValues { MigrationType = "secure", MigrationNetwork = "10.0.0.0/24", Keyboard = "fr" };

        var (merged, error) = InfraMcpRules.MergeOptions(current, "{\"MigrationType\":\"insecure\",\"bwMigration\":51200}");

        Assert.Multiple(() =>
        {
            Assert.That(error, Is.Null);
            Assert.That(merged is { MigrationType: "insecure", BwMigration: 51200, MigrationNetwork: "10.0.0.0/24", Keyboard: "fr" }, Is.True);
        });
    }

    [TestCase("{\"nope\":1}", "nope")]
    [TestCase("[1]", "JSON")]
    [TestCase("{}", "JSON")]
    [TestCase("pas du json", "JSON")]
    [TestCase("{\"bwMigration\":\"beaucoup\"}", "JSON")]
    public void MergeOptions_WhenNotAnObjectOfKnownFields_ShouldRefuse(string json, string said)
    {
        var (merged, error) = InfraMcpRules.MergeOptions(new ClusterOptionsValues(), json);

        Assert.Multiple(() =>
        {
            Assert.That(merged, Is.Null);
            Assert.That(error, Does.Contain(said));
        });
    }

    [TestCase("local:iso/debian-13.iso", "debian-13.iso")]
    [TestCase("cephfs:iso/sub/win.iso", "win.iso")]
    [TestCase("win.iso", "win.iso")]
    public void IsoFile_WhenAVolume_ShouldGiveTheFileName(string volId, string expected) =>
        Assert.That(InfraMcpRules.IsoFile(volId), Is.EqualTo(expected));

    [Test]
    public void ConfirmsObject_WhenTypedNameIsOneOfTheNames_ShouldAcceptAnyCaseOnly()
    {
        Assert.Multiple(() =>
        {
            Assert.That(InfraMcpRules.ConfirmsObject(" WEB ", "web"), Is.True);
            Assert.That(InfraMcpRules.ConfirmsObject("local:iso/a.iso", "a.iso", "local:iso/a.iso"), Is.True);
            Assert.That(InfraMcpRules.ConfirmsObject("b.iso", "a.iso", "local:iso/a.iso"), Is.False);
            Assert.That(InfraMcpRules.ConfirmsObject(null, "web"), Is.False);
            Assert.That(InfraMcpRules.ConfirmsObject("", ""), Is.False, "un nom vide ne confirme rien");
        });
    }
}
