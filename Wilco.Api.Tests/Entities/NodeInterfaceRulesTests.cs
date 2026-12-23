using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Network tab of a node: Proxmox's raw methods in plain words.</summary>
[TestFixture]
public sealed class NodeInterfaceRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Type_WhenSdnVnetOrBridge_ShouldGiveSimpleWords", Type_WhenSdnVnetOrBridge_ShouldGiveSimpleWords),
            ("Boot_WhenNotBroughtUpAtBoot_ShouldSayManualApartFromTheState", Boot_WhenNotBroughtUpAtBoot_ShouldSayManualApartFromTheState),
            ("""Method_WhenKnownValue_ShouldGiveSimpleWords ("static", nameof(Messages.NodeInterface_Method_Static))""", () => Method_WhenKnownValue_ShouldGiveSimpleWords("static", nameof(Messages.NodeInterface_Method_Static))),
            ("""Method_WhenKnownValue_ShouldGiveSimpleWords ("dhcp", nameof(Messages.NodeInterface_Method_Dhcp))""", () => Method_WhenKnownValue_ShouldGiveSimpleWords("dhcp", nameof(Messages.NodeInterface_Method_Dhcp))),
            ("""Method_WhenKnownValue_ShouldGiveSimpleWords ("manual", nameof(Messages.NodeInterface_Method_Manual))""", () => Method_WhenKnownValue_ShouldGiveSimpleWords("manual", nameof(Messages.NodeInterface_Method_Manual))),
            ("""Method_WhenKnownValue_ShouldGiveSimpleWords ("auto", nameof(Messages.NodeInterface_Method_Auto))""", () => Method_WhenKnownValue_ShouldGiveSimpleWords("auto", nameof(Messages.NodeInterface_Method_Auto))),
            ("""Method_WhenKnownValue_ShouldGiveSimpleWords ("STATIC", nameof(Messages.NodeInterface_Method_Static))""", () => Method_WhenKnownValue_ShouldGiveSimpleWords("STATIC", nameof(Messages.NodeInterface_Method_Static))),
            ("""Method_WhenUnknownValue_ShouldShowItAsIs ("loopback")""", () => Method_WhenUnknownValue_ShouldShowItAsIs("loopback")),
            ("""Method_WhenUnknownValue_ShouldShowItAsIs ("ovs")""", () => Method_WhenUnknownValue_ShouldShowItAsIs("ovs")),
            ("Method_WhenEmpty_ShouldGiveNothing (null)", () => Method_WhenEmpty_ShouldGiveNothing(null)),
            ("""Method_WhenEmpty_ShouldGiveNothing ("")""", () => Method_WhenEmpty_ShouldGiveNothing("")),
            ("""Method_WhenEmpty_ShouldGiveNothing ("  ")""", () => Method_WhenEmpty_ShouldGiveNothing("  ")));

        void Type_WhenSdnVnetOrBridge_ShouldGiveSimpleWords()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeInterfaceRules.Type("vnet"), Is.Not.EqualTo("vnet").And.Not.EqualTo("pont SDN"));
                Assert.That(NodeInterfaceRules.Type("bridge"), Is.Not.EqualTo("bridge"));
                Assert.That(NodeInterfaceRules.Type("vlan"), Is.EqualTo("VLAN"));
                Assert.That(NodeInterfaceRules.Type("bond"), Is.EqualTo("bond"));
                Assert.That(NodeInterfaceRules.Type("xyz"), Is.EqualTo("xyz"));
            });
        }

        void Boot_WhenNotBroughtUpAtBoot_ShouldSayManualApartFromTheState()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeInterfaceRules.Boot(false, "bridge"), Is.Not.Empty);
                Assert.That(NodeInterfaceRules.Boot(true, "bridge"), Is.Empty);
                Assert.That(NodeInterfaceRules.Boot(false, "eth"), Is.Empty);
                Assert.That(NodeInterfaceRules.Boot(false, "vnet"), Is.Empty);
            });
        }

        void Method_WhenKnownValue_ShouldGiveSimpleWords(string method, string resource)
        {
            var expected = (string?)typeof(Messages).GetProperty(resource)!.GetValue(null);

            Assert.That(NodeInterfaceRules.Method(method), Is.EqualTo(expected).And.Not.EqualTo(method));
        }

        void Method_WhenUnknownValue_ShouldShowItAsIs(string method) =>
            Assert.That(NodeInterfaceRules.Method(method), Is.EqualTo(method));

        void Method_WhenEmpty_ShouldGiveNothing(string? method) =>
            Assert.That(NodeInterfaceRules.Method(method), Is.Empty);
    }
}
