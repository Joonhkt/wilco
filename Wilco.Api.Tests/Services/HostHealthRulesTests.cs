using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>"Hosts" items of the Health page (pure cores of HealthService.Hotes.cs): severity, family, object and links of docs/sante.md.</summary>
[TestFixture]
public sealed class HostHealthRulesTests
{
    private static readonly DatacenterRecord _Dc = new() { Id = "dc", Name = "Paris", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NetworkFindings_WhenMtuAndNamesDiffer_ShouldGiveOnePointPerBridgePerPortAndOneForTheNames", NetworkFindings_WhenMtuAndNamesDiffer_ShouldGiveOnePointPerBridgePerPortAndOneForTheNames),
            ("VersionFinding_WhenOneNodeIsBehind_ShouldBeOneWarningWithItsPackagesAndUpdatesLink", VersionFinding_WhenOneNodeIsBehind_ShouldBeOneWarningWithItsPackagesAndUpdatesLink),
            ("RepositoryFindings_WhenNodesDifferAndOneHasNoRepository_ShouldWarnForItAndInformForTheDifference", RepositoryFindings_WhenNodesDifferAndOneHasNoRepository_ShouldWarnForItAndInformForTheDifference),
            ("SubscriptionFindings_WhenDueSoonOrPast_ShouldWarnThenBeCritical", SubscriptionFindings_WhenDueSoonOrPast_ShouldWarnThenBeCritical),
            ("CorosyncLinkDownFindings_WhenALinkIsDisconnectedToAnOnlinePeer_ShouldWarnWithNodeAndLink", CorosyncLinkDownFindings_WhenALinkIsDisconnectedToAnOnlinePeer_ShouldWarnWithNodeAndLink),
            ("TwoFactorFinding_WhenAccountsLackIt_ShouldWarnInSecurityWithTheirRealm", TwoFactorFinding_WhenAccountsLackIt_ShouldWarnInSecurityWithTheirRealm),
            ("ClockFindings_WhenANodeDriftsAndZonesDiffer_ShouldWarnForTheNodeAndInformForTheZones", ClockFindings_WhenANodeDriftsAndZonesDiffer_ShouldWarnForTheNodeAndInformForTheZones),
            ("ClockFindings_WhenChronyReadsMoreThanCephTolerates_ShouldWarnInMilliseconds", ClockFindings_WhenChronyReadsMoreThanCephTolerates_ShouldWarnInMilliseconds),
            ("CorosyncMissingLinkFindings_WhenANodeLacksRing1_ShouldWarnInDatacenter", CorosyncMissingLinkFindings_WhenANodeLacksRing1_ShouldWarnInDatacenter),
            ("PbsStorageFindings_WhenAStorageIsInactive_ShouldWarnInStorageWithItsNodes", PbsStorageFindings_WhenAStorageIsInactive_ShouldWarnInStorageWithItsNodes),
            ("Divergent_ShouldListOnlyTheHostsApartFromTheMajorityOrAllWithoutOne", Divergent_ShouldListOnlyTheHostsApartFromTheMajorityOrAllWithoutOne),
            ("DnsFindings_WhenANodeHasNoServer_ShouldWarnAndInformThatNodesDiffer", DnsFindings_WhenANodeHasNoServer_ShouldWarnAndInformThatNodesDiffer),
            ("HostsCategory_ShouldBeTheNodeFamilyOfTheFilter", HostsCategory_ShouldBeTheNodeFamilyOfTheFilter),
            ("VersionFinding_WhenNoNodeIsBehind_ShouldBeNull", VersionFinding_WhenNoNodeIsBehind_ShouldBeNull));

        void NetworkFindings_WhenMtuAndNamesDiffer_ShouldGiveOnePointPerBridgePerPortAndOneForTheNames()
        {
            IReadOnlyList<HostInterface> Jumbo() => [new("vmbr1", "bridge", 9000, ["eno3"]), new("eno3", "eth", 9000, [])];
            var findings = HealthService.NetworkFindings(_Dc, new Dictionary<string, IReadOnlyList<HostInterface>>
            {
                ["pve1"] = Jumbo(),
                ["pve2"] = Jumbo(),
                ["pve3"] = [new("vmbr1", "bridge", 1500, ["enp3s0"]), new("enp3s0", "eth", 1500, [])],
                ["pve4"] = [new("vmbr1", "bridge", 9000, ["eno3"]), new("eno3", "eth", 1500, [])]
            }, 50).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(findings.Select(f => f.Check), Is.EqualTo(new[] { "network-bridge-mtu", "network-port-mtu", "network-names" }));
                Assert.That(findings[0].Subject, Is.EqualTo("vmbr1"));
                Assert.That(findings[1].Subject, Is.EqualTo("pve4/vmbr1/eno3"));
                Assert.That(findings[2].Items.Select(i => i.Label), Is.EqualTo(new[] { "pve1", "pve2", "pve3", "pve4" }));
                Assert.That(findings[2].Items[2].Note, Does.Contain(string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_InterfacesMissing, "eno3")));
                Assert.That(findings[2].Items[2].Note, Does.Contain(string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_InterfacesPorts, "enp3s0", "vmbr1", "eno3")));
            });
        }

        void VersionFinding_WhenOneNodeIsBehind_ShouldBeOneWarningWithItsPackagesAndUpdatesLink()
        {
            var finding = HealthService.VersionFinding(_Dc, [new HostVersionGap("pve1",
            [
                new PackageGap("a", "1", "2"), new PackageGap("b", "1", "2"), new PackageGap("c", "1", "2"), new PackageGap("d", "1", "2")
            ])]);

            Assert.Multiple(() =>
            {
                Assert.That(finding!.Severity, Is.EqualTo(HealthSeverity.Warning));
                Assert.That(finding.Category, Is.EqualTo(Messages.Sante_Category_Hosts));
                Assert.That(finding.Title, Is.EqualTo(Messages.Hosts_Health_VersionsOne));
                Assert.That(finding.Items.Single().Link, Is.EqualTo("/datacenters/dc/nodes/pve1?tab=updates"));
                Assert.That(finding.Items[0].Note, Does.StartWith("a 1 → 2 · b 1 → 2 · c 1 → 2 · "));
                Assert.That(finding.Items[0].Note, Does.EndWith(string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_More, 1)));
            });
        }

        void RepositoryFindings_WhenNodesDifferAndOneHasNoRepository_ShouldWarnForItAndInformForTheDifference()
        {
            var findings = HealthService.RepositoryFindings(_Dc, new Dictionary<string, (IReadOnlySet<string>, bool?)>
            {
                ["pve1"] = (new HashSet<string>(["enterprise"], StringComparer.Ordinal), null),
                ["pve2"] = (new HashSet<string>(StringComparer.Ordinal), true)
            }).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(findings.Select(f => f.Check), Is.EqualTo(new[] { "host-repo-none", "host-repos-differ" }), "abonnement illisible : rien n'est affirmé sur le dépôt entreprise");
                Assert.That(findings[0].Subject, Is.EqualTo("pve2"));
                Assert.That(findings[0].Severity, Is.EqualTo(HealthSeverity.Warning));
                Assert.That(findings[1].Severity, Is.EqualTo(HealthSeverity.Info));
                Assert.That(findings[1].Items.Select(i => i.Note), Is.EqualTo(new[] { "enterprise", Messages.Hosts_Health_RepositoriesNone }));
            });
        }

        void SubscriptionFindings_WhenDueSoonOrPast_ShouldWarnThenBeCritical()
        {
            var today = new DateOnly(2026, 11, 1);
            var findings = HealthService.SubscriptionFindings(_Dc, new Dictionary<string, DateOnly>
            {
                ["pve1"] = today.AddDays(200), ["pve2"] = today.AddDays(30), ["pve3"] = today.AddDays(-1)
            }, today, 30).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(findings.Select(f => f.Subject), Is.EqualTo(new[] { "pve2", "pve3" }));
                Assert.That(findings.Select(f => f.Severity), Is.EqualTo(new[] { HealthSeverity.Warning, HealthSeverity.Critical }));
                Assert.That(findings.All(f => f.Check == "host-subscription"), Is.True);
            });
        }

        void CorosyncLinkDownFindings_WhenALinkIsDisconnectedToAnOnlinePeer_ShouldWarnWithNodeAndLink()
        {
            var output = "LINK ID 1 udp\n\t\tnodeid:          2:\tdisconnected\n";
            var finding = HealthService.CorosyncLinkDownFindings(_Dc, new Dictionary<string, string> { ["pve1"] = output },
                new Dictionary<int, string> { [2] = "pve2" }, new HashSet<string> { "pve1", "pve2" }).Single();

            Assert.Multiple(() =>
            {
                Assert.That(finding.Severity, Is.EqualTo(HealthSeverity.Warning));
                Assert.That(finding.Check, Is.EqualTo(HealthCheckIds.CorosyncLinkDown));
                Assert.That(finding.Title, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_CorosyncLinkDown, "pve1", 1)));
            });
        }

        void TwoFactorFinding_WhenAccountsLackIt_ShouldWarnInSecurityWithTheirRealm()
        {
            var finding = HealthService.TwoFactorFinding(_Dc, ["root@pam", "jean@pve"], 50);

            Assert.Multiple(() =>
            {
                Assert.That(finding!.Category, Is.EqualTo(Messages.Sante_Category_Security));
                Assert.That(finding.Title, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_TwoFactor, 2)));
                Assert.That(finding.Items[0].Note, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_TwoFactorNote, "pam")));
                Assert.That(HealthService.TwoFactorFinding(_Dc, [], 50), Is.Null);
            });
        }

        void ClockFindings_WhenChronyReadsMoreThanCephTolerates_ShouldWarnInMilliseconds()
        {
            Assert.That(ChronyRules.OffsetMilliseconds("Stratum : 3\nSystem time     : 0.080000000 seconds slow of NTP time\n"), Is.EqualTo(-80).Within(0.001));
            Assert.That(ChronyRules.OffsetMilliseconds("Stratum : 3"), Is.Null);
            var findings = HealthService.ClockFindings(_Dc, new Dictionary<string, long> { ["pve1"] = 0, ["pve2"] = 0 }, new Dictionary<string, string>(), 5,
                new Dictionary<string, double> { ["pve1"] = 12, ["pve2"] = -80 }, 50).ToList();
            Assert.That(findings, Has.Count.EqualTo(1));
            Assert.That(findings[0].Subject, Is.EqualTo("pve2"));
            Assert.That(findings[0].Title, Does.Contain("80 ms"));
        }

        void ClockFindings_WhenANodeDriftsAndZonesDiffer_ShouldWarnForTheNodeAndInformForTheZones()
        {
            var findings = HealthService.ClockFindings(_Dc, new Dictionary<string, long> { ["pve1"] = 0, ["pve2"] = 42 },
                new Dictionary<string, string> { ["pve1"] = "Europe/Paris", ["pve2"] = "UTC" }, 5).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(findings.Select(f => f.Check), Is.EqualTo(new[] { "host-clock", "host-timezones" }));
                Assert.That(findings[0].Title, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_Clock, "pve2", "+42")));
                Assert.That(findings[0].Subject, Is.EqualTo("pve2"));
            });
        }

        void CorosyncMissingLinkFindings_WhenANodeLacksRing1_ShouldWarnInDatacenter()
        {
            var finding = HealthService.CorosyncMissingLinkFindings(_Dc, Json("""
                [{"name":"pve1","ring0_addr":"a","ring1_addr":"b"},{"name":"pve2","ring0_addr":"c"}]
                """)).Single();

            Assert.Multiple(() =>
            {
                Assert.That(finding.Category, Is.EqualTo(Messages.Sante_Category_Datacenter));
                Assert.That(finding.Title, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_CorosyncMissingLink, "pve2", "1")));
            });
        }

        void PbsStorageFindings_WhenAStorageIsInactive_ShouldWarnInStorageWithItsNodes()
        {
            var finding = HealthService.PbsStorageFindings(_Dc, [("backup", ["pve1", "pve2"])]).Single();

            Assert.Multiple(() =>
            {
                Assert.That(finding.Category, Is.EqualTo(Messages.Sante_Category_Storage));
                Assert.That(finding.Subject, Is.EqualTo("backup"));
                Assert.That(finding.Items.Select(i => i.Link), Is.EqualTo(new[] { "/datacenters/dc/nodes/pve1?tab=storage", "/datacenters/dc/nodes/pve2?tab=storage" }));
            });
        }

        void Divergent_ShouldListOnlyTheHostsApartFromTheMajorityOrAllWithoutOne()
        {
            var three = new Dictionary<string, string> { ["pve1"] = "a", ["pve2"] = "a", ["pve3"] = "b" };
            var tie = new Dictionary<string, string> { ["pve2"] = "b", ["pve1"] = "a" };

            Assert.Multiple(() =>
            {
                Assert.That(HostRules.Divergent(three), Is.EqualTo(new[] { "pve3" }));
                Assert.That(HostRules.Divergent(tie), Is.EqualTo(new[] { "pve1", "pve2" }));
            });
        }

        void DnsFindings_WhenANodeHasNoServer_ShouldWarnAndInformThatNodesDiffer()
        {
            var findings = HealthService.DnsFindings(_Dc, new Dictionary<string, JsonElement>
            {
                ["pve1"] = Json("""{"search":"demo.lan","dns1":"10.0.0.1"}"""), ["pve2"] = Json("""{"search":"demo.lan"}""")
            }).ToList();

            Assert.That(findings.Select(f => (f.Check, f.Subject)), Is.EqualTo(new[] { ("host-dns", (string?)"pve2"), ("host-dns-differ", null) }));
        }

        void HostsCategory_ShouldBeTheNodeFamilyOfTheFilter() =>
            Assert.That(Messages.Sante_Category_Hosts, Is.EqualTo(Messages.Sante_Category_Node));

        void VersionFinding_WhenNoNodeIsBehind_ShouldBeNull() => Assert.That(HealthService.VersionFinding(_Dc, []), Is.Null);
    }

    private static JsonElement Json(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }
}
