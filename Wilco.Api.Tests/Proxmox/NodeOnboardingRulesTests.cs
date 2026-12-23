using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Checks of the new host ("Add a node"): each item, good, to fix (and the command that fixes it) or later.</summary>
[TestFixture]
public sealed class NodeOnboardingRulesTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static IReadOnlyList<HostInterface> Network(string text) => HostRules.Interfaces(Json(text));

    private const string MemberNetwork = """
        [{"iface":"eno1","type":"eth"},{"iface":"eno2","type":"eth"},{"iface":"eno3","type":"eth","mtu":9000},{"iface":"eno4","type":"eth"},
         {"iface":"bond0","type":"bond","slaves":"eno1 eno2"},{"iface":"vmbr0","type":"bridge","bridge_ports":"bond0"},
         {"iface":"vmbr1","type":"bridge","bridge_ports":"eno3","mtu":9000}]
        """;

    private const string SpareNetwork = """
        [{"iface":"enp1s0f0","type":"eth"},{"iface":"enp1s0f1","type":"eth"},{"iface":"enp1s0f2","type":"eth"},{"iface":"enp1s0f3","type":"eth"},
         {"iface":"vmbr0","type":"bridge","bridge_ports":"enp1s0f0"}]
        """;

    private static List<PveAptVersion> Packages(string manager) =>
        [new() { Package = "pve-manager", Version = manager, CurrentState = "Installed" }, new() { Package = "proxmox-ve", Version = manager, CurrentState = "Installed" }];

    /// <summary>New host like the two members: everything is good.</summary>
    private static OnboardingSurvey Survey(Func<OnboardingSurvey, OnboardingSurvey>? change = null)
    {
        var dns = Json("""{"search":"demo.lan","dns1":"10.0.100.1","dns2":"1.1.1.1"}""");
        var members = new[] { "pve1", "pve2" };
        var survey = new OnboardingSurvey
        {
            Node = "pve4", Address = "10.0.100.14", HostPackages = Packages("9.0.11"), HostRepositories = new HashSet<string> { "enterprise" }, HostSubscription = true,
            ClockOffset = 0, HostTimezone = "Europe/Paris", HostNtp = true, HostDns = dns, HostInterfaces = Network(MemberNetwork),
            Pings = new Dictionary<string, double?> { ["10.0.100.11"] = 0.3, ["10.0.100.12"] = 0.4 },
            PbsReach = new Dictionary<string, bool> { ["fake-pbs"] = true },
            MemberPackages = members.ToDictionary(m => m, _ => (IReadOnlyList<PveAptVersion>)Packages("9.0.11")),
            MemberRepositories = members.ToDictionary(m => m, _ => (IReadOnlySet<string>)new HashSet<string> { "enterprise" }),
            MemberTimezones = members.ToDictionary(m => m, _ => "Europe/Paris"), MemberDns = members.ToDictionary(m => m, _ => dns),
            MemberInterfaces = members.ToDictionary(m => m, _ => Network(MemberNetwork)), NtpServers = ["ntp1.demo.lan", "ntp2.demo.lan"],
            Corosync = [new CorosyncTarget("pve1", 0, "10.0.100.11"), new CorosyncTarget("pve2", 0, "10.0.100.12")], PbsServers = ["fake-pbs"], RootTwoFactor = true
        };
        return change is null ? survey : change(survey);
    }

    private static OnboardingCheck Check(OnboardingSurvey survey, string code) => NodeOnboardingRules.Checks(survey).Single(c => c.Check.Code == code);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Nics_WhenTheCardsHaveOtherNames_ShouldRenameThemInOrderThenRestart", Nics_WhenTheCardsHaveOtherNames_ShouldRenameThemInOrderThenRestart),
            ("Corosync_Pbs_TwoFactor_WhenUnreachableOrMissing_ShouldBeLater", Corosync_Pbs_TwoFactor_WhenUnreachableOrMissing_ShouldBeLater),
            ("Checks_WhenTheNewHostIsLikeTheOthers_ShouldAllBeOkInTheirOrder", Checks_WhenTheNewHostIsLikeTheOthers_ShouldAllBeOkInTheirOrder),
            ("Versions_WhenAPackageIsBehind_ShouldUpgradeInAJob", Versions_WhenAPackageIsBehind_ShouldUpgradeInAJob),
            ("Repos_WhenTheyDiffer_ShouldSetThoseOfTheClusterUnlessEnterpriseWithoutSubscription", Repos_WhenTheyDiffer_ShouldSetThoseOfTheClusterUnlessEnterpriseWithoutSubscription),
            ("Clock_WhenDriftingBeyondTheThresholdWithNtp_ShouldFixWithoutTouchingTheZone", Clock_WhenDriftingBeyondTheThresholdWithNtp_ShouldFixWithoutTouchingTheZone),
            ("RootHasTwoFactor_ShouldIgnoreRecoveryCodesAndDisabledFactors", RootHasTwoFactor_ShouldIgnoreRecoveryCodesAndDisabledFactors),
            ("Clock_WhenNtpIsMissingAndTheZoneDiffers_ShouldSetTheModelServersAndZone", Clock_WhenNtpIsMissingAndTheZoneDiffers_ShouldSetTheModelServersAndZone),
            ("Dns_WhenDifferent_ShouldSetTheClusterServersAndSearchDomain", Dns_WhenDifferent_ShouldSetTheClusterServersAndSearchDomain),
            ("Dns_WhenNoNodeHasAServer_ShouldProposeTheSettingsDefault", Dns_WhenNoNodeHasAServer_ShouldProposeTheSettingsDefault),
            ("Nics_WhenTheHostHasFewerCards_ShouldNotGuess", Nics_WhenTheHostHasFewerCards_ShouldNotGuess),
            ("Checks_WhenTheHostDoesNotSayAnything_ShouldNeverPretendItIsOk", Checks_WhenTheHostDoesNotSayAnything_ShouldNeverPretendItIsOk));

        void Nics_WhenTheCardsHaveOtherNames_ShouldRenameThemInOrderThenRestart()
        {
            var survey = Survey(s => s with { HostInterfaces = Network(SpareNetwork) });
            var nics = Check(survey, "nics");
            var mtu = Check(survey, "mtu");

            Assert.Multiple(() =>
            {
                Assert.That(nics.Check.State, Is.EqualTo(NodeCheckState.Fix));
                Assert.That(nics.Check.Reboots, Is.True);
                Assert.That(nics.Check.Message, Does.StartWith("enp1s0f0"));
                Assert.That((nics.Command, nics.Argument), Is.EqualTo((NodeSshCommand.NicNames, "enp1s0f0:eno1,enp1s0f1:eno2,enp1s0f2:eno3")),
                    "eno4, carte libre ailleurs, n'est pas demandée");
                Assert.That(mtu.Check.State, Is.EqualTo(NodeCheckState.Later), "vmbr1 en 9000 : étape Réseau");
            });
        }

        void Corosync_Pbs_TwoFactor_WhenUnreachableOrMissing_ShouldBeLater()
        {
            var survey = Survey(s => s with
            {
                Pings = new Dictionary<string, double?> { ["10.0.100.11"] = 0.3, ["10.0.100.12"] = null }, PbsReach = new Dictionary<string, bool>(), RootTwoFactor = false
            });

            Assert.Multiple(() =>
            {
                Assert.That(Check(survey, "corosync").Check.State, Is.EqualTo(NodeCheckState.Later));
                Assert.That(Check(survey, "corosync").Check.Message, Does.Contain("pve2"));
                Assert.That(Check(survey, "pbs").Check.State, Is.EqualTo(NodeCheckState.Later));
                Assert.That(Check(survey, "tfa").Check.State, Is.EqualTo(NodeCheckState.Later));
                Assert.That(Check(Survey(s => s with { RootTwoFactor = null }), "tfa").Check.State, Is.EqualTo(NodeCheckState.Later));
            });
        }

        void Checks_WhenTheNewHostIsLikeTheOthers_ShouldAllBeOkInTheirOrder()
        {
            var checks = NodeOnboardingRules.Checks(Survey());

            Assert.Multiple(() =>
            {
                Assert.That(checks.Select(c => c.Check.Code), Is.EqualTo(new[] { "versions", "repos", "clock", "dns", "nics", "mtu", "corosync", "pbs", "tfa" }));
                Assert.That(checks.Select(c => c.Check.State), Is.All.EqualTo(NodeCheckState.Ok), string.Join(" ; ", checks.Select(c => $"{c.Check.Code} : {c.Check.Message}")));
                Assert.That(checks.Select(c => c.Command), Is.All.Null);
                Assert.That(checks.Single(c => c.Check.Code == "versions").Check.Message, Does.Contain("9.0.11"));
                Assert.That(checks.Single(c => c.Check.Code == "mtu").Check.Message, Does.Contain("vmbr1"));
                Assert.That(checks.Single(c => c.Check.Code == "corosync").Check.Message, Does.Contain("0,4").Or.Contain("0.4"));
            });
        }

        void Versions_WhenAPackageIsBehind_ShouldUpgradeInAJob()
        {
            var check = Check(Survey(s => s with { HostPackages = Packages("9.0.10") }), "versions");

            Assert.Multiple(() =>
            {
                Assert.That(check.Check.State, Is.EqualTo(NodeCheckState.Fix));
                Assert.That(check.Check.Message, Does.Contain("pve-manager 9.0.10 → 9.0.11"));
                Assert.That(check.Check.Job, Is.True);
                Assert.That(check.Command, Is.EqualTo(NodeSshCommand.Upgrade));
            });
        }

        void Repos_WhenTheyDiffer_ShouldSetThoseOfTheClusterUnlessEnterpriseWithoutSubscription()
        {
            var differ = Check(Survey(s => s with { HostRepositories = new HashSet<string> { "no-subscription" } }), "repos");
            var noSubscription = Check(Survey(s => s with { HostRepositories = new HashSet<string> { "no-subscription" }, HostSubscription = false }), "repos");

            Assert.Multiple(() =>
            {
                Assert.That(differ.Check.State, Is.EqualTo(NodeCheckState.Fix));
                Assert.That((differ.Command, differ.Argument), Is.EqualTo((NodeSshCommand.Repos, "enterprise")));
                Assert.That(noSubscription.Check.State, Is.EqualTo(NodeCheckState.Later), "copier le dépôt entreprise casserait apt");
            });
        }

        void Clock_WhenDriftingBeyondTheThresholdWithNtp_ShouldFixWithoutTouchingTheZone()
        {
            var within = Check(Survey(s => s with { ClockOffset = 5 }), "clock");
            var beyond = Check(Survey(s => s with { ClockOffset = -6 }), "clock");

            Assert.Multiple(() =>
            {
                Assert.That(within.Check.State, Is.EqualTo(NodeCheckState.Ok), "seuil de 5 s compris");
                Assert.That(within.Check.Message, Does.Contain("écart 5 s"), "l'écart lu est montré en lecture");
                Assert.That(beyond.Check.State, Is.EqualTo(NodeCheckState.Fix));
                Assert.That(beyond.Argument, Is.EqualTo("_,ntp1.demo.lan,ntp2.demo.lan"));
            });
        }

        void RootHasTwoFactor_ShouldIgnoreRecoveryCodesAndDisabledFactors()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeOnboardingRules.RootHasTwoFactor(Json("""[{"userid":"root@pam","entries":[{"type":"totp","enable":1}]}]""")), Is.True);
                Assert.That(NodeOnboardingRules.RootHasTwoFactor(Json("""[{"userid":"root@pam","entries":[{"type":"recovery"}]}]""")), Is.False);
                Assert.That(NodeOnboardingRules.RootHasTwoFactor(Json("""[{"userid":"root@pam","entries":[{"type":"totp","enable":0}]}]""")), Is.False);
                Assert.That(NodeOnboardingRules.RootHasTwoFactor(Json("""[{"userid":"admin@pve","entries":[{"type":"totp"}]}]""")), Is.False);
            });
        }

        void Clock_WhenNtpIsMissingAndTheZoneDiffers_ShouldSetTheModelServersAndZone()
        {
            var check = Check(Survey(s => s with { HostNtp = false, ClockOffset = 4, HostTimezone = "UTC" }), "clock");

            Assert.Multiple(() =>
            {
                Assert.That(check.Check.State, Is.EqualTo(NodeCheckState.Fix));
                Assert.That(check.Check.Message, Does.StartWith("décalage de +4 s : NTP absent").Or.StartWith("+4 s offset: NTP missing"));
                Assert.That((check.Command, check.Argument), Is.EqualTo((NodeSshCommand.Ntp, "Europe/Paris,ntp1.demo.lan,ntp2.demo.lan")));
            });
        }

        void Dns_WhenNoNodeHasAServer_ShouldProposeTheSettingsDefault()
        {
            var none = Json("""{"search":"local"}""");
            var survey = Survey(s => s with { HostDns = none, MemberDns = s.MemberDns.ToDictionary(m => m.Key, _ => none) });
            var proposed = Check(survey with { DefaultDns = "lab.lan, 10.0.0.2 10.0.0.3" }, "dns");
            Assert.Multiple(() =>
            {
                Assert.That((proposed.Check.State, proposed.Command, proposed.Argument), Is.EqualTo((NodeCheckState.Fix, (NodeSshCommand?)NodeSshCommand.Dns, "lab.lan,10.0.0.2,10.0.0.3")));
                Assert.That(Check(survey, "dns").Check.State, Is.Not.EqualTo(NodeCheckState.Fix), "paramètre vide : rien à proposer");
                Assert.That(Check(survey with { DefaultDns = "lab.lan,pas-une-ip" }, "dns").Check.State, Is.Not.EqualTo(NodeCheckState.Fix));
            });
        }

        void Dns_WhenDifferent_ShouldSetTheClusterServersAndSearchDomain()
        {
            var check = Check(Survey(s => s with { HostDns = Json("""{"search":"local","dns1":"8.8.8.8"}""") }), "dns");

            Assert.That((check.Check.State, check.Command, check.Argument), Is.EqualTo((NodeCheckState.Fix, (NodeSshCommand?)NodeSshCommand.Dns, "demo.lan,10.0.100.1,1.1.1.1")));
        }

        void Nics_WhenTheHostHasFewerCards_ShouldNotGuess()
        {
            var check = Check(Survey(s => s with { HostInterfaces = Network("""[{"iface":"enp1s0f0","type":"eth"},{"iface":"vmbr0","type":"bridge","bridge_ports":"enp1s0f0"}]""") }), "nics");

            Assert.That((check.Check.State, check.Command), Is.EqualTo((NodeCheckState.Later, (NodeSshCommand?)null)));
        }

        void Checks_WhenTheHostDoesNotSayAnything_ShouldNeverPretendItIsOk()
        {
            var checks = NodeOnboardingRules.Checks(Survey(s => s with { HostPackages = null, HostRepositories = null, HostDns = null, HostInterfaces = null }));

            Assert.That(checks.Where(c => c.Check.Code is "versions" or "repos" or "dns" or "nics" or "mtu").Select(c => c.Check.State), Is.All.EqualTo(NodeCheckState.Later));
        }
    }
}
