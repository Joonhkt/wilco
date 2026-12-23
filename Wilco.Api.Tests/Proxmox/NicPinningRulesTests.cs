using System.Globalization;
using System.Text.Json;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Physical card names aligned across nodes: place in the bridge or bond, "nicN" target, exclusions, revalidation.</summary>
[TestFixture]
public sealed class NicPinningRulesTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    /// <summary>Test node: vmbr0 (management address, gateway) on a single card with the given name.</summary>
    private static AlignmentNode Lab(string node, string card, string extra = "") => new(node, Json($$"""
        [
          { "iface": "{{card}}", "type": "eth" },
          { "iface": "vmbr0", "type": "bridge", "bridge_ports": "{{card}}", "cidr": "192.0.2.9{{node[^1]}}/24", "gateway": "192.0.2.254" }
          {{extra}}
        ]
        """), new HashSet<string>([$"192.0.2.9{node[^1]}"]));

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Propose_WhenCardsSitInABond_ShouldCompareThemByPositionInTheBond", Propose_WhenCardsSitInABond_ShouldCompareThemByPositionInTheBond),
            ("Propose_WhenAVlanOfTheCardCarriesAnAddress_ShouldExcludeItAsManagement", Propose_WhenAVlanOfTheCardCarriesAnAddress_ShouldExcludeItAsManagement),
            ("Propose_WhenTheCardCarriesAnAddressItself_ShouldExcludeItAsManagement", Propose_WhenTheCardCarriesAnAddressItself_ShouldExcludeItAsManagement),
            ("Check_WhenTheScriptAnswers_ShouldReadToolAndPinnedNames", Check_WhenTheScriptAnswers_ShouldReadToolAndPinnedNames),
            ("Validate_WhenANodeHasOnlyExcludedCards_ShouldRefuseIt", Validate_WhenANodeHasOnlyExcludedCards_ShouldRefuseIt),
            ("Validate_WhenNodesHaveCardsToPin_ShouldKeepTheRequestedOrder", Validate_WhenNodesHaveCardsToPin_ShouldKeepTheRequestedOrder),
            ("Validate_WhenOnlyOneNodeIsChosen_ShouldAcceptTheSubsetAlone", Validate_WhenOnlyOneNodeIsChosen_ShouldAcceptTheSubsetAlone),
            ("Validate_WhenANodeIsOutsideTheProposal_ShouldRefuseIt", Validate_WhenANodeIsOutsideTheProposal_ShouldRefuseIt),
            ("UndoMessage_WhenNothingChanged_ShouldSayNothingToUndo", UndoMessage_WhenNothingChanged_ShouldSayNothingToUndo),
            ("Renamed_WhenTheNetworkShowsTheNewNameOnly_ShouldBeTrue", Renamed_WhenTheNetworkShowsTheNewNameOnly_ShouldBeTrue),
            ("PveMajor_WhenTheVersionIsRead_ShouldGiveTheMajorNumber", PveMajor_WhenTheVersionIsRead_ShouldGiveTheMajorNumber),
            ("StaleNote_WhenTheTargetIsPinnedOnAMissingCard_ShouldSayItsMacWillBeFixed", StaleNote_WhenTheTargetIsPinnedOnAMissingCard_ShouldSayItsMacWillBeFixed),
            ("StillPinned_WhenOnlyTheInstallerStalePinIsLeft_ShouldBeEmpty", StillPinned_WhenOnlyTheInstallerStalePinIsLeft_ShouldBeEmpty),
            ("Propose_WhenTheLabBridgeCardDiffers_ShouldPinTheOthersToTheNicName", Propose_WhenTheLabBridgeCardDiffers_ShouldPinTheOthersToTheNicName),
            ("Propose_WhenTheBridgeIsOvs_ShouldExcludeIt", Propose_WhenTheBridgeIsOvs_ShouldExcludeIt),
            ("Propose_WhenNoNodeUsesANicName_ShouldTargetTheMajorityName", Propose_WhenNoNodeUsesANicName_ShouldTargetTheMajorityName),
            ("Propose_WhenTheNodeHasNoTool_ShouldExcludeIt", Propose_WhenTheNodeHasNoTool_ShouldExcludeIt),
            ("Propose_WhenTheNodeHasPendingChanges_ShouldExcludeIt", Propose_WhenTheNodeHasPendingChanges_ShouldExcludeIt),
            ("Propose_WhenTheTargetNameIsTakenOnTheNode_ShouldExcludeIt", Propose_WhenTheTargetNameIsTakenOnTheNode_ShouldExcludeIt),
            ("Propose_WhenAllNamesMatch_ShouldProposeNothing", Propose_WhenAllNamesMatch_ShouldProposeNothing),
            ("Command_WhenBuilt_ShouldNameTheCardAndTheTarget", Command_WhenBuilt_ShouldNameTheCardAndTheTarget));

        void Propose_WhenCardsSitInABond_ShouldCompareThemByPositionInTheBond()
        {
            static AlignmentNode Bonded(string node, string a, string b) => new(node, Json($$"""
                [
                  { "iface": "{{a}}", "type": "eth" }, { "iface": "{{b}}", "type": "eth" },
                  { "iface": "bond0", "type": "bond", "slaves": "{{a}} {{b}}" },
                  { "iface": "vmbr0", "type": "bridge", "bridge_ports": "bond0", "cidr": "10.0.0.{{node[^1]}}/24" }
                ]
                """), new HashSet<string>());

            var changes = NicPinningRules.Propose([Bonded("pve1", "nic0", "nic1"), Bonded("pve2", "eno1", "eno2")]);

            Assert.That(changes.Select(c => (c.From, c.To, c.Slot)), Is.EqualTo(new[] { ("eno1", "nic0", "vmbr0/0/0"), ("eno2", "nic1", "vmbr0/0/1") }));
        }

        void Propose_WhenAVlanOfTheCardCarriesAnAddress_ShouldExcludeItAsManagement()
        {
            var vlan = new AlignmentNode("pve2", Json("""
                [
                  { "iface": "ens18", "type": "eth" },
                  { "iface": "ens18.100", "type": "vlan", "cidr": "10.0.100.2/24" },
                  { "iface": "vmbr0", "type": "bridge", "bridge_ports": "ens18" }
                ]
                """), new HashSet<string>());

            var changes = NicPinningRules.Propose([Lab("pve1", "nic0"), vlan]);

            Assert.That(changes.Single().Excluded, Is.EqualTo(NicPinExclusion.Management));
        }

        void Propose_WhenTheCardCarriesAnAddressItself_ShouldExcludeItAsManagement()
        {
            var addressed = new AlignmentNode("pve2", Json("""
                [
                  { "iface": "ens18", "type": "eth", "cidr": "10.0.0.2/24", "gateway": "10.0.0.1" },
                  { "iface": "vmbr0", "type": "bridge", "bridge_ports": "ens18" }
                ]
                """), new HashSet<string>());

            var changes = NicPinningRules.Propose([Lab("pve1", "nic0"), addressed]);

            Assert.That(changes.Single().Excluded, Is.EqualTo(NicPinExclusion.Management));
        }

        void Check_WhenTheScriptAnswers_ShouldReadToolAndPinnedNames()
        {
            var (tool, pinned, stale) = NicPinningRules.Check(["tool=1", "pinned=nic0", "pinned=nic1", "stale=nic0"]);

            Assert.Multiple(() =>
            {
                Assert.That(tool, Is.True);
                Assert.That(pinned, Is.EqualTo(new[] { "nic0", "nic1" }));
                Assert.That(stale, Is.EqualTo(new[] { "nic0" }));
            });
        }

        void Validate_WhenANodeHasOnlyExcludedCards_ShouldRefuseIt()
        {
            var proposal = NicPinningRules.Propose([Lab("pve1", "nic0"), Lab("pve2", "ens18") with { Pending = true }, Lab("pve3", "ens18")]);

            var (accepted, refusals) = NicPinningRules.Validate(proposal, ["pve3", "pve2"]);

            Assert.Multiple(() =>
            {
                Assert.That(accepted, Is.Empty);
                Assert.That(refusals.Single(), Does.Contain("pve2"));
            });
        }

        void Validate_WhenNodesHaveCardsToPin_ShouldKeepTheRequestedOrder()
        {
            var proposal = NicPinningRules.Propose([Lab("pve1", "nic0"), Lab("pve2", "ens18"), Lab("pve3", "ens18")]);

            var (accepted, refusals) = NicPinningRules.Validate(proposal, ["pve3", "pve2"]);

            Assert.Multiple(() =>
            {
                Assert.That(refusals, Is.Empty);
                Assert.That(accepted.Select(a => a.Node), Is.EqualTo(new[] { "pve3", "pve2" }));
            });
        }

        void Validate_WhenOnlyOneNodeIsChosen_ShouldAcceptTheSubsetAlone()
        {
            var proposal = NicPinningRules.Propose([Lab("pve1", "nic0"), Lab("pve2", "ens18"), Lab("pve3", "ens18")]);

            var (accepted, refusals) = NicPinningRules.Validate(proposal, ["pve3"]);

            Assert.Multiple(() =>
            {
                Assert.That(refusals, Is.Empty);
                Assert.That(accepted.Select(a => a.Node), Is.EqualTo(new[] { "pve3" }));
            });
        }

        void Validate_WhenANodeIsOutsideTheProposal_ShouldRefuseIt()
        {
            var proposal = NicPinningRules.Propose([Lab("pve1", "nic0"), Lab("pve2", "ens18")]);

            var (accepted, refusals) = NicPinningRules.Validate(proposal, ["pve2", "pve9"]);

            Assert.Multiple(() =>
            {
                Assert.That(accepted, Is.Empty);
                Assert.That(refusals.Single(), Does.Contain("pve9"));
            });
        }

        void UndoMessage_WhenNothingChanged_ShouldSayNothingToUndo()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NicPinningRules.UndoMessage("nothing=ens18:nic0\n", "ens18", "nic0"),
                    Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.NicPin_NothingToUndo, "ens18", "nic0")));
                Assert.That(NicPinningRules.UndoMessage("restored=/etc/network/interfaces\nundone=ens18:nic0\n", "ens18", "nic0"),
                    Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.NicPin_Undone, "ens18", "nic0")));
            });
        }

        void Renamed_WhenTheNetworkShowsTheNewNameOnly_ShouldBeTrue()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NicPinningRules.Renamed(Json("""[ { "iface": "nic0", "type": "eth" } ]"""), "ens18", "nic0"), Is.True);
                Assert.That(NicPinningRules.Renamed(Json("""[ { "iface": "ens18", "type": "eth" } ]"""), "ens18", "nic0"), Is.False);
            });
        }

        void PveMajor_WhenTheVersionIsRead_ShouldGiveTheMajorNumber()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NicPinningRules.PveMajor(Json("""{ "version": "9.0.10", "release": "9.0" }""")), Is.EqualTo(9));
                Assert.That(NicPinningRules.PveMajor(Json("""{ "release": "8.4" }""")), Is.Null);
            });
        }

        void StaleNote_WhenTheTargetIsPinnedOnAMissingCard_ShouldSayItsMacWillBeFixed()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NicPinningRules.StaleNote(["nic0"], "nic0"), Does.Contain("nic0"));
                Assert.That(NicPinningRules.StaleNote(["nic1"], "nic0"), Is.Null);
            });
        }

        void StillPinned_WhenOnlyTheInstallerStalePinIsLeft_ShouldBeEmpty()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NicPinningRules.StillPinned(["tool=1", "pinned=nic0", "stale=nic0"], ["nic0"]), Is.Empty);
                Assert.That(NicPinningRules.StillPinned(["tool=1", "pinned=nic0"], ["nic0"]), Is.EqualTo(new[] { "nic0" }));
            });
        }

        void Propose_WhenTheLabBridgeCardDiffers_ShouldPinTheOthersToTheNicName()
        {
            var changes = NicPinningRules.Propose([Lab("pve-demo1", "nic0"), Lab("pve-demo2", "ens18"), Lab("pve-demo3", "ens18")]);

            Assert.That(changes.Select(c => (c.Node, c.From, c.To, c.Excluded)), Is.EqualTo(new[]
            {
                ("pve-demo2", "ens18", "nic0", (NicPinExclusion?)null), ("pve-demo3", "ens18", "nic0", (NicPinExclusion?)null)
            }));
        }

        void Propose_WhenTheBridgeIsOvs_ShouldExcludeIt()
        {
            var ovs = new AlignmentNode("pve2", Json("""
                [ { "iface": "ens18", "type": "eth" }, { "iface": "vmbr0", "type": "OVSBridge", "ovs_ports": "ens18" } ]
                """), new HashSet<string>());

            var changes = NicPinningRules.Propose([Lab("pve1", "nic0"), ovs]);

            Assert.That(changes.Single().Excluded, Is.EqualTo(NicPinExclusion.Ovs));
        }

        void Propose_WhenNoNodeUsesANicName_ShouldTargetTheMajorityName()
        {
            var changes = NicPinningRules.Propose([Lab("pve1", "eno1"), Lab("pve2", "eno1"), Lab("pve3", "ens18")]);

            Assert.That(changes.Select(c => (c.Node, c.From, c.To)), Is.EqualTo(new[] { ("pve3", "ens18", "eno1") }));
        }

        void Propose_WhenTheNodeHasNoTool_ShouldExcludeIt()
        {
            var changes = NicPinningRules.Propose([Lab("pve1", "nic0"), Lab("pve2", "ens18")], new HashSet<string>(["pve2"]));

            Assert.That(changes.Single().Excluded, Is.EqualTo(NicPinExclusion.NoTool));
        }

        void Propose_WhenTheNodeHasPendingChanges_ShouldExcludeIt()
        {
            var changes = NicPinningRules.Propose([Lab("pve1", "nic0"), Lab("pve2", "ens18") with { Pending = true }]);

            Assert.That(changes.Single().Excluded, Is.EqualTo(NicPinExclusion.Pending));
        }

        void Propose_WhenTheTargetNameIsTakenOnTheNode_ShouldExcludeIt()
        {
            var changes = NicPinningRules.Propose([Lab("pve1", "nic0"), Lab("pve2", "ens18", """, { "iface": "nic0", "type": "eth" }""")]);

            Assert.That(changes.Single().Excluded, Is.EqualTo(NicPinExclusion.NameTaken));
        }

        void Propose_WhenAllNamesMatch_ShouldProposeNothing()
        {
            Assert.That(NicPinningRules.Propose([Lab("pve1", "nic0"), Lab("pve2", "nic0")]), Is.Empty);
        }

        void Command_WhenBuilt_ShouldNameTheCardAndTheTarget()
        {
            Assert.That(NicPinningRules.Command("ens18", "nic0"), Is.EqualTo("pve-network-interface-pinning generate --interface ens18 --target-name nic0"));
        }
    }
}

/// <summary>"nic-pin" of the SSH key script: argument with a strict pattern, a single card, never shell concatenation.</summary>
[TestFixture]
public sealed class NodeSshNicPinTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Script_WhenBuilt_ShouldValidateNicPinStrictlyAndPassArgumentsQuoted", Script_WhenBuilt_ShouldValidateNicPinStrictlyAndPassArgumentsQuoted),
            ("Commands_WhenClassified_ShouldArmPinAndReadCheck", Commands_WhenClassified_ShouldArmPinAndReadCheck),
            ("""NicPinArgument_WhenNamesAreGiven_ShouldOnlyAcceptTheStrictPattern ("ens18", "nic0", "ens18:nic0")""", () => NicPinArgument_WhenNamesAreGiven_ShouldOnlyAcceptTheStrictPattern("ens18", "nic0", "ens18:nic0")),
            ("""NicPinArgument_WhenNamesAreGiven_ShouldOnlyAcceptTheStrictPattern ("ens18", "ens18", null)""", () => NicPinArgument_WhenNamesAreGiven_ShouldOnlyAcceptTheStrictPattern("ens18", "ens18", null)),
            ("""NicPinArgument_WhenNamesAreGiven_ShouldOnlyAcceptTheStrictPattern ("ens18;reboot", "nic0", null)""", () => NicPinArgument_WhenNamesAreGiven_ShouldOnlyAcceptTheStrictPattern("ens18;reboot", "nic0", null)),
            ("""NicPinArgument_WhenNamesAreGiven_ShouldOnlyAcceptTheStrictPattern ("ens18", "nic0 --prefix x", null)""", () => NicPinArgument_WhenNamesAreGiven_ShouldOnlyAcceptTheStrictPattern("ens18", "nic0 --prefix x", null)),
            ("""NicPinArgument_WhenNamesAreGiven_ShouldOnlyAcceptTheStrictPattern ("ens18", "$(id)", null)""", () => NicPinArgument_WhenNamesAreGiven_ShouldOnlyAcceptTheStrictPattern("ens18", "$(id)", null)),
            ("""NicPinArgument_WhenNamesAreGiven_ShouldOnlyAcceptTheStrictPattern ("Ens18", "nic0", null)""", () => NicPinArgument_WhenNamesAreGiven_ShouldOnlyAcceptTheStrictPattern("Ens18", "nic0", null)),
            ("""NicPinArgument_WhenNamesAreGiven_ShouldOnlyAcceptTheStrictPattern ("ens18", "nic0123456789012", null)""", () => NicPinArgument_WhenNamesAreGiven_ShouldOnlyAcceptTheStrictPattern("ens18", "nic0123456789012", null)));

        void Script_WhenBuilt_ShouldValidateNicPinStrictlyAndPassArgumentsQuoted()
        {
            var script = NodeSshRules.NodeScript();

            Assert.Multiple(() =>
            {
                Assert.That(script, Does.Contain("nic-pin) nic_pair \"$arg\" || refuse; [ \"${SSH_ORIGINAL_COMMAND:-}\" = \"nic-pin $arg\" ] || refuse"));
                Assert.That(script, Does.Contain("pve-network-interface-pinning generate --interface \"$from\" --target-name \"$to\" </dev/null"));
                Assert.That(script, Does.Contain("nic-pin-check) no_arg"));
                Assert.That(script, Does.Contain("nic-pin-verify) nic_pair \"$arg\" || refuse; [ \"${SSH_ORIGINAL_COMMAND:-}\" = \"nic-pin-verify $arg\" ] || refuse"));
                Assert.That(script, Does.Contain("nic-pin-undo) nic_pair \"$arg\" || refuse; [ \"${SSH_ORIGINAL_COMMAND:-}\" = \"nic-pin-undo $arg\" ] || refuse"));
                // Backup before the tool, never an older one: pointer removed first, written once the copy is made.
                Assert.That(script.IndexOf("rm -f \"$nic_saved/last-$from-$to\"", StringComparison.Ordinal),
                    Is.LessThan(script.IndexOf("cp -p /etc/network/interfaces \"$saved/interfaces\"", StringComparison.Ordinal)));
                Assert.That(script.IndexOf("cp -p /etc/network/interfaces \"$saved/interfaces\"", StringComparison.Ordinal),
                    Is.LessThan(script.IndexOf("timeout 120 pve-network-interface-pinning", StringComparison.Ordinal)));
                // Stale .link kept in the backup before being fixed, restored (never removed) by the rollback.
                Assert.That(script.IndexOf("cp -p \"$stale\" \"$saved/link-orig\"", StringComparison.Ordinal),
                    Is.LessThan(script.IndexOf("sed \"s/^MACAddress=.*/MACAddress=$mac/\" \"$saved/link-orig\" > \"$stale\"", StringComparison.Ordinal)));
                Assert.That(script, Does.Contain("cat \"$saved/link-orig\" > \"$orig\""));
            });
        }

        void Commands_WhenClassified_ShouldArmPinAndReadCheck()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.NicPin), Is.True);
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.NicPinCheck), Is.False);
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.NicPinVerify), Is.False);
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.NicPinUndo), Is.True);
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.NicPinUndo), Is.EqualTo(44));
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.NicPin), Is.EqualTo(44));
                Assert.That(NodeSshRules.Wire(NodeSshCommand.NicPin, "ens18:nic0"), Is.EqualTo("nic-pin ens18:nic0"));
            });
        }

        void NicPinArgument_WhenNamesAreGiven_ShouldOnlyAcceptTheStrictPattern(string from, string to, string? expected)
        {
            Assert.That(NodeSshRules.NicPinArgument(from, to), Is.EqualTo(expected));
        }
    }
}

/// <summary>Health, "Network with different names": the gap comes from the bridges, the cards, or both.</summary>
[TestFixture]
public sealed class InterfaceGapKindTests
{
    private static IReadOnlyList<HostInterface> Host(string card, string bridge) =>
        [new HostInterface(card, "eth", 1500, []), new HostInterface(bridge, "bridge", 1500, [card])];

    private static NameGapKind? Kind(params (string Node, IReadOnlyList<HostInterface> Interfaces)[] hosts)
    {
        var byNode = hosts.ToDictionary(h => h.Node, h => h.Interfaces);
        return HostRules.InterfaceGapKind(HostRules.InterfaceGaps(byNode), byNode);
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("InterfaceGapKind_WhenOnlyTheCardDiffers_ShouldSayCards", InterfaceGapKind_WhenOnlyTheCardDiffers_ShouldSayCards),
            ("InterfaceGapKind_WhenOnlyTheBridgeDiffers_ShouldSayBridges", InterfaceGapKind_WhenOnlyTheBridgeDiffers_ShouldSayBridges),
            ("InterfaceGapKind_WhenBothDiffer_ShouldSayBoth", InterfaceGapKind_WhenBothDiffer_ShouldSayBoth),
            ("InterfaceGapKind_WhenNamesMatch_ShouldBeNull", InterfaceGapKind_WhenNamesMatch_ShouldBeNull));

        void InterfaceGapKind_WhenOnlyTheCardDiffers_ShouldSayCards()
        {
            Assert.That(Kind(("pve-demo1", Host("nic0", "vmbr0")), ("pve-demo2", Host("ens18", "vmbr0")), ("pve-demo3", Host("ens18", "vmbr0"))),
                Is.EqualTo(NameGapKind.Cards));
        }

        void InterfaceGapKind_WhenOnlyTheBridgeDiffers_ShouldSayBridges()
        {
            Assert.That(Kind(("pve1", Host("nic0", "vmbr0")), ("pve2", Host("nic0", "vmbr7"))), Is.EqualTo(NameGapKind.Bridges));
        }

        void InterfaceGapKind_WhenBothDiffer_ShouldSayBoth()
        {
            Assert.That(Kind(("pve1", Host("nic0", "vmbr0")), ("pve2", Host("ens18", "vmbr7"))), Is.EqualTo(NameGapKind.Both));
        }

        void InterfaceGapKind_WhenNamesMatch_ShouldBeNull()
        {
            Assert.That(Kind(("pve1", Host("nic0", "vmbr0")), ("pve2", Host("nic0", "vmbr0"))), Is.Null);
        }
    }
}
