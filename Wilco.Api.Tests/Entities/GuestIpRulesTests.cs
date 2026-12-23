using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
[SetCulture("fr-FR")]
public sealed class GuestIpRulesTests
{
    private static readonly (string address, bool expected)[] IsPrivate_WhenAddressGiven_ShouldKnowPrivateRangesCases =
    [
        ("172.21.20.51", true),
        ("172.16.0.1", true),
        ("172.31.255.254", true),
        ("172.32.0.1", false),
        ("192.168.1.10", true),
        ("100.64.0.1", true), // CGNAT
        ("100.127.255.254", true),
        ("100.128.0.1", false),
        ("169.254.3.4", true), // lien-local (APIPA)
        ("127.0.0.1", true),
        ("0.0.0.0", true),
        ("203.0.113.10", false),
        ("203.0.113.30", false),
        ("::1", true),
        ("fe80::be24:11ff:fe00:1", true),
        ("fd12:3456::1", true), // ULA
        ("2a01:4f8::1", false),
        ("::ffff:10.0.102.3", true), // private IPv4 seen as IPv6
        ("pas une adresse", true),
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Card_WhenPublicAddressOnTheVm_ShouldShowItFirstThenTheAgentOne", Card_WhenPublicAddressOnTheVm_ShouldShowItFirstThenTheAgentOne),
            ("IsPrivate_WhenAddressGiven_ShouldKnowPrivateRanges", IsPrivate_WhenAddressGiven_ShouldKnowPrivateRanges),
            ("ReadsLive_WhenTypeStateAndAgentVary_ShouldReadOnlyARunningContainerOrAVmWithItsAgent", ReadsLive_WhenTypeStateAndAgentVary_ShouldReadOnlyARunningContainerOrAVmWithItsAgent),
            ("AgentSilent_WhenTheAgentIsOnButNoAddressCame_ShouldSayItDoesNotAnswer", AgentSilent_WhenTheAgentIsOnButNoAddressCame_ShouldSayItDoesNotAnswer),
            ("Card_WhenNoPublicAddress_ShouldShowTheAgentOneOnly", Card_WhenNoPublicAddress_ShouldShowTheAgentOneOnly),
            ("Card_WhenNoAddress_ShouldShowNothing", Card_WhenNoAddress_ShouldShowNothing));

        void Card_WhenPublicAddressOnTheVm_ShouldShowItFirstThenTheAgentOne()
        {
            GuestIpAddress[] addresses =
            [
                new("172.21.20.51", "eth0"), new("2a01:4f8::1", "eth0"), new("203.0.113.10", "eth0"), new("192.168.5.2", "eth1"), new("172.21.20.51", "eth0")
            ];

            var card = GuestIpRules.Card(addresses);

            Assert.Multiple(() =>
            {
                Assert.That(card.Public, Is.EqualTo(new GuestIpAddress("203.0.113.10", "eth0")), "IPv4 publique avant l'IPv6");
                Assert.That(card.Agent, Is.EqualTo(new GuestIpAddress("172.21.20.51", "eth0")));
                Assert.That(card.Shown.Select(a => a.Address), Is.EqualTo(new[] { "203.0.113.10", "172.21.20.51" }));
                Assert.That(card.Others.Select(a => a.Address), Is.EqualTo(new[] { "2a01:4f8::1", "192.168.5.2" }), "sans doublon, interface gardée");
            });
        }

        void IsPrivate_WhenAddressGiven_ShouldKnowPrivateRanges()
        {
            var fautes = new List<string>();
            foreach (var (address, expected) in IsPrivate_WhenAddressGiven_ShouldKnowPrivateRangesCases)
            {
                try { Check(address, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({address}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string address, bool expected)
            {
                Assert.That(GuestIpRules.IsPrivate(address), Is.EqualTo(expected));
            }
        }

        void ReadsLive_WhenTypeStateAndAgentVary_ShouldReadOnlyARunningContainerOrAVmWithItsAgent()
        {
            var fautes = new List<string>();
            foreach (var (type, running, agent, expected) in ReadsLive_WhenTypeStateAndAgentVary_ShouldReadOnlyARunningContainerOrAVmWithItsAgentCases)
            {
                try { Check(type, running, agent, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({type}, {running}, {agent}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(GuestType type, bool running, bool? agent, bool expected)
            {
                Assert.That(GuestIpRules.ReadsLive(type, running, agent), Is.EqualTo(expected));
            }
        }

        void AgentSilent_WhenTheAgentIsOnButNoAddressCame_ShouldSayItDoesNotAnswer()
        {
            var fautes = new List<string>();
            foreach (var (type, running, agent, reading, addresses, expected) in AgentSilent_WhenTheAgentIsOnButNoAddressCame_ShouldSayItDoesNotAnswerCases)
            {
                try { Check(type, running, agent, reading, addresses, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({type}, {running}, {agent}, {reading}, {addresses}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(GuestType type, bool running, bool? agent, bool reading, int addresses, bool expected)
            {
                Assert.That(GuestIpRules.AgentSilent(type, running, agent, reading, addresses), Is.EqualTo(expected));
            }
        }

        void Card_WhenNoPublicAddress_ShouldShowTheAgentOneOnly()
        {
            var card = GuestIpRules.Card([new GuestIpAddress("10.0.120.50", "eth0"), new GuestIpAddress("fd00::5", "eth0")]);

            Assert.Multiple(() =>
            {
                Assert.That(card.Public, Is.Null);
                Assert.That(card.Shown.Select(a => a.Address), Is.EqualTo(new[] { "10.0.120.50" }));
                Assert.That(card.Others.Single().Address, Is.EqualTo("fd00::5"));
            });
        }

        void Card_WhenNoAddress_ShouldShowNothing() => Assert.That(GuestIpRules.Card([]).Shown, Is.Empty);
    }

    private static readonly (GuestType type, bool running, bool? agent, bool expected)[] ReadsLive_WhenTypeStateAndAgentVary_ShouldReadOnlyARunningContainerOrAVmWithItsAgentCases =
    [
        (GuestType.Qemu, true, true, true),
        (GuestType.Qemu, true, false, false),
        (GuestType.Qemu, true, null, false),
        (GuestType.Lxc, true, null, true),
        (GuestType.Qemu, false, true, false),
        (GuestType.Lxc, false, null, false),
    ];

    private static readonly (GuestType type, bool running, bool? agent, bool reading, int addresses, bool expected)[] AgentSilent_WhenTheAgentIsOnButNoAddressCame_ShouldSayItDoesNotAnswerCases =
    [
        (GuestType.Qemu, true, true, false, 0, true),
        (GuestType.Qemu, true, true, true, 0, false),
        (GuestType.Qemu, true, true, false, 1, false),
        (GuestType.Qemu, true, false, false, 0, false),
        (GuestType.Qemu, false, true, false, 0, false),
        (GuestType.Lxc, true, null, false, 0, false),
    ];

    [Test]
    public void NoAddressReason_WhenTheGuestIsAContainer_ShouldNotTalkAboutTheQemuAgent()
    {
        Assert.Multiple(() =>
        {
            Assert.That(GuestIpRules.NoAddressReason(GuestType.Lxc, true), Does.Not.Contain("QEMU").And.Not.Contain("VM"));
            Assert.That(GuestIpRules.NoAddressReason(GuestType.Lxc, false), Does.Contain("conteneur"));
            Assert.That(GuestIpRules.NoAddressReason(GuestType.Qemu, true), Does.Contain("agent QEMU"));
            Assert.That(GuestIpRules.NoAddressReason(GuestType.Qemu, false), Is.EqualTo("VM arrêtée"));
        });
    }
}
