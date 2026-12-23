using Entities.Models;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class GuestFirewallRulesTests
{
    private static FirewallRuleDto Rule(string type, string action = "ACCEPT", bool enabled = true, string? dest = null, string? source = null) =>
        new() { Type = type, Action = action, Enabled = enabled, Dest = dest, Source = source };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Flow_WhenADestinationIsSet_ShouldShowSourceThenDestination", Flow_WhenADestinationIsSet_ShouldShowSourceThenDestination),
            ("AcceptsNoInbound_WhenOnlyAnOutboundRuleExists_ShouldBeTrue", AcceptsNoInbound_WhenOnlyAnOutboundRuleExists_ShouldBeTrue),
            ("AcceptsNoInbound_WhenAnActiveInboundAcceptExists_ShouldBeFalse", AcceptsNoInbound_WhenAnActiveInboundAcceptExists_ShouldBeFalse),
            ("AcceptsNoInbound_WhenASecurityGroupIsActive_ShouldBeFalse", AcceptsNoInbound_WhenASecurityGroupIsActive_ShouldBeFalse),
            ("AcceptsNoInbound_WhenTheSecurityGroupIsDisabled_ShouldBeTrue", AcceptsNoInbound_WhenTheSecurityGroupIsDisabled_ShouldBeTrue),
            ("Endpoint_WhenSourceNamesAnUnknownIpSet_ShouldRefuseInFrench", Endpoint_WhenSourceNamesAnUnknownIpSet_ShouldRefuseInFrench));

        // "+unknownlist" went to Proxmox, which answered in English "no such ipset".
        void Endpoint_WhenSourceNamesAnUnknownIpSet_ShouldRefuseInFrench() => Assert.Multiple(() =>
        {
            string[] sets = ["admins", "dc-web"];
            Assert.That(FirewallValidator.Endpoint("+unknownlist", source: true, [], sets), Does.Contain("unknownlist"));
            Assert.That(FirewallValidator.Endpoint("+admins", source: true, [], sets), Is.Null, "IPSet de la VM");
            Assert.That(FirewallValidator.Endpoint("+dc/dc-web", source: true, [], sets), Is.Null, "IPSet du datacenter");
            Assert.That(FirewallValidator.Rule(new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Source = "+unknownlist" }, null, [], sets), Is.Not.Null, "l'API refait le contrôle");
        });

        void Flow_WhenADestinationIsSet_ShouldShowSourceThenDestination()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GuestFirewallRules.Flow(Rule("out", dest: "10.0.0.5"), "tous"), Is.EqualTo("tous → 10.0.0.5"));
                Assert.That(GuestFirewallRules.Flow(Rule("in", source: "10.0.100.0/16"), "tous"), Is.EqualTo("10.0.100.0/16"));
            });
        }

        void AcceptsNoInbound_WhenOnlyAnOutboundRuleExists_ShouldBeTrue() =>
            Assert.That(GuestFirewallRules.AcceptsNoInbound([Rule("out")]), Is.True);

        void AcceptsNoInbound_WhenAnActiveInboundAcceptExists_ShouldBeFalse() =>
            Assert.That(GuestFirewallRules.AcceptsNoInbound([Rule("in")]), Is.False);

        void AcceptsNoInbound_WhenASecurityGroupIsActive_ShouldBeFalse() =>
            Assert.That(GuestFirewallRules.AcceptsNoInbound([Rule("group", "web")]), Is.False);

        void AcceptsNoInbound_WhenTheSecurityGroupIsDisabled_ShouldBeTrue() =>
            Assert.That(GuestFirewallRules.AcceptsNoInbound([Rule("group", "web", enabled: false)]), Is.True);
    }
}
