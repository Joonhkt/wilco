using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"agent" option of a VM: only the switch changes.</summary>
[TestFixture]
public sealed class GuestAgentRulesTests
{
    private static readonly (string? current, bool enabled, string expected)[] Toggle_ShouldChangeOnlyTheSwitchCases =
    [
        (null, true, "1"),
        ("", false, "0"),
        ("0", true, "1"),
        ("1,fstrim_cloned_disks=1", false, "0,fstrim_cloned_disks=1"),
        ("enabled=1,type=virtio", false, "enabled=0,type=virtio"),
        ("type=isa", true, "1,type=isa"),
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("StatusValues_WhenTheAgentIsMissing_ShouldAddItsFilterValueForAQemuVmOnly", StatusValues_WhenTheAgentIsMissing_ShouldAddItsFilterValueForAQemuVmOnly),
            ("Gaps_WhenTheNetworkReportReadTheVms_ShouldListOptionOffAndSilentAgentsOnly", Gaps_WhenTheNetworkReportReadTheVms_ShouldListOptionOffAndSilentAgentsOnly),
            ("Toggle_ShouldChangeOnlyTheSwitch", Toggle_ShouldChangeOnlyTheSwitch),
            ("""IsEnabled_ShouldReadTheSwitch ("1", true)""", () => IsEnabled_ShouldReadTheSwitch("1", true)),
            ("""IsEnabled_ShouldReadTheSwitch ("enabled=1,type=virtio", true)""", () => IsEnabled_ShouldReadTheSwitch("enabled=1,type=virtio", true)),
            ("""IsEnabled_ShouldReadTheSwitch ("0,fstrim_cloned_disks=1", false)""", () => IsEnabled_ShouldReadTheSwitch("0,fstrim_cloned_disks=1", false)),
            ("""IsEnabled_ShouldReadTheSwitch ("type=isa", false)""", () => IsEnabled_ShouldReadTheSwitch("type=isa", false)),
            ("IsEnabled_ShouldReadTheSwitch (null, false)", () => IsEnabled_ShouldReadTheSwitch(null, false)),
            ("OffersRestart_ShouldOnlyAskForARunningVmThatMayRestart (true, true, true, true)", () => OffersRestart_ShouldOnlyAskForARunningVmThatMayRestart(true, true, true, true)),
            ("OffersRestart_ShouldOnlyAskForARunningVmThatMayRestart (false, true, true, false)", () => OffersRestart_ShouldOnlyAskForARunningVmThatMayRestart(false, true, true, false)),
            ("OffersRestart_ShouldOnlyAskForARunningVmThatMayRestart (true, false, true, false)", () => OffersRestart_ShouldOnlyAskForARunningVmThatMayRestart(true, false, true, false)),
            ("OffersRestart_ShouldOnlyAskForARunningVmThatMayRestart (true, true, false, false)", () => OffersRestart_ShouldOnlyAskForARunningVmThatMayRestart(true, true, false, false)));

        void StatusValues_WhenTheAgentIsMissing_ShouldAddItsFilterValueForAQemuVmOnly()
        {
            var running = new GuestSummary { DatacenterId = "dc1", DatacenterName = "Paris", VmId = 101, Type = GuestType.Qemu, Status = "running" };
            var stopped = running with { Status = "stopped" };
            var lxc = running with { Type = GuestType.Lxc };
            var filter = new HashSet<string> { InventoryFigures.AgentOff };

            Assert.Multiple(() =>
            {
                Assert.That(InventoryFigures.StatusValues(running, InventoryFigures.AgentOff), Is.EqualTo(new[] { "running", InventoryFigures.AgentOff }));
                Assert.That(InventoryFigures.StatusValues(stopped, InventoryFigures.AgentOff), Does.Contain(InventoryFigures.AgentOff), "option lue, VM arrêtée");
                Assert.That(InventoryFigures.StatusValues(running, InventoryFigures.AgentSilent), Does.Contain(InventoryFigures.AgentSilent));
                Assert.That(InventoryFigures.StatusValues(stopped, InventoryFigures.AgentSilent), Is.EqualTo(new[] { "stopped" }), "muet : en marche seulement");
                Assert.That(InventoryFigures.StatusValues(lxc, InventoryFigures.AgentOff), Is.EqualTo(new[] { "running" }), "pas d'agent QEMU dans un conteneur");
                Assert.That(InventoryFigures.StatusValues(running, null), Is.EqualTo(new[] { "running" }));
                Assert.That(SelectionRules.MatchesAny(filter, InventoryFigures.StatusValues(running, InventoryFigures.AgentOff)), Is.True);
            });
        }

        void Gaps_WhenTheNetworkReportReadTheVms_ShouldListOptionOffAndSilentAgentsOnly()
        {
            var facts = new NetworkDatacenterFacts
            {
                Id = "dc1", Name = "Paris",
                Guests =
                [
                    Read(104, GuestType.Qemu, agent: true, silent: true), Read(101, GuestType.Qemu, agent: false), Read(102, GuestType.Qemu, agent: true),
                    Read(103, GuestType.Lxc, agent: null), Read(105, GuestType.Qemu, agent: null, unread: true)
                ]
            };

            Assert.That(GuestAgentRules.Gaps(facts), Is.EqualTo(new[]
            {
                new GuestAgentGapDto(101, InventoryFigures.AgentOff), new GuestAgentGapDto(104, InventoryFigures.AgentSilent)
            }));
        }

        void Toggle_ShouldChangeOnlyTheSwitch()
        {
            var fautes = new List<string>();
            foreach (var (current, enabled, expected) in Toggle_ShouldChangeOnlyTheSwitchCases)
            {
                try { Check(current, enabled, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({current}, {enabled}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? current, bool enabled, string expected)
            {
                Assert.That(GuestAgentRules.Toggle(current, enabled), Is.EqualTo(expected));
            }
        }

        void IsEnabled_ShouldReadTheSwitch(string? value, bool expected) =>
            Assert.That(GuestAgentRules.IsEnabled(value), Is.EqualTo(expected));

        void OffersRestart_ShouldOnlyAskForARunningVmThatMayRestart(bool running, bool canReboot, bool mayPower, bool expected) =>
            Assert.That(GuestAgentRules.OffersRestart(running, canReboot, mayPower), Is.EqualTo(expected));
    }

    private static NetworkGuestFacts Read(int vmId, GuestType type, bool? agent, bool silent = false, bool unread = false) =>
        new() { DatacenterId = "dc1", VmId = vmId, Type = type, Running = true, Agent = agent, AgentSilent = silent, ConfigUnread = unread };
}
