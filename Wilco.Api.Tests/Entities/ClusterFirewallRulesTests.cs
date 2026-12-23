using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClusterFirewallRulesTests
{
    private const string WilcoIp = "172.21.3.2";

    private static FirewallState State(bool enabled, string policyIn, params FirewallRuleDto[] rules) =>
        new(enabled, policyIn, rules.Select((r, i) => r with { Pos = i }).ToList(), [], [], new Dictionary<string, IReadOnlyList<FirewallRuleDto>>());

    private static FirewallRuleDto Accept(string? source = null, string? proto = "tcp", string? dport = null, string? macro = null) =>
        new() { Type = "in", Action = "ACCEPT", Enabled = true, Source = source, Proto = macro is null ? proto : null, Dport = dport, Macro = macro };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Endpoint_WhenTypedInTheForm_ShouldRefuseAnUnreadableAddressAtOnce", Endpoint_WhenTypedInTheForm_ShouldRefuseAnUnreadableAddressAtOnce),
            ("Validator_WhenASourceNamesAnUnknownAlias_ShouldRefuseInFrenchBeforeProxmox", Validator_WhenASourceNamesAnUnknownAlias_ShouldRefuseInFrenchBeforeProxmox),
            ("Validator_WhenASourceNamesAnUnknownList_ShouldRefuseInFrenchBeforeProxmox", Validator_WhenASourceNamesAnUnknownList_ShouldRefuseInFrenchBeforeProxmox),
            ("AliasAndIpSetUsers_WhenStillCited_ShouldNameTheRulesGroupsAndLists", AliasAndIpSetUsers_WhenStillCited_ShouldNameTheRulesGroupsAndLists),
            ("OpensSshToAll_WhenAcceptFromAnySourceOnPort22_ShouldFlagOnlyThoseRules", OpensSshToAll_WhenAcceptFromAnySourceOnPort22_ShouldFlagOnlyThoseRules),
            ("Access_WhenTheWilcoIsInAnAliasOrAListWithoutExclusion_ShouldAllow", Access_WhenTheWilcoIsInAnAliasOrAListWithoutExclusion_ShouldAllow),
            ("CephRuleMissing_WhenNoRuleOpensCephFromTheClusterNetwork_ShouldBeTrue", CephRuleMissing_WhenNoRuleOpensCephFromTheClusterNetwork_ShouldBeTrue),
            ("Duplicate_ShouldFindTheSameRuleWhateverItsStateOrComment", Duplicate_ShouldFindTheSameRuleWhateverItsStateOrComment),
            ("Validator_WhenProxmoxListsItsMacros_ShouldCheckAgainstThatList", Validator_WhenProxmoxListsItsMacros_ShouldCheckAgainstThatList),
            ("Access_WhenTheWilcoIsInTheClusterNetwork_ShouldAllowGuiAndSshLikeProxmox", Access_WhenTheWilcoIsInTheClusterNetwork_ShouldAllowGuiAndSshLikeProxmox),
            ("Address_ShouldAcceptOnlyReadableAddressesAliasesAndLists", Address_ShouldAcceptOnlyReadableAddressesAliasesAndLists),
            ("ParseRange_WhenReadingAddresses_ShouldAcceptCidrAndRangesOnly", ParseRange_WhenReadingAddresses_ShouldAcceptCidrAndRangesOnly),
            ("Validator_WhenARuleIsMalformed_ShouldNameTheField", Validator_WhenARuleIsMalformed_ShouldNameTheField),
            ("Ports_WhenANumberIsOutOfRange_ShouldRefuseBeforeProxmox", Ports_WhenANumberIsOutOfRange_ShouldRefuseBeforeProxmox),
            ("HasEntry_WhenTheAddressIsAlreadyInTheList_ShouldSayItBeforeProxmox", HasEntry_WhenTheAddressIsAlreadyInTheList_ShouldSayItBeforeProxmox),
            ("HasAlias_WhenOnlyTheCaseDiffers_ShouldSayItBeforeProxmox", HasAlias_WhenOnlyTheCaseDiffers_ShouldSayItBeforeProxmox),
            ("HasIpSet_WhenOnlyTheCaseDiffers_ShouldRefuseInsteadOfSayingChanged", HasIpSet_WhenOnlyTheCaseDiffers_ShouldRefuseInsteadOfSayingChanged),
            ("AccessRules_WhenOnlySshIsAllowed_ShouldProposeTheInterfaceRule", AccessRules_WhenOnlySshIsAllowed_ShouldProposeTheInterfaceRule),
            ("LocalNetwork_WhenAnInterfaceHoldsTheNodeAddress_ShouldReturnItsNetworkUnlessTheAliasOverridesIt", LocalNetwork_WhenAnInterfaceHoldsTheNodeAddress_ShouldReturnItsNetworkUnlessTheAliasOverridesIt),
            ("Validator_WhenTheMacroIsUnknownOrHasPorts_ShouldRefuse", Validator_WhenTheMacroIsUnknownOrHasPorts_ShouldRefuse),
            ("Form_WhenAFieldIsCleared_ShouldAskProxmoxToDeleteIt", Form_WhenAFieldIsCleared_ShouldAskProxmoxToDeleteIt),
            ("Access_WhenTheRuleIsLimitedToASourcePort_ShouldNotCountIt", Access_WhenTheRuleIsLimitedToASourcePort_ShouldNotCountIt),
            ("Lockout_WhenAccessWasAlreadyUncertainOrTheFirewallGoesOff_ShouldNotRefuse", Lockout_WhenAccessWasAlreadyUncertainOrTheFirewallGoesOff_ShouldNotRefuse),
            ("Describe_WhenARuleChanges_ShouldShowItsContentBeforeAndAfter", Describe_WhenARuleChanges_ShouldShowItsContentBeforeAndAfter),
            ("MoveTo_WhenAppliedLikeProxmox_ShouldLandAtTheWantedPosition", MoveTo_WhenAppliedLikeProxmox_ShouldLandAtTheWantedPosition),
            ("Access_WhenTheManagementListHoldsTheWilco_ShouldAllowWhateverTheRules", Access_WhenTheManagementListHoldsTheWilco_ShouldAllowWhateverTheRules),
            ("Access_WhenAGroupRuleIsUsed_ShouldReadTheRulesOfTheGroup", Access_WhenAGroupRuleIsUsed_ShouldReadTheRulesOfTheGroup),
            ("Access_WhenADropComesFirst_ShouldRefuseEvenIfAnAcceptFollows", Access_WhenADropComesFirst_ShouldRefuseEvenIfAnAcceptFollows),
            ("Access_WhenTheRuleIsInactiveOrOutgoing_ShouldIgnoreIt", Access_WhenTheRuleIsInactiveOrOutgoing_ShouldIgnoreIt),
            ("Lockout_WhenEnablingWithoutAccessRules_ShouldRefuseAndNameWhatIsLost", Lockout_WhenEnablingWithoutAccessRules_ShouldRefuseAndNameWhatIsLost),
            ("Lockout_WhenDeletingTheRuleThatLetsTheWilcoIn_ShouldRefuse", Lockout_WhenDeletingTheRuleThatLetsTheWilcoIn_ShouldRefuse),
            ("Access_WhenPolicyDropsAndNoRuleMatches_ShouldRefuseBothPorts", Access_WhenPolicyDropsAndNoRuleMatches_ShouldRefuseBothPorts),
            ("Access_WhenRulesCoverTheWilco_ShouldAllowGuiAndSsh", Access_WhenRulesCoverTheWilco_ShouldAllowGuiAndSsh),
            ("Access_WhenTheAddressIsUnknown_ShouldAllowNothing", Access_WhenTheAddressIsUnknown_ShouldAllowNothing),
            ("Lockout_WhenTheAddressIsUnknown_ShouldRefuseToEnableADroppingFirewall", Lockout_WhenTheAddressIsUnknown_ShouldRefuseToEnableADroppingFirewall));

        void AliasAndIpSetUsers_WhenStillCited_ShouldNameTheRulesGroupsAndLists()
        {
            // Deleting an alias or a list still referenced would make the rule wrong (Proxmox ignores it): deletion is refused along with them.
            var groups = new Dictionary<string, IReadOnlyList<FirewallRuleDto>>
            {
                ["web"] = [Accept("10.0.0.0/8", dport: "443") with { Pos = 0 }, Accept(dport: "80") with { Pos = 1, Dest = "dc/Bastion" }]
            };
            var sets = new List<FirewallIpSetDto>
            {
                new() { Name = "admins", Entries = [new FirewallIpSetEntryDto { Cidr = "bastion" }] }, new() { Name = "vide" }
            };
            var state = new FirewallState(true, "DROP", [Accept("10.0.101.1, bastion", dport: "22") with { Pos = 0 }, Accept("+dc/admins", dport: "8006") with { Pos = 1 }],
                [new FirewallAliasDto { Name = "bastion", Cidr = "10.0.0.5" }], sets, groups);

            Assert.Multiple(() =>
            {
                Assert.That(ClusterFirewallRules.AliasUsers(state, "bastion"), Is.EqualTo(new[] { "règle 0", "groupe web, règle 1", "liste admins" }));
                Assert.That(ClusterFirewallRules.IpSetUsers(state, "admins"), Is.EqualTo(new[] { "règle 1" }));
                Assert.That(ClusterFirewallRules.IpSetUsers(state, "vide"), Is.Empty);
                Assert.That(ClusterFirewallRules.AliasUsers(state, "autre"), Is.Empty);
            });
        }

        void OpensSshToAll_WhenAcceptFromAnySourceOnPort22_ShouldFlagOnlyThoseRules()
        {
            // Firewall tab of a VM: "SSH open to all" flagged; a source, a disabled rule or an "all" rule are not.
            Assert.Multiple(() =>
            {
                Assert.That(ClusterFirewallRules.OpensSshToAll(Accept(macro: "SSH")), Is.True);
                Assert.That(ClusterFirewallRules.OpensSshToAll(Accept(dport: "22")), Is.True);
                Assert.That(ClusterFirewallRules.OpensSshToAll(Accept("0.0.0.0/0", dport: "20:30")), Is.True);
                Assert.That(ClusterFirewallRules.OpensSshToAll(Accept(dport: "80,22")), Is.True);
                Assert.That(ClusterFirewallRules.OpensSshToAll(Accept("10.0.0.0/8", dport: "22")), Is.False);
                Assert.That(ClusterFirewallRules.OpensSshToAll(Accept(dport: "22") with { Enabled = false }), Is.False);
                Assert.That(ClusterFirewallRules.OpensSshToAll(Accept(dport: "22") with { Action = "DROP" }), Is.False);
                Assert.That(ClusterFirewallRules.OpensSshToAll(Accept(dport: "22") with { Type = "out" }), Is.False);
                Assert.That(ClusterFirewallRules.OpensSshToAll(Accept(proto: null)), Is.False);
                Assert.That(ClusterFirewallRules.OpensSshToAll(Accept(dport: "443")), Is.False);
                Assert.That(ClusterFirewallRules.OpensSshToAll(Accept(proto: "udp", dport: "22")), Is.False);
            });
        }

        void Access_WhenTheWilcoIsInAnAliasOrAListWithoutExclusion_ShouldAllow()
        {
            var state = State(true, "DROP", Accept("dc/wilco", dport: "8006"), Accept("+dc/admins", macro: "SSH")) with
            {
                Aliases = [new FirewallAliasDto { Name = "wilco", Cidr = WilcoIp }],
                IpSets = [new FirewallIpSetDto { Name = "admins", Entries = [new FirewallIpSetEntryDto { Cidr = "172.21.3.0/24" }] }]
            };
            var excluded = state with
            {
                IpSets = [new FirewallIpSetDto { Name = "admins", Entries = [new FirewallIpSetEntryDto { Cidr = "172.21.3.0/24" }, new FirewallIpSetEntryDto { Cidr = WilcoIp, NoMatch = true }] }]
            };

            Assert.Multiple(() =>
            {
                Assert.That(ClusterFirewallRules.Access(state, WilcoIp) is { Gui: true, Ssh: true }, Is.True);
                Assert.That(ClusterFirewallRules.Access(excluded, WilcoIp).Ssh, Is.False, "adresse exclue (nomatch)");
            });
        }

        void CephRuleMissing_WhenNoRuleOpensCephFromTheClusterNetwork_ShouldBeTrue()
        {
            var bare = State(true, "DROP", Accept("10.0.100.0/24", dport: "8006")) with { LocalNetwork = "10.0.100.0/24" };
            var macro = bare with { Rules = ClusterFirewallRules.Added(bare.Rules, ClusterFirewallRules.ToRule(ClusterFirewallRules.CephRule("10.0.100.0/24"), 0)) };
            var ports = bare with { Rules = [Accept("10.0.100.0/16", dport: "3300,6789,6800:7300")] };
            var narrow = bare with { Rules = [Accept("10.0.100.5", macro: "Ceph")] };

            Assert.Multiple(() =>
            {
                Assert.That(ClusterFirewallRules.CephRuleMissing(bare), Is.True);
                Assert.That(ClusterFirewallRules.CephRuleMissing(bare with { PolicyIn = "ACCEPT" }), Is.True, "manque dès que l'entrée passe en DROP");
                Assert.That(ClusterFirewallRules.CephRuleMissing(macro), Is.False, "macro Ceph proposée");
                Assert.That(ClusterFirewallRules.CephRuleMissing(ports), Is.False, "ports de Ceph ouverts");
                Assert.That(ClusterFirewallRules.CephRuleMissing(narrow), Is.True, "une seule adresse du réseau");
                Assert.That(ClusterFirewallRules.CephRuleMissing(bare with { LocalNetwork = null }), Is.False, "réseau inconnu : rien à dire");
            });
        }

        void Duplicate_ShouldFindTheSameRuleWhateverItsStateOrComment()
        {
            FirewallRuleDto[] rules =
            [
                new() { Pos = 0, Type = "in", Action = "ACCEPT", Source = "10.0.100.3", Proto = "tcp", Dport = "10050", Enabled = true, Comment = "zabbix" },
                new() { Pos = 1, Type = "in", Action = "ACCEPT", Macro = "SSH" }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(ClusterFirewallRules.Duplicate(rules, new FirewallRuleDto { Type = "in", Action = "ACCEPT", Source = "10.0.100.3", Proto = "tcp", Dport = "10050" }),
                    Is.EqualTo(0));
                Assert.That(ClusterFirewallRules.Duplicate(rules, new FirewallRuleDto { Type = "in", Action = "DROP", Macro = "SSH" }), Is.Null, "autre action");
                Assert.That(ClusterFirewallRules.Duplicate(rules, new FirewallRuleDto { Type = "in", Action = "ACCEPT", Macro = "SSH", Source = "10.0.0.0/8" }), Is.Null);
            });
        }

        void Validator_WhenProxmoxListsItsMacros_ShouldCheckAgainstThatList()
        {
            // Macros read on cluster/firewall/macros: a macro from a newer Proxmox version passes; empty list: the default one.
            var read = new[] { "SSH", "Zabbix" };
            Assert.Multiple(() =>
            {
                Assert.That(FirewallValidator.Rule(new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Macro = "Zabbix" }, read), Is.Null);
                Assert.That(FirewallValidator.Rule(new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Macro = "HTTPS" }, read), Is.EqualTo(Messages.Validation_FirewallMacro));
                Assert.That(FirewallValidator.Rule(new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Macro = "HTTPS" }, []), Is.Null);
                Assert.That(Wilco.Api.Proxmox.ClusterFirewallParsers.Macros(System.Text.Json.JsonDocument.Parse(
                    """[{"macro":"SSH","descr":"Secure shell traffic"},{"macro":"Amanda","descr":"Amanda Backup"},{"descr":"sans nom"}]""").RootElement),
                    Is.EqualTo(new[] { "Amanda", "SSH" }));
            });
        }

        void Access_WhenTheWilcoIsInTheClusterNetwork_ShouldAllowGuiAndSshLikeProxmox()
        {
            var state = State(true, "DROP") with { LocalNetwork = "172.21.3.0/24" };
            var dropFirst = State(true, "DROP", new FirewallRuleDto { Type = "in", Action = "DROP", Enabled = true, Source = WilcoIp }) with
            {
                LocalNetwork = "172.21.3.0/24"
            };

            Assert.Multiple(() =>
            {
                Assert.That(ClusterFirewallRules.Access(state, WilcoIp) is { Gui: true, Ssh: true }, Is.True, "réseau du cluster ouvert d'office");
                Assert.That(ClusterFirewallRules.Access(state with { LocalNetwork = "10.0.100.0/24" }, WilcoIp).Gui, Is.False, "autre réseau");
                Assert.That(ClusterFirewallRules.Access(dropFirst, WilcoIp).Gui, Is.False, "les règles passent avant la liste « management »");
            });
        }

        void Address_ShouldAcceptOnlyReadableAddressesAliasesAndLists()
        {
            var fautes = new List<string>();
            foreach (var (value, valid) in Address_ShouldAcceptOnlyReadableAddressesAliasesAndListsCases)
            {
                try { Check(value, valid); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({value}, {valid}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string value, bool valid)
            {
                Assert.That(FirewallValidator.Address(value), Is.EqualTo(valid));
            }
        }

        void ParseRange_WhenReadingAddresses_ShouldAcceptCidrAndRangesOnly()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClusterFirewallRules.ParseRange("10.0.0.0/24")!.Contains(ClusterFirewallRules.ParseRange("10.0.0.255")!), Is.True);
                Assert.That(ClusterFirewallRules.ParseRange("10.0.1.0/24")!.Contains(ClusterFirewallRules.ParseRange("10.0.0.255")!), Is.False);
                Assert.That(ClusterFirewallRules.ParseRange("10.0.0.1-10.0.0.9", allowDash: true)!.Contains(ClusterFirewallRules.ParseRange("10.0.0.5")!), Is.True);
                Assert.That(ClusterFirewallRules.ParseRange("fd00::/64")!.Contains(ClusterFirewallRules.ParseRange("fd00::1")!), Is.True);
                Assert.That(ClusterFirewallRules.ParseRange("10.1"), Is.Null);
                Assert.That(ClusterFirewallRules.ParseRange("10.0.0.0/33"), Is.Null);
                Assert.That(ClusterFirewallRules.ParseRange("bastion"), Is.Null);
            });
        }

        void Validator_WhenARuleIsMalformed_ShouldNameTheField()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FirewallValidator.Rule(new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Proto = "tcp", Dport = "8006", Source = WilcoIp }), Is.Null);
                Assert.That(FirewallValidator.Rule(new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Dport = "8006" }), Is.EqualTo(Messages.Validation_FirewallPorts), "ports sans protocole");
                Assert.That(FirewallValidator.Rule(new FirewallRuleRequest { Type = "in", Action = "ALLOW" }), Is.EqualTo(Messages.Validation_FirewallAction));
                Assert.That(FirewallValidator.Rule(new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Source = "10.0.0.1; rm" }), Is.EqualTo(Messages.Validation_FirewallSource));
                Assert.That(FirewallValidator.Alias(new FirewallAliasRequest { Name = "1x", Cidr = WilcoIp }), Is.EqualTo(Messages.Validation_FirewallName));
                // "New alias" dialog: "Add" greyed out as long as one of the two fields is refused (empty, invalid name, impossible IP).
                Assert.That(FirewallValidator.Alias(new FirewallAliasRequest { Name = "", Cidr = "" }), Is.Not.Null, "formulaire vide");
                Assert.That(FirewallValidator.Alias(new FirewallAliasRequest { Name = "bastion", Cidr = "999.1.1.1" }), Is.EqualTo(Messages.Validation_FirewallCidr), "IP impossible");
                Assert.That(FirewallValidator.Alias(new FirewallAliasRequest { Name = "bastion", Cidr = "10.0.0.5" }), Is.Null);
                Assert.That(FirewallValidator.IpSetEntry(new FirewallIpSetEntryRequest { Cidr = "10.0.0.0/24" }), Is.Null);
                Assert.That(FirewallValidator.IpSetEntry(new FirewallIpSetEntryRequest { Cidr = "pas-une-ip" }), Is.EqualTo(Messages.Validation_FirewallCidr));
            });
        }

        // "99999" went to Proxmox, which answered in English ("invalid port '99999'"); refused here, and while typing.
        void Ports_WhenANumberIsOutOfRange_ShouldRefuseBeforeProxmox()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FirewallValidator.Ports("99999", "tcp"), Is.EqualTo(Messages.Validation_FirewallPorts));
                Assert.That(FirewallValidator.Ports("80,65536", "tcp"), Is.EqualTo(Messages.Validation_FirewallPorts));
                Assert.That(FirewallValidator.Ports("8000:70000", "udp"), Is.EqualTo(Messages.Validation_FirewallPorts));
                Assert.That(FirewallValidator.Ports("99999999999999999999", "tcp"), Is.EqualTo(Messages.Validation_FirewallPorts), "nombre trop long pour un entier");
                Assert.That(FirewallValidator.Ports("8006", null), Is.EqualTo(Messages.Validation_FirewallPorts), "ports sans protocole");
                Assert.That(FirewallValidator.Ports("8006", "icmp"), Is.EqualTo(Messages.Validation_FirewallPorts));
                Assert.That(FirewallValidator.Ports("80:70", "tcp"), Is.EqualTo(Messages.Validation_FirewallPorts), "plage à l'envers : Proxmox répondait « backwards range »");
                Assert.That(FirewallValidator.Ports("443,9000:8000", "udp"), Is.EqualTo(Messages.Validation_FirewallPorts));
                Assert.That(FirewallValidator.Ports("80:80", "tcp"), Is.Null, "plage d'un seul port");
                Assert.That(FirewallValidator.Ports("80,443", "tcp"), Is.Null);
                Assert.That(FirewallValidator.Ports("8000:8100,65535", "udp"), Is.Null);
                Assert.That(FirewallValidator.Ports("ssh", "tcp"), Is.Null, "nom de service de Proxmox");
                Assert.That(FirewallValidator.Ports(" ", null), Is.Null, "champ vide");
                Assert.That(FirewallValidator.Rule(new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Proto = "tcp", Dport = "99999" }), Is.EqualTo(Messages.Validation_FirewallPorts));
            });
        }

        // Adding 10.99.0.0/24 twice to a list let Proxmox answer "address '…' already exists".
        void HasEntry_WhenTheAddressIsAlreadyInTheList_ShouldSayItBeforeProxmox()
        {
            var set = new FirewallIpSetDto { Name = "admins", Entries = [new FirewallIpSetEntryDto { Cidr = "10.99.0.0/24" }, new FirewallIpSetEntryDto { Cidr = "Bastion" }] };

            Assert.Multiple(() =>
            {
                Assert.That(ClusterFirewallRules.HasEntry(set, "10.99.0.0/24"), Is.True);
                Assert.That(ClusterFirewallRules.HasEntry(set, " 10.99.0.0/24 "), Is.True, "espaces autour");
                Assert.That(ClusterFirewallRules.HasEntry(set, "bastion"), Is.True, "alias : casse ignorée comme Proxmox");
                Assert.That(ClusterFirewallRules.HasEntry(set, "10.99.0.1/24"), Is.True, "même réseau écrit avec une adresse d'hôte : Proxmox le range en 10.99.0.0/24");
                Assert.That(ClusterFirewallRules.HasEntry(new FirewallIpSetDto { Name = "hotes", Entries = [new FirewallIpSetEntryDto { Cidr = "10.99.0.5" }] }, "10.99.0.5/32"), Is.True);
                Assert.That(ClusterFirewallRules.HasEntry(set, "10.99.0.0/25"), Is.False);
                Assert.That(ClusterFirewallRules.HasEntry(new FirewallIpSetDto { Name = "vide" }, "10.99.0.0/24"), Is.False);
            });
        }

        // "F2-DC-ALIAS" after "f2-dc-alias" let Proxmox answer "alias '…' already exists".
        void HasAlias_WhenOnlyTheCaseDiffers_ShouldSayItBeforeProxmox()
        {
            var state = State(true, "DROP") with { Aliases = [new FirewallAliasDto { Name = "bastion", Cidr = "10.99.0.5" }] };

            Assert.Multiple(() =>
            {
                Assert.That(ClusterFirewallRules.HasAlias(state, "bastion"), Is.True);
                Assert.That(ClusterFirewallRules.HasAlias(state, "BASTION"), Is.True);
                Assert.That(ClusterFirewallRules.HasAlias(state, "bastion2"), Is.False);
            });
        }

        // "F2-DC-SET" after "f2-dc-set": Proxmox created nothing, the application said "Firewall changed.".
        void HasIpSet_WhenOnlyTheCaseDiffers_ShouldRefuseInsteadOfSayingChanged()
        {
            var state = State(true, "DROP") with { IpSets = [new FirewallIpSetDto { Name = "admins" }] };

            Assert.Multiple(() =>
            {
                Assert.That(ClusterFirewallRules.HasIpSet(state, "admins"), Is.True);
                Assert.That(ClusterFirewallRules.HasIpSet(state, "ADMINS"), Is.True);
                Assert.That(ClusterFirewallRules.HasIpSet(state, "admins2"), Is.False);
            });
        }

        void AccessRules_WhenOnlySshIsAllowed_ShouldProposeTheInterfaceRule()
        {
            var rules = ClusterFirewallRules.AccessRules(new FirewallAccessDto { WilcoAddress = WilcoIp, Ssh = true });
            var after = State(true, "DROP", [.. rules.Select(r => ClusterFirewallRules.ToRule(r, 0))]);

            Assert.Multiple(() =>
            {
                Assert.That(rules, Has.Count.EqualTo(1));
                Assert.That(rules[0] is { Action: "ACCEPT", Source: WilcoIp, Proto: "tcp", Dport: "8006" }, Is.True);
                Assert.That(ClusterFirewallRules.Access(after, WilcoIp).Gui, Is.True, "la règle proposée suffit");
                Assert.That(ClusterFirewallRules.AccessRules(new FirewallAccessDto()), Is.Empty, "adresse inconnue : rien");
            });
        }

        void LocalNetwork_WhenAnInterfaceHoldsTheNodeAddress_ShouldReturnItsNetworkUnlessTheAliasOverridesIt()
        {
            string?[] cidrs = ["10.0.120.11/24", null, "10.0.100.11/24"];
            FirewallAliasDto[] alias = [new() { Name = "local_network", Cidr = "10.0.100.0/16" }];

            Assert.Multiple(() =>
            {
                Assert.That(ClusterFirewallRules.LocalNetwork("10.0.100.11", cidrs, []), Is.EqualTo("10.0.100.0/24"));
                Assert.That(ClusterFirewallRules.LocalNetwork("10.0.100.11", cidrs, alias), Is.EqualTo("10.0.100.0/16"), "alias local_network de Proxmox");
                Assert.That(ClusterFirewallRules.LocalNetwork("10.9.0.1", cidrs, []), Is.Null);
                Assert.That(ClusterFirewallRules.LocalNetwork(null, cidrs, []), Is.Null);
            });
        }

        // 10.0.102.300 or 999.1.1.1 as a source passed without a message; the dialog checks while typing.
        void Endpoint_WhenTypedInTheForm_ShouldRefuseAnUnreadableAddressAtOnce()
        {
            string[] aliases = ["bastion"];
            string[] sets = ["admins"];
            Assert.Multiple(() =>
            {
                Assert.That(FirewallValidator.Endpoint("10.0.102.300", source: true), Is.EqualTo(Messages.Validation_FirewallSource));
                Assert.That(FirewallValidator.Endpoint("999.1.1.1", source: true), Is.EqualTo(Messages.Validation_FirewallSource));
                Assert.That(FirewallValidator.Endpoint("999.1.1.1", source: false), Is.EqualTo(Messages.Validation_FirewallDest));
                Assert.That(FirewallValidator.Endpoint("10.0.102.3,10.0.102.300", source: true), Is.EqualTo(Messages.Validation_FirewallSource));
                Assert.That(FirewallValidator.Endpoint("", source: true), Is.Null, "vide : tous");
                Assert.That(FirewallValidator.Endpoint("10.0.102.3", source: true), Is.Null);
                Assert.That(FirewallValidator.Endpoint("10.0.0.0/24", source: true), Is.Null);
                Assert.That(FirewallValidator.Endpoint("10.0.0.1-10.0.0.9", source: true), Is.Null);
                Assert.That(FirewallValidator.Endpoint("bastion,+admins", source: true, aliases, sets), Is.Null);
                Assert.That(FirewallValidator.Endpoint("nope", source: true, aliases, sets), Does.Contain("nope"));
                Assert.That(FirewallValidator.Endpoint("+nope", source: true, aliases, sets), Does.Contain("nope"));
            });
        }

        void Validator_WhenASourceNamesAnUnknownAlias_ShouldRefuseInFrenchBeforeProxmox()
        {
            string[] known = ["bastion", "web"];
            Assert.Multiple(() =>
            {
                Assert.That(FirewallValidator.Rule(new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Source = "xyz" }, null, known), Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Validation_FirewallAliasUnknown, "xyz")));
                Assert.That(FirewallValidator.Rule(new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Source = "10.0.0.1,dc/nope" }, null, known), Does.Contain("nope"));
                Assert.That(FirewallValidator.Rule(new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Source = "Bastion,guest/web,+liste,10.0.100.0/24,fd00::1" }, null, known), Is.Null);
                Assert.That(FirewallValidator.Rule(new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Source = "xyz" }, null, null), Is.Null, "alias non lus : Proxmox tranche");
            });
        }

        void Validator_WhenASourceNamesAnUnknownList_ShouldRefuseInFrenchBeforeProxmox()
        {
            string[] sets = ["admins"];
            Assert.Multiple(() =>
            {
                Assert.That(FirewallValidator.Rule(new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Source = "+inconnue" }, null, null, sets), Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Validation_FirewallIpSetUnknown, "inconnue")));
                Assert.That(FirewallValidator.Rule(new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Source = "+Admins,+dc/admins,10.0.0.1" }, null, null, sets), Is.Null);
                Assert.That(FirewallValidator.Rule(new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Source = "+inconnue" }, null, null, null), Is.Null, "listes non lues : Proxmox tranche");
            });
        }

        void Validator_WhenTheMacroIsUnknownOrHasPorts_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FirewallValidator.Rule(new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Macro = "zabbix", Source = "10.0.100.3" }), Is.EqualTo(Messages.Validation_FirewallMacro));
                Assert.That(FirewallValidator.Rule(new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Macro = "SSH", Proto = "tcp", Dport = "10050" }), Is.EqualTo(Messages.Validation_FirewallMacroWithPorts),
                    "le port disparaissait derrière la macro");
                Assert.That(FirewallValidator.Rule(new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Macro = "SSH", Source = "10.0.100.0/24" }), Is.Null);
                Assert.That(FirewallValidator.Rule(new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Source = "10.0.100.300", Proto = "tcp", Dport = "10050" }), Is.EqualTo(Messages.Validation_FirewallSource));
            });
        }

        void Form_WhenAFieldIsCleared_ShouldAskProxmoxToDeleteIt()
        {
            var current = Accept("10.0.0.0/24", dport: "22") with { Comment = "ssh" };
            var form = ClusterFirewallRules.Form(new FirewallRuleRequest { Type = "in", Action = "DROP", Enabled = false, Proto = "tcp", Dport = "22" }, current);

            Assert.Multiple(() =>
            {
                Assert.That(form, Does.Contain(new KeyValuePair<string, string?>("enable", "0")));
                Assert.That(form, Does.Contain(new KeyValuePair<string, string?>("action", "DROP")));
                Assert.That(form, Does.Contain(new KeyValuePair<string, string?>("delete", "source,comment")));
            });
        }

        void Access_WhenTheRuleIsLimitedToASourcePort_ShouldNotCountIt()
        {
            // Wilco's source port is ephemeral: a "sport" rule does not let it through for sure, nor does it always block it.
            var accept = Accept(WilcoIp, dport: "8006") with { Sport = "1024" };
            var drop = new FirewallRuleDto { Type = "in", Action = "DROP", Enabled = true, Source = WilcoIp, Proto = "tcp", Sport = "1024" };

            Assert.Multiple(() =>
            {
                Assert.That(ClusterFirewallRules.Access(State(true, "DROP", accept), WilcoIp).Gui, Is.False);
                Assert.That(ClusterFirewallRules.Access(State(true, "ACCEPT", drop), WilcoIp).Gui, Is.True);
            });
        }

        void Lockout_WhenAccessWasAlreadyUncertainOrTheFirewallGoesOff_ShouldNotRefuse()
        {
            var blocked = State(true, "DROP", Accept("10.0.100.0/24"));
            var edited = blocked with { Rules = ClusterFirewallRules.Added(blocked.Rules, Accept("172.22.0.0/24")) };

            Assert.Multiple(() =>
            {
                Assert.That(ClusterFirewallRules.Lockout(blocked, edited, WilcoIp), Is.Null, "rien d'aggravé");
                Assert.That(ClusterFirewallRules.Lockout(blocked, blocked with { Enabled = false }, WilcoIp), Is.Null, "éteindre ne coupe rien");
            });
        }

        void Describe_WhenARuleChanges_ShouldShowItsContentBeforeAndAfter()
        {
            var before = Accept("10.0.100.0/24", dport: "8006") with { Comment = "admin" };
            var after = before with { Action = "DROP" };

            Assert.Multiple(() =>
            {
                Assert.That(ClusterFirewallRules.Describe(before), Is.EqualTo("IN ACCEPT 10.0.100.0/24 → tcp/8006 « admin »"));
                Assert.That(ClusterFirewallRules.DescribeChange(before, after), Is.EqualTo("IN ACCEPT 10.0.100.0/24 → tcp/8006 « admin » ⇒ IN DROP 10.0.100.0/24 → tcp/8006 « admin »"));
            });
        }

        void MoveTo_WhenAppliedLikeProxmox_ShouldLandAtTheWantedPosition()
        {
            var rules = Enumerable.Range(0, 4).Select(i => Named($"r{i}") with { Pos = i }).ToList();

            foreach (var (pos, to) in new[] { (0, 2), (0, 3), (3, 0), (2, 1), (1, 3) })
            {
                var moveto = ClusterFirewallRules.MoveTo(pos, to);
                Assert.That(ProxmoxMove(rules, pos, moveto).Select(r => r.Comment), Is.EqualTo(ClusterFirewallRules.Moved(rules, pos, to).Select(r => r.Comment)),
                    $"{pos} → {to}");
            }
        }

        void Access_WhenTheManagementListHoldsTheWilco_ShouldAllowWhateverTheRules()
        {
            var state = State(true, "DROP") with
            {
                IpSets = [new FirewallIpSetDto { Name = ClusterFirewallRules.ManagementSet, Entries = [new FirewallIpSetEntryDto { Cidr = WilcoIp }] }]
            };

            Assert.That(ClusterFirewallRules.Access(state, WilcoIp) is { Gui: true, Ssh: true }, Is.True);
        }

        void Access_WhenAGroupRuleIsUsed_ShouldReadTheRulesOfTheGroup()
        {
            var state = State(true, "DROP", new FirewallRuleDto { Type = "group", Action = "admin", Enabled = true }) with
            {
                Groups = new Dictionary<string, IReadOnlyList<FirewallRuleDto>> { ["admin"] = [Accept(WilcoIp)] }
            };

            Assert.That(ClusterFirewallRules.Access(state, WilcoIp) is { Gui: true, Ssh: true }, Is.True, "tcp sans port : tous les ports");
        }

        void Access_WhenADropComesFirst_ShouldRefuseEvenIfAnAcceptFollows()
        {
            var drop = new FirewallRuleDto { Type = "in", Action = "DROP", Enabled = true, Source = WilcoIp };
            var access = ClusterFirewallRules.Access(State(true, "ACCEPT", drop, Accept(WilcoIp, dport: "8006")), WilcoIp);

            Assert.That(access.Gui, Is.False);
        }

        void Access_WhenTheRuleIsInactiveOrOutgoing_ShouldIgnoreIt()
        {
            var inactive = Accept(WilcoIp, dport: "8006") with { Enabled = false };
            var outgoing = Accept(WilcoIp, dport: "8006") with { Type = "out" };

            Assert.That(ClusterFirewallRules.Access(State(true, "DROP", inactive, outgoing), WilcoIp).Gui, Is.False);
        }

        void Lockout_WhenEnablingWithoutAccessRules_ShouldRefuseAndNameWhatIsLost()
        {
            var rules = new[] { Accept(macro: "SSH") };
            var refusal = ClusterFirewallRules.Lockout(State(false, "DROP", rules), State(true, "DROP", rules), WilcoIp);

            Assert.That(refusal, Does.Contain(WilcoIp).And.Contain(Messages.Firewall_Lockout_Gui).And.Not.Contain(Messages.Firewall_Lockout_Both));
        }

        void Lockout_WhenDeletingTheRuleThatLetsTheWilcoIn_ShouldRefuse()
        {
            var before = State(true, "DROP", Accept(WilcoIp));
            var after = before with { Rules = ClusterFirewallRules.Removed(before.Rules, 0) };

            Assert.That(ClusterFirewallRules.Lockout(before, after, WilcoIp), Does.StartWith("Refusé : wilco (172.21.3.2) perdrait l'interface (8006) et SSH"));
        }

        void Access_WhenPolicyDropsAndNoRuleMatches_ShouldRefuseBothPorts()
        {
            var access = ClusterFirewallRules.Access(State(true, "DROP", Accept("10.0.100.0/24", dport: "8006")), WilcoIp);

            Assert.That(access is { Gui: false, Ssh: false, Missing: true }, Is.True);
        }

        void Access_WhenRulesCoverTheWilco_ShouldAllowGuiAndSsh()
        {
            var access = ClusterFirewallRules.Access(State(true, "DROP", Accept("172.21.3.0/24", dport: "8000:8010"), Accept(macro: "SSH")), WilcoIp);

            Assert.That(access is { Gui: true, Ssh: true, Missing: false }, Is.True);
        }

        void Access_WhenTheAddressIsUnknown_ShouldAllowNothing()
        {
            Assert.That(ClusterFirewallRules.Access(State(true, "ACCEPT"), null) is { Gui: false, Ssh: false, WilcoAddress: null }, Is.True);
        }

        void Lockout_WhenTheAddressIsUnknown_ShouldRefuseToEnableADroppingFirewall()
        {
            Assert.That(ClusterFirewallRules.Lockout(State(false, "DROP"), State(true, "DROP"), null), Is.EqualTo(Messages.Firewall_Lockout_NoAddress));
        }
    }

    private static readonly (string value, bool valid)[] Address_ShouldAcceptOnlyReadableAddressesAliasesAndListsCases =
    [
        ("10.0.100.300", false),
        ("10.0.100.0/33", false),
        ("10.0.100.3", true),
        ("10.0.100.0/24,192.168.1.10-192.168.1.20", true),
        ("+management,dc/bastion,guest/web", true),
        ("+dc/1liste", false),
        ("fd00::1/64", true),
    ];

    /// <summary>"moveto" as Proxmox's code applies it (PVE::API2::Firewall::Rules).</summary>
    private static List<FirewallRuleDto> ProxmoxMove(IReadOnlyList<FirewallRuleDto> rules, int pos, int moveto)
    {
        var moved = new List<FirewallRuleDto>();
        for (var i = 0; i < rules.Count; i++)
        {
            if (i == pos)
                continue;
            if (i == moveto)
                moved.Add(rules[pos]);
            moved.Add(rules[i]);
        }

        if (moveto >= rules.Count)
            moved.Add(rules[pos]);
        return moved;
    }

    private static FirewallRuleDto Named(string comment) => new() { Type = "in", Action = "ACCEPT", Enabled = true, Comment = comment };

    // ------------------------------------------------------------------ cluster flows (qualification R2)

    private const string ClusterNet = "10.1.40.0/24";

    private static FirewallRuleDto In(string action, string? proto = null, string? dport = null, string? source = null, string? macro = null) =>
        new() { Type = "in", Action = action, Enabled = true, Proto = proto, Dport = dport, Source = source, Macro = macro };

    private static FirewallState Cluster(string policyIn, IEnumerable<FirewallRuleDto> rules, bool ceph = false, string policyOut = "ACCEPT",
        IReadOnlyList<string>? backups = null, bool insecure = false) =>
        new(true, policyIn, [.. rules.Select((r, i) => r with { Pos = i })], [], [], new Dictionary<string, IReadOnlyList<FirewallRuleDto>>(), ClusterNet,
            ceph, policyOut, backups, insecure);

    private static FirewallRuleDto[] WilcoAccess => [In("ACCEPT", "tcp", "8006", WilcoIp), In("ACCEPT", source: WilcoIp, macro: "SSH")];

    [Test]
    public void Lockout_WhenARuleDropsEverythingAfterWilcoAccess_ShouldRefuseCuttingCorosync()
    {
        var before = Cluster("ACCEPT", WilcoAccess);
        var refusal = ClusterFirewallRules.Lockout(before, Cluster("ACCEPT", [.. WilcoAccess, In("DROP")]), WilcoIp);
        Assert.That(refusal, Does.Contain("5405"));
    }

    [Test]
    public void Lockout_WhenARuleDropsCorosyncPorts_ShouldRefuseAndNameCorosyncOnly()
    {
        var lost = ClusterFirewallRules.ClusterFlowsLost(Cluster("ACCEPT", WilcoAccess), Cluster("ACCEPT", [.. WilcoAccess, In("DROP", "udp", "5405:5412")]));
        Assert.That(lost, Is.EqualTo(new[] { Messages.Firewall_Flow_Corosync }));
        Assert.That(ClusterFirewallRules.Lockout(Cluster("ACCEPT", WilcoAccess), Cluster("ACCEPT", [.. WilcoAccess, In("DROP", "udp", "5405:5412")]), WilcoIp),
            Is.Not.Null);
    }

    [Test]
    public void ClusterFlowsLost_WhenPolicyInBecomesDrop_ShouldKeepCorosyncApiAndSshOpenedByProxmox()
    {
        Assert.That(ClusterFirewallRules.ClusterFlowsLost(Cluster("ACCEPT", WilcoAccess), Cluster("DROP", WilcoAccess)), Is.Empty);
    }

    [Test]
    public void Lockout_WhenPolicyInBecomesDropWithoutACephRule_ShouldRefuseCuttingCeph()
    {
        var refusal = ClusterFirewallRules.Lockout(Cluster("ACCEPT", WilcoAccess, ceph: true), Cluster("DROP", WilcoAccess, ceph: true), WilcoIp);
        Assert.That(refusal, Does.Contain("6789"));
    }

    [Test]
    public void ClusterFlowsLost_WhenTheCephRuleIsFirst_ShouldAcceptPolicyDrop()
    {
        FirewallRuleDto[] rules = [In("ACCEPT", source: ClusterNet, macro: "Ceph"), .. WilcoAccess];
        Assert.That(ClusterFirewallRules.ClusterFlowsLost(Cluster("ACCEPT", rules, ceph: true), Cluster("DROP", rules, ceph: true)), Is.Empty);
    }

    [Test]
    public void ClusterFlowsLost_WhenTheFirewallIsTurnedOnWithPolicyDropOnCeph_ShouldNameCeph()
    {
        var off = Cluster("DROP", WilcoAccess, ceph: true) with { Enabled = false };
        Assert.That(ClusterFirewallRules.ClusterFlowsLost(off, Cluster("DROP", WilcoAccess, ceph: true)), Is.EqualTo(new[] { Messages.Firewall_Flow_Ceph }));
    }

    [Test]
    public void ClusterFlowsLost_WhenASecurityGroupDropsSshFromTheClusterNetwork_ShouldNameSsh()
    {
        var groups = new Dictionary<string, IReadOnlyList<FirewallRuleDto>> { ["hard"] = [In("DROP", "tcp", "22", "+lan")] };
        var sets = new List<FirewallIpSetDto> { new() { Name = "lan", Entries = [new() { Cidr = ClusterNet }] } };
        var before = Cluster("ACCEPT", WilcoAccess) with { Groups = groups, IpSets = sets };
        var after = before with { Rules = [.. WilcoAccess, new FirewallRuleDto { Pos = 2, Type = "group", Action = "hard", Enabled = true }] };
        Assert.That(ClusterFirewallRules.ClusterFlowsLost(before, after), Is.EqualTo(new[] { Messages.Firewall_Flow_Ssh }));
    }

    [Test]
    public void ClusterFlowsLost_WhenARuleDropsTheApiBetweenNodesThroughAnAlias_ShouldNameTheApi()
    {
        var aliases = new List<FirewallAliasDto> { new() { Name = "nodes", Cidr = ClusterNet } };
        var before = Cluster("ACCEPT", WilcoAccess) with { Aliases = aliases };
        var after = before with { Rules = [.. WilcoAccess, In("REJECT", "tcp", "8006", "dc/nodes") with { Pos = 2 }] };
        Assert.That(ClusterFirewallRules.ClusterFlowsLost(before, after), Is.EqualTo(new[] { Messages.Firewall_Flow_Api }));
    }

    [Test]
    public void ClusterFlowsLost_WhenMigrationIsInsecureAndPolicyDrop_ShouldNameMigration()
    {
        Assert.That(ClusterFirewallRules.ClusterFlowsLost(Cluster("ACCEPT", WilcoAccess, insecure: true), Cluster("DROP", WilcoAccess, insecure: true)),
            Is.EqualTo(new[] { Messages.Firewall_Flow_Migration }));
    }

    [Test]
    public void ClusterFlowsLost_WhenPolicyOutDropsTheBackupServer_ShouldNameIt()
    {
        var lost = ClusterFirewallRules.ClusterFlowsLost(Cluster("ACCEPT", WilcoAccess, backups: ["10.1.50.10"]),
            Cluster("ACCEPT", WilcoAccess, policyOut: "DROP", backups: ["10.1.50.10"]));
        Assert.That(lost, Has.Count.EqualTo(1).And.Some.Contains("10.1.50.10"));
    }

    [Test]
    public void ClusterFlowsLost_WhenAnOutRuleOpensTheBackupServerFirst_ShouldAcceptPolicyOutDrop()
    {
        FirewallRuleDto[] rules = [.. WilcoAccess, new() { Type = "out", Action = "ACCEPT", Enabled = true, Dest = "10.1.50.10", Proto = "tcp", Dport = "8007" }];
        Assert.That(ClusterFirewallRules.ClusterFlowsLost(Cluster("ACCEPT", rules, backups: ["10.1.50.10"]),
            Cluster("ACCEPT", rules, policyOut: "DROP", backups: ["10.1.50.10"])), Is.Empty);
    }

    [Test]
    public void Lockout_WhenANodeRuleDropsCorosync_ShouldRefuseAtNodeLevel()
    {
        var cluster = Cluster("ACCEPT", WilcoAccess);
        var after = ClusterFirewallRules.NodeState(cluster, true, [In("DROP", "udp", "5405:5412")]);
        Assert.That(ClusterFirewallRules.Lockout(ClusterFirewallRules.NodeState(cluster, true, []), after, WilcoIp), Does.Contain("5405"));
    }
}
