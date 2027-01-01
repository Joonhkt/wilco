using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>MCP server of the infrastructure: designated datacenter, inventory filters, short text answers.</summary>
[TestFixture]
public sealed class InfraMcpRulesTests
{
    private static DatacenterDto Dc(string id, string name, int number, DatacenterProtection protection = DatacenterProtection.Production) =>
        new() { Id = id, Name = name, Number = number, ApiUrl = "https://pve", TokenId = "t", Protection = protection };

    private static GuestSummary Guest(int vmId, string name, string status = "running", GuestType type = GuestType.Qemu, bool template = false,
        string node = "pve1", params string[] tags) =>
        new()
        {
            DatacenterId = "dc1", DatacenterName = "Paris", VmId = vmId, Name = name, Status = status, Type = type, IsTemplate = template, Node = node,
            Tags = tags
        };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("GuestVulnerabilities_WhenPackagesHaveFlaws_ShouldListThemWorstFirstWithTheFix", GuestVulnerabilities_WhenPackagesHaveFlaws_ShouldListThemWorstFirstWithTheFix),
            ("Vulnerabilities_WhenSoftwareOnSomeVms_ShouldCountTheVmsAndTheFlawsApartWithTheirDatacenter", Vulnerabilities_WhenSoftwareOnSomeVms_ShouldCountTheVmsAndTheFlawsApartWithTheirDatacenter),
            ("Sheet_WhenTheVmIsInNoBackupJob_ShouldSayItAndTheJobsToAddItTo", Sheet_WhenTheVmIsInNoBackupJob_ShouldSayItAndTheJobsToAddItTo),
            ("FilterGuests_WhenSearchIsAnIp_ShouldGiveTheSameVmsAsTheInventorySearch", FilterGuests_WhenSearchIsAnIp_ShouldGiveTheSameVmsAsTheInventorySearch),
            ("FilterGuests_WhenFilters_ShouldKeepTheMatchingOnesAndHideTemplates", FilterGuests_WhenFilters_ShouldKeepTheMatchingOnesAndHideTemplates),
            ("Health_WhenThePointIsOnAPbsServer_ShouldNotSayGestureAvailable", Health_WhenThePointIsOnAPbsServer_ShouldNotSayGestureAvailable),
            ("ArgumentProblem_WhenARequiredOneIsNullOrAValueIsOutOfTheList_ShouldRefuseIt", ArgumentProblem_WhenARequiredOneIsNullOrAValueIsOutOfTheList_ShouldRefuseIt),
            ("GuestVulnerabilities_WhenTheReadFailedOrTheBaseIsUnknown_ShouldNeverSayNoVulnerability", GuestVulnerabilities_WhenTheReadFailedOrTheBaseIsUnknown_ShouldNeverSayNoVulnerability),
            ("ArgumentProblem_WhenANumberIsOutOfTheSchemaBounds_ShouldRefuseItWithTheBounds", ArgumentProblem_WhenANumberIsOutOfTheSchemaBounds_ShouldRefuseItWithTheBounds),
            ("Health_WhenChecksWereNotDone_ShouldSaySoNotOnlyNothingToLookAt", Health_WhenChecksWereNotDone_ShouldSaySoNotOnlyNothingToLookAt),
            ("WithUnreachable_WhenADatacenterIsDown_ShouldSayItBeforeNoResult", WithUnreachable_WhenADatacenterIsDown_ShouldSayItBeforeNoResult),
            ("Confirms_WhenTheNameOrTheVmIdIsTyped_ShouldFollowTheScreenRule", Confirms_WhenTheNameOrTheVmIdIsTyped_ShouldFollowTheScreenRule),
            ("DevicePath_WhenADiskIsNamedWithoutDev_ShouldGiveTheDevPath", DevicePath_WhenADiskIsNamedWithoutDev_ShouldGiveTheDevPath),
            ("DescriptionRestatesName_WhenOnlyTheNameIsSaid_ShouldDropItButKeepFormatsAndUnits", DescriptionRestatesName_WhenOnlyTheNameIsSaid_ShouldDropItButKeepFormatsAndUnits),
            ("FilterGuests_WhenAnIpOrSeveralWords_ShouldFindTheVm", FilterGuests_WhenAnIpOrSeveralWords_ShouldFindTheVm),
            ("ArmingNeeded_WhenRequestsWait_ShouldSayNothingWasDoneAndGiveEachLink", ArmingNeeded_WhenRequestsWait_ShouldSayNothingWasDoneAndGiveEachLink),
            ("NewVmOptions_WhenContainerTemplatesExist_ShouldListTemplatesAppliancesAndStorages", NewVmOptions_WhenContainerTemplatesExist_ShouldListTemplatesAppliancesAndStorages),
            ("ArgumentProblem_WhenMissingOrUnknown_ShouldNameItWithTheParameters", ArgumentProblem_WhenMissingOrUnknown_ShouldNameItWithTheParameters),
            ("Operation_WhenATaskOrAJobIsStarted_ShouldGiveTheTaskAndTheOperationNumber", Operation_WhenATaskOrAJobIsStarted_ShouldGiveTheTaskAndTheOperationNumber),
            ("Sheet_WhenTheOsIsKnown_ShouldPutItOnItsOwnLastLineWithoutTrailingNewline", Sheet_WhenTheOsIsKnown_ShouldPutItOnItsOwnLastLineWithoutTrailingNewline),
            ("NewVmOptions_WhenAnIsoIsOnEveryNodeOrOnSome_ShouldListItOnceWithItsNodesIfNeeded", NewVmOptions_WhenAnIsoIsOnEveryNodeOrOnSome_ShouldListItOnceWithItsNodesIfNeeded),
            ("FindDatacenter_WhenIdNameOrNumber_ShouldFindItAmongMineOnly", FindDatacenter_WhenIdNameOrNumber_ShouldFindItAmongMineOnly),
            ("Lines_WhenMoreThanTheLimitOrNone_ShouldSayHowManyMoreOrNoResult", Lines_WhenMoreThanTheLimitOrNone_ShouldSayHowManyMoreOrNoResult),
            ("FindDatacenter_WhenTheShortNameOfTheAddresses_ShouldFindIt", FindDatacenter_WhenTheShortNameOfTheAddresses_ShouldFindIt),
            ("Backups_WhenADatacenterIsAsked_ShouldSayTheFiguresAreForAllDatacenters", Backups_WhenADatacenterIsAsked_ShouldSayTheFiguresAreForAllDatacenters),
            ("Job_WhenTheJobRunsInPhases_ShouldCountThePhasesNotZeroSteps", Job_WhenTheJobRunsInPhases_ShouldCountThePhasesNotZeroSteps),
            ("Sheet_WhenAQemuVmIsPaused_ShouldSayPausedNotRunning", Sheet_WhenAQemuVmIsPaused_ShouldSayPausedNotRunning),
            ("Vulnerabilities_WhenMoreUnreadVmsThanTheLimit_ShouldCountThemAll", Vulnerabilities_WhenMoreUnreadVmsThanTheLimit_ShouldCountThemAll),
            ("TaskLog_WhenLongerThanTheLimit_ShouldGiveTheStateAndTheLastLines", TaskLog_WhenLongerThanTheLimit_ShouldGiveTheStateAndTheLastLines),
            ("""Node_WhenCpuIsShown_ShouldWritePercentLikeTheScreens (0.125, "13")""", () => Node_WhenCpuIsShown_ShouldWritePercentLikeTheScreens(0.125, "13")),
            ("""Node_WhenCpuIsShown_ShouldWritePercentLikeTheScreens (0.123, "12")""", () => Node_WhenCpuIsShown_ShouldWritePercentLikeTheScreens(0.123, "12")),
            ("""Node_WhenCpuIsShown_ShouldWritePercentLikeTheScreens (1.4, "100")""", () => Node_WhenCpuIsShown_ShouldWritePercentLikeTheScreens(1.4, "100")),
            ("Guest_WhenChangesArePending_ShouldSayTheCountOnce", Guest_WhenChangesArePending_ShouldSayTheCountOnce),
            ("Guest_ShouldSayTheStatusInTheAnswerLanguage", Guest_ShouldSayTheStatusInTheAnswerLanguage),
            ("NewVmOptions_WhenNoContainerTemplate_ShouldNotMentionContainers", NewVmOptions_WhenNoContainerTemplate_ShouldNotMentionContainers),
            ("MassPreview_WhenSomeVmsAreLeftOut_ShouldCountThemWithoutNamingThem", MassPreview_WhenSomeVmsAreLeftOut_ShouldCountThemWithoutNamingThem),
            ("MemoryItems_WhenAnItemIsMalformedOrRepeated_ShouldRefuseIt", MemoryItems_WhenAnItemIsMalformedOrRepeated_ShouldRefuseIt),
            ("Schedule_WhenJsonIsGiven_ShouldTakeTheToolDatacenterAndNoPasskey", Schedule_WhenJsonIsGiven_ShouldTakeTheToolDatacenterAndNoPasskey),
            ("Schedule_WhenAMemberOrAnItemIsNull_ShouldBeUnreadable", Schedule_WhenAMemberOrAnItemIsNull_ShouldBeUnreadable),
            ("HasNullItem_WhenAListCarriesANull_ShouldSaySo", HasNullItem_WhenAListCarriesANull_ShouldSaySo),
            ("States_WhenAJobACloudInitOrANodeCheckIsShown_ShouldBeInTheAnswerLanguage", States_WhenAJobACloudInitOrANodeCheckIsShown_ShouldBeInTheAnswerLanguage));

        void GuestVulnerabilities_WhenPackagesHaveFlaws_ShouldListThemWorstFirstWithTheFix()
        {
            var read = new GuestSoftwareDto
            {
                DatacenterId = "dc1", VmId = 105, Name = "monitoring", ReadAt = DateTimeOffset.UtcNow,
                Packages =
                [
                    new PackageDto
                    {
                        Name = "openssl", Version = "1.1.1f-1ubuntu2.20", Severity = VulnerabilitySeverity.High, Count = 3,
                        Vulnerabilities = [new VulnerabilityDto { Id = "CVE-2024-0727" }],
                        Fix = new FixDto { Version = "1.1.1f-1ubuntu2.23", Package = "openssl" }
                    },
                    new PackageDto { Name = "curl", Version = "7.68.0", Severity = VulnerabilitySeverity.Low, Count = 1 }
                ]
            };
            var text = InfraMcpRules.GuestVulnerabilities(read, 100);
            Assert.Multiple(() =>
            {
                Assert.That(text, Does.StartWith("Failles de monitoring (105) : 2 logiciels ou paquets"));
                Assert.That(text, Does.Contain("[Haute] openssl 1.1.1f-1ubuntu2.20 : 3 failles · CVE-2024-0727 · corrigé en 1.1.1f-1ubuntu2.23 (update_guest_packages, paquets : openssl)"));
                Assert.That(text.IndexOf("openssl", StringComparison.Ordinal), Is.LessThan(text.IndexOf("curl", StringComparison.Ordinal)), "la plus grave d'abord");
                Assert.That(InfraMcpRules.GuestVulnerabilities(new GuestSoftwareDto { Name = "x", VmId = 101, Error = "pas encore lue" }, 10), Does.Contain("pas encore lue"));
            });
        }

        void Vulnerabilities_WhenSoftwareOnSomeVms_ShouldCountTheVmsAndTheFlawsApartWithTheirDatacenter()
        {
            GuestRefDto Ref(string dc, int vmId, string name) => new() { DatacenterId = dc, DatacenterName = dc, VmId = vmId, Name = name };
            var report = new VulnerabilityReportDto
            {
                Read = 4, Running = 4,
                Software =
                [
                    new VulnerableSoftwareDto
                    {
                        Name = "Windows Server", Version = "2022", Risk = SoftwareRisk.High, Count = 977,
                        Guests = [Ref("Paris DC1", 105, "monitoring"), Ref("Lyon Lab", 105, "lyon-monitoring"), Ref("Paris DC1", 110, "ad"), Ref("Paris DC1", 111, "rds")]
                    },
                    new VulnerableSoftwareDto { Name = "Debian", Version = "10", Risk = SoftwareRisk.Medium, Count = 0, Guests = [Ref("Paris DC1", 120, "old")] },
                    new VulnerableSoftwareDto { Name = "ceph", Version = "20", Risk = SoftwareRisk.High, Count = 3, Guests = [Ref("Paris DC1", -1010830416, "pve1")] }
                ]
            };
            var text = InfraMcpRules.Vulnerabilities(report, 100);
            Assert.Multiple(() =>
            {
                Assert.That(text, Does.Contain("Windows Server 2022 : 4 VM · 977 failles"), "VM et failles comptées à part");
                Assert.That(text, Does.Contain("monitoring (Paris DC1, 105), lyon-monitoring (Lyon Lab, 105)"), "même n° dans deux datacenters");
                Assert.That(text, Does.Contain("Debian 10 : 1 VM ("), "fin de support : pas de « 0 VM »");
                Assert.That(text, Does.Contain("pve1 (Paris DC1, nœud)").And.Not.Contain("-1010830416"), "nœud : jamais son n° interne");
                Assert.That(text, Does.Contain("[" + Messages.Mcp_Val_SoftwareRisk_High + "]").And.Not.Contain("[High]"), "gravité dans la langue de la clé");
            });
        }

        void Sheet_WhenTheVmIsInNoBackupJob_ShouldSayItAndTheJobsToAddItTo()
        {
            var detail = new GuestDetailDto
            {
                Datacenter = new DatacenterRef("dc1", "Paris", DatacenterProtection.Production), Summary = Guest(101, "web01"), Cores = 2, MemoryMb = 8192,
                PendingConfig = new PendingConfigDto { Changes = [new PendingConfigItem("memory", "4096", "8192", false)] }
            };
            var job = new BackupJobDto { Id = "backup-nuit", Enabled = true, Selection = BackupSelection.VmIds, VmIds = [102] };

            var text = InfraMcpRules.Sheet(detail, BackupCoverageRules.ForGuest(detail.Summary, [job]), null);

            Assert.Multiple(() =>
            {
                Assert.That(text, Does.StartWith("web01 (101) : VM en marche sur pve1, datacenter Paris en production"));
                Assert.That(text, Does.Contain("Dans aucune sauvegarde programmée active").And.Contain("backup-nuit"));
                Assert.That(text, Does.Contain("memory: 4096 → 8192"));
                Assert.That(text, Does.Contain("RAM 4,0 Go (8,0 Go au redémarrage)"), "la VM tourne avec 4096 : la config lue porte la valeur en attente");
                Assert.That(InfraMcpRules.Sheet(detail with { PendingConfig = null }, null, null), Does.Contain("RAM 8,0 Go ;"));
                Assert.That(InfraMcpRules.Sheet(detail, null, "droits"), Does.Contain("Sauvegardes programmées illisibles : droits"), "jamais « aucune »");
                Assert.That(InfraMcpRules.Sheet(detail, null, null), Does.Not.Contain("illisibles"), "clé resserrée, sans raison : aucune ligne « illisibles : — »");
            });
        }

        void FilterGuests_WhenSearchIsAnIp_ShouldGiveTheSameVmsAsTheInventorySearch()
        {
            GuestSummary[] all = [Guest(101, "a"), Guest(102, "b"), Guest(103, "c")];
            var ips = new Dictionary<(string, int), IReadOnlyList<string>>
            {
                [("dc1", 101)] = ["203.0.113.5/24"], [("dc1", 102)] = ["172.22.30.77/24"], [("dc1", 103)] = ["fe80::1", "FE80::1/64"]
            };
            foreach (var search in new[] { "172.22", "22.30.77", "172.22.30.0/24", "172.22.30.77", "FE80::1" })
            {
                var onScreen = all.Where(g => InventoryIpSearch.Match(search, InfraMcpRules.IpsOf(ips, g)) is not null).Select(g => g.VmId);
                Assert.That(InfraMcpRules.FilterGuests(all, null, null, null, search, ips).Select(g => g.VmId), Is.EqualTo(onScreen), search);
            }

            Assert.Multiple(() =>
            {
                Assert.That(InfraMcpRules.FilterGuests(all, null, null, null, "172.22", ips).Select(g => g.VmId), Is.EqualTo(new[] { 102 }), "début seulement");
                Assert.That(InfraMcpRules.FilterGuests(all, null, null, null, "fe80::1", ips).Select(g => g.VmId), Is.EqualTo(new[] { 103 }), "IPv6, casse ignorée");
                Assert.That(InfraMcpRules.IpsOf(ips, all[2]), Has.Count.EqualTo(1), "doublon d'IPv6 retiré, casse ignorée");
            });
        }

        void FilterGuests_WhenFilters_ShouldKeepTheMatchingOnesAndHideTemplates()
        {
            GuestSummary[] all =
            [
                Guest(101, "web01", tags: "prod"), Guest(102, "db01", "stopped", node: "pve2"), Guest(103, "ct01", type: GuestType.Lxc),
                Guest(9000, "tpl-debian", "stopped", template: true)
            ];

            Assert.Multiple(() =>
            {
                Assert.That(InfraMcpRules.FilterGuests(all, null, null, null, null).Select(g => g.VmId), Is.EqualTo(new[] { 101, 102, 103 }));
                Assert.That(InfraMcpRules.FilterGuests(all, null, "lxc", null, null).Select(g => g.VmId), Is.EqualTo(new[] { 103 }));
                Assert.That(InfraMcpRules.FilterGuests(all, null, "template", null, null).Select(g => g.VmId), Is.EqualTo(new[] { 9000 }));
                Assert.That(InfraMcpRules.FilterGuests(all, "PVE2", null, null, null).Select(g => g.VmId), Is.EqualTo(new[] { 102 }));
                Assert.That(InfraMcpRules.FilterGuests(all, null, "vm", "running", null).Select(g => g.VmId), Is.EqualTo(new[] { 101 }));
                Assert.That(InfraMcpRules.FilterGuests(all, null, null, null, "prod").Select(g => g.VmId), Is.EqualTo(new[] { 101 }), "étiquette");
                Assert.That(InfraMcpRules.FilterGuests(all, null, null, null, "102").Select(g => g.VmId), Is.EqualTo(new[] { 102 }), "n° exact");
            });
        }

        void Health_WhenThePointIsOnAPbsServer_ShouldNotSayGestureAvailable()
        {
            var onPbs = new HealthFindingDto { Category = "PBS", Title = "Job en échec", DatacenterName = "pbs1", Check = "pbs-job", Subject = "j1" };
            var onDc = new HealthFindingDto { Category = "Nœud", Title = "Disque", DatacenterName = "Paris", Check = "pbs-job", Subject = "j1" };
            var report = new HealthReportDto
            {
                Findings = [onPbs, onDc],
                Sections = [new HealthSectionDto { Id = "p1", Name = "pbs1", Kind = HealthSectionKind.Pbs, Findings = [onPbs] },
                            new HealthSectionDto { Id = "dc1", Name = "Paris", Findings = [onDc] }]
            };
            var lines = InfraMcpRules.Health(report, null, 10, _ => true).Split('\n');
            Assert.Multiple(() =>
            {
                Assert.That(lines.Single(l => l.Contains("pbs1", StringComparison.Ordinal)), Does.Not.Contain(Messages.Mcp_Health_Fixable.Trim()));
                Assert.That(lines.Single(l => l.Contains("Paris", StringComparison.Ordinal)), Does.Contain(Messages.Mcp_Health_Fixable.Trim()));
                Assert.That(InfraMcpRules.HealthFix(new HealthFixDto { Check = "pbs-job", TargetId = "p1", Cause = "x", Gesture = "g" }, true), Does.Not.Contain(Messages.Mcp_HealthFix_Ready));
            });
        }

        void ArgumentProblem_WhenARequiredOneIsNullOrAValueIsOutOfTheList_ShouldRefuseIt()
        {
            string[] parameters = ["datacenter", "vmId", "mode"];
            string[] required = ["datacenter", "vmId"];
            var allowed = new Dictionary<string, IReadOnlyList<string>> { ["mode"] = ["all", "security", "package"] };
            Assert.Multiple(() =>
            {
                Assert.That(InfraMcpRules.ArgumentProblem("update_guest_packages", parameters, required, ["datacenter", "vmId"], nulls: ["datacenter"]),
                    Does.StartWith("update_guest_packages : paramètre obligatoire absent : datacenter."), "null : comme absent, pas une erreur imprévue");
                Assert.That(InfraMcpRules.ArgumentProblem("update_guest_packages", parameters, required, ["datacenter", "vmId", "mode"],
                        values: new Dictionary<string, string> { ["mode"] = "securty" }, allowed: allowed),
                    Does.Contain("update_guest_packages").And.Contain("securty").And.Contain("package"),
                    "jamais prise pour « all »");
                Assert.That(InfraMcpRules.ArgumentProblem("update_guest_packages", parameters, required, ["datacenter", "vmId", "mode"],
                    values: new Dictionary<string, string> { ["mode"] = "security", ["datacenter"] = "2" }, allowed: allowed), Is.Null);
                // Free case, brought back to the list's spelling before the tool.
                Assert.That(InfraMcpRules.ArgumentProblem("update_guest_packages", parameters, required, ["datacenter", "vmId", "mode"],
                    values: new Dictionary<string, string> { ["mode"] = "SECURITY" }, allowed: allowed), Is.Null);
                Assert.That(InfraMcpRules.AllowedSpelling(["Start", "Stop"], "start"), Is.EqualTo("Start"));
                // The logged refusal states the VM and the reason.
                Assert.That(InfraMcpRules.RefusalDetail("Labo", 142071, "nom faux"), Does.Contain("142071").And.Contain("Labo").And.Contain("nom faux"));
            });
        }

        // ------------------------------------------------------------------ correctness of the answers
        void GuestVulnerabilities_WhenTheReadFailedOrTheBaseIsUnknown_ShouldNeverSayNoVulnerability()
        {
            var failed = new GuestSoftwareDto { Name = "monitoring", VmId = 105, ReadAt = DateTimeOffset.UtcNow, Error = "Aucune clé SSH de maintenance" };
            var older = failed with
            {
                VulnerabilitiesAt = DateTimeOffset.UtcNow, Packages = [new PackageDto { Name = "curl", Version = "7.68.0", Severity = VulnerabilitySeverity.Low, Count = 1 }]
            };
            var noBase = new GuestSoftwareDto { Name = "monitoring", VmId = 105, ReadAt = DateTimeOffset.UtcNow, Packages = [new PackageDto { Name = "curl", Version = "7.68.0", Lookup = VulnerabilityLookup.Pending }] };

            Assert.Multiple(() =>
            {
                Assert.That(InfraMcpRules.GuestVulnerabilities(failed, 10), Does.Contain("clé SSH"), "rien de lu : la raison");
                Assert.That(InfraMcpRules.GuestVulnerabilities(older, 10), Does.Contain("la suivante a échoué : Aucune clé SSH").And.Contain("curl"));
                Assert.That(InfraMcpRules.GuestVulnerabilities(noBase, 10), Does.Contain(string.Format(CultureInfo.CurrentCulture, Messages.Vuln_Status_NotSearched, "OSV")),
                    "base pas jointe : pourquoi, jamais « aucune faille » seul");
            });
        }

        void ArgumentProblem_WhenANumberIsOutOfTheSchemaBounds_ShouldRefuseItWithTheBounds()
        {
            string[] parameters = ["datacenter", "vmId", "limit"];
            string[] required = ["datacenter", "vmId"];
            var ranges = new Dictionary<string, (double? Min, double? Max)> { ["vmId"] = (100, 999999999), ["limit"] = (1, 500) };
            string? Problem(params (string Name, double Value)[] numbers) => InfraMcpRules.ArgumentProblem("list_guest_tasks", parameters, required,
                ["datacenter", "vmId", "limit"], numbers: numbers.ToDictionary(n => n.Name, n => n.Value), ranges: ranges);

            Assert.Multiple(() =>
            {
                Assert.That(Problem(("vmId", 5), ("limit", 10)), Does.Contain("list_guest_tasks").And.Contain("vmId").And.Contain("999999999"),
                    "plus « introuvable »");
                Assert.That(Problem(("vmId", 105), ("limit", 0)), Does.Contain("limit : 0"), "plus ramené à 1 sans le dire");
                Assert.That(Problem(("vmId", 105), ("limit", 500)), Is.Null, "borne comprise");
            });
        }

        void Health_WhenChecksWereNotDone_ShouldSaySoNotOnlyNothingToLookAt()
        {
            var report = new HealthReportDto
            {
                Skipped = ["Lyon : Ceph illisible"],
                Sections = [new HealthSectionDto { Id = "dc2", Name = "Lyon", Skipped = ["Lyon : Ceph illisible"] }, new HealthSectionDto { Id = "dc1", Name = "Paris" }],
                NotChecked = [new HealthTargetDto { Id = "dc3", Name = "Nantes" }]
            };
            var all = InfraMcpRules.Health(report, null, 10);
            Assert.Multiple(() =>
            {
                Assert.That(all, Does.Contain("Vérifications non faites (1) : Lyon : Ceph illisible").And.Contain("Pas encore vérifiés : Nantes"));
                Assert.That(InfraMcpRules.Health(report, "Paris", 10), Does.Not.Contain("non faites").And.Not.Contain("Nantes"), "celles du datacenter demandé");
            });
        }

        void WithUnreachable_WhenADatacenterIsDown_ShouldSayItBeforeNoResult()
        {
            DatacenterHealth[] datacenters =
            [
                new() { Datacenter = new DatacenterRef("dc1", "Paris", DatacenterProtection.Production), Reachable = false,
                    Error = new ErrorDetail { Code = "UNREACHABLE", Message = "Proxmox « Paris » injoignable." } },
                new() { Datacenter = new DatacenterRef("dc2", "Lyon", DatacenterProtection.Test), Reachable = true }
            ];
            Assert.Multiple(() =>
            {
                Assert.That(InfraMcpRules.WithUnreachable("Aucun résultat.", datacenters),
                    Is.EqualTo("Injoignable, rien n'en est montré : Paris (Proxmox « Paris » injoignable)" + Environment.NewLine + "Aucun résultat."));
                Assert.That(InfraMcpRules.WithUnreachable("web01", datacenters[1..]), Is.EqualTo("web01"));
            });
        }

        void Confirms_WhenTheNameOrTheVmIdIsTyped_ShouldFollowTheScreenRule()
        {
            // A single rule: free capitalization and number accepted, like the screen and the API.
            Assert.Multiple(() =>
            {
                Assert.That(InfraMcpRules.Confirms("web01", 101, " web01 "), Is.True);
                Assert.That(InfraMcpRules.Confirms("web01", 101, "WEB01"), Is.True, "majuscules libres");
                Assert.That(InfraMcpRules.Confirms("web01", 101, "101"), Is.True, "n° de la VM");
                Assert.That(InfraMcpRules.Confirms("web01", 101, "102"), Is.False);
                Assert.That(InfraMcpRules.Confirms("web01", 101, "web02"), Is.False);
                Assert.That(InfraMcpRules.Confirms("web01", 101, null), Is.False);
                Assert.That(InfraMcpRules.Confirms("web01", 101, "  "), Is.False);
            });
        }

        // "sda" as the description says, or "/dev/sda".
        // The tool list leaves out "Node name."; never a format, a unit, an example or a list of values.
        void DescriptionRestatesName_WhenOnlyTheNameIsSaid_ShouldDropItButKeepFormatsAndUnits() =>
            Assert.That(new[]
                {
                    InfraMcpRules.DescriptionRestatesName("get_node", "node", "Node name."),
                    InfraMcpRules.DescriptionRestatesName("edit_firewall_rule", "enabled", "Rule enabled."),
                    InfraMcpRules.DescriptionRestatesName("get_ceph_orphan", "disk", "Disk, e.g. sdb or /dev/sdb."),
                    InfraMcpRules.DescriptionRestatesName("list_guests", "limit", "Max lines (default 100, at most 500)."),
                    InfraMcpRules.DescriptionRestatesName("get_node", "datacenter", "Datacenter id, name or number (list_datacenters).")
                },
                Is.EqualTo(new[] { true, true, false, false, false }));

        // get_ceph_orphan expects the name alone.
        void DevicePath_WhenADiskIsNamedWithoutDev_ShouldGiveTheDevPath() =>
            Assert.That(new[] { InfraMcpRules.DevicePath(" sda "), InfraMcpRules.DevicePath("/dev/sdb"), InfraMcpRules.DiskName(" /dev/sdb "), InfraMcpRules.DiskName("sdc") },
                Is.EqualTo(new[] { "/dev/sda", "/dev/sdb", "sdb", "sdc" }));

        void FilterGuests_WhenAnIpOrSeveralWords_ShouldFindTheVm()
        {
            GuestSummary[] all = [Guest(101, "docker-01"), Guest(102, "docker-02"), Guest(103, "web01")];
            var ips = new Dictionary<(string, int), IReadOnlyList<string>> { [("dc1", 101)] = ["172.21.110.112/24"], [("dc1", 103)] = ["172.22.30.77"] };
            Assert.Multiple(() =>
            {
                Assert.That(InfraMcpRules.FilterGuests(all, null, null, null, "172.21.110.112", ips).Select(g => g.VmId), Is.EqualTo(new[] { 101 }), "IP entière");
                Assert.That(InfraMcpRules.FilterGuests(all, null, null, null, "110.112", ips).Select(g => g.VmId), Is.EqualTo(new[] { 101 }), "IP partielle");
                Assert.That(InfraMcpRules.FilterGuests(all, null, null, null, "docker 02", ips).Select(g => g.VmId), Is.EqualTo(new[] { 102 }), "mots séparés");
                Assert.That(InfraMcpRules.FilterGuests(all, null, null, null, "172.22.30.77").Select(g => g.VmId), Is.Empty, "sans adresses connues");
                Assert.That(InfraMcpRules.Guest(all[2], InfraMcpRules.IpsOf(ips, all[2])), Does.EndWith(", IP 172.22.30.77"));
                Assert.That(InfraMcpRules.IpsOf(ips, all[0]), Is.EqualTo(new[] { "172.21.110.112" }), "masque retiré");
            });
        }

        void ArmingNeeded_WhenRequestsWait_ShouldSayNothingWasDoneAndGiveEachLink()
        {
            var request = new TokenArmingRequestDto
            {
                Id = 12, DatacenterId = "dc1", DatacenterName = "Paris", Summary = "Démarrer web01", Minutes = 15,
                ExpiresAt = new DateTimeOffset(2026, 10, 22, 14, 35, 0, TimeSpan.Zero)
            };

            var text = InfraMcpRules.ArmingNeeded([(request, "https://wilco/armement/dc1/12")], TimeSpan.Zero);

            Assert.Multiple(() =>
            {
                Assert.That(text, Does.StartWith("Rien n'est fait").And.Contain("rappelez cet outil"));
                Assert.That(text, Does.Contain("Paris : Démarrer web01 → https://wilco/armement/dc1/12 (demande n° 12, en attente jusqu'à 14:35"));
            });
        }

        void NewVmOptions_WhenContainerTemplatesExist_ShouldListTemplatesAppliancesAndStorages()
        {
            var options = new NewVmOptionsDto
            {
                ContainerTemplates = [new NewLxcTemplateDto("pve1", "local:vztmpl/debian-12.tar.zst", "debian-12.tar.zst", 1)],
                Appliances = [new NewLxcApplianceDto("alpine-3.20.tar.zst", "Alpine 3.20")],
                Bridges = [new NewVmBridgeDto("pve1", "vmbr0")]
            };
            var text = InfraMcpRules.NewVmOptions(options);
            Assert.Multiple(() =>
            {
                Assert.That(text, Does.Contain("local:vztmpl/debian-12.tar.zst@pve1"));
                Assert.That(text, Does.Contain("Ponts : vmbr0@pve1"));
                Assert.That(text, Does.Contain("alpine-3.20.tar.zst (Alpine 3.20)"));
            });
        }

        void ArgumentProblem_WhenMissingOrUnknown_ShouldNameItWithTheParameters()
        {
            string[] parameters = ["datacenter", "vmId", "snapshot", "confirmName", "startAfter"];
            string[] required = ["datacenter", "vmId", "snapshot", "confirmName"];
            Assert.Multiple(() =>
            {
                Assert.That(InfraMcpRules.ArgumentProblem("rollback_snapshot", parameters, required, ["datacenter", "vmId", "snapshot"]),
                    Does.Contain("rollback_snapshot").And.Contain("confirmName").And.Contain("startAfter"));
                Assert.That(InfraMcpRules.ArgumentProblem("rollback_snapshot", parameters, required, ["datacenter", "vmId", "name", "confirmName"]),
                    Does.StartWith("rollback_snapshot : paramètre inconnu : name."));
                Assert.That(InfraMcpRules.ArgumentProblem("rollback_snapshot", parameters, required, ["datacenter", "vmId", "snapshot", "confirmName"]), Is.Null);
            });
        }

        void Operation_WhenATaskOrAJobIsStarted_ShouldGiveTheTaskAndTheOperationNumber()
        {
            var task = InfraMcpRules.Operation("Démarrage de web01 (101)", new OperationResult { Upid = "UPID:pve1:1", OperationNumber = "11111.26A-42" });
            var job = InfraMcpRules.Job("Création de web02", new JobDto
            {
                Id = "j1", Tool = "new-vm", Title = "Nouvelle VM web02", DatacenterId = "dc1", DatacenterName = "Paris", RequestedBy = "x", OperationNumber = "11711.26A-43"
            });

            Assert.Multiple(() =>
            {
                Assert.That(task, Does.Contain("c'est lancé").And.Contain("UPID:pve1:1").And.Contain("11111.26A-42"));
                Assert.That(InfraMcpRules.Operation("Libérer le disque du moniteur", new OperationResult { Done = "Moniteur pve2 : 1,5 Go libérés." }),
                    Does.EndWith("Moniteur pve2 : 1,5 Go libérés."), "réussite rendue par l'API, comme le toast");
                Assert.That(InfraMcpRules.Operation("x", new OperationResult { Warning = "Encore sous le seuil.", Done = "y" }), Does.EndWith("Encore sous le seuil."));
                Assert.That(job, Does.Contain("opération « Nouvelle VM web02 »").And.Contain("list_tasks").And.EndWith("N° 11711.26A-43."));
            });
        }

        void Sheet_WhenTheOsIsKnown_ShouldPutItOnItsOwnLastLineWithoutTrailingNewline()
        {
            var detail = new GuestDetailDto
            {
                Datacenter = new DatacenterRef("dc1", "Paris", DatacenterProtection.Production), Summary = Guest(101, "web01") with { OsLabel = "Debian 12" }, Cores = 2, MemoryMb = 8192
            };
            var lines = InfraMcpRules.Sheet(detail, null, null).Split('\n');
            Assert.Multiple(() =>
            {
                Assert.That(lines[^1], Is.EqualTo("OS : Debian 12"));
                Assert.That(lines[^2], Does.StartWith("Gestes").Or.Not.Contain("OS :"), "la ligne d'avant ne porte pas l'OS");
            });
        }

        void NewVmOptions_WhenAnIsoIsOnEveryNodeOrOnSome_ShouldListItOnceWithItsNodesIfNeeded()
        {
            var options = new NewVmOptionsDto
            {
                Nodes = [new NewVmNodeDto { Name = "pve1" }, new NewVmNodeDto { Name = "pve2" }],
                Isos =
                [
                    new NewVmIsoDto { Node = "pve1", VolId = "local:iso/debian.iso", CTime = 2 }, new NewVmIsoDto { Node = "pve2", VolId = "local:iso/debian.iso", CTime = 2 },
                    new NewVmIsoDto { Node = "pve2", VolId = "local:iso/win.iso", CTime = 1 }
                ]
            };
            Assert.That(InfraMcpRules.NewVmOptions(options), Does.Contain("ISO : local:iso/debian.iso, local:iso/win.iso (pve2)"));
        }

        void FindDatacenter_WhenIdNameOrNumber_ShouldFindItAmongMineOnly()
        {
            IReadOnlyList<DatacenterDto> mine = [Dc("dc-a", "Paris", 1), Dc("dc-b", "Lyon", 2)];

            Assert.Multiple(() =>
            {
                Assert.That(InfraMcpRules.FindDatacenter(mine, "dc-b")?.Name, Is.EqualTo("Lyon"));
                Assert.That(InfraMcpRules.FindDatacenter(mine, " paris ")?.Id, Is.EqualTo("dc-a"), "nom, casse ignorée");
                Assert.That(InfraMcpRules.FindDatacenter(mine, "2")?.Id, Is.EqualTo("dc-b"), "n°");
                Assert.That(InfraMcpRules.FindDatacenter(mine, "dc-z"), Is.Null, "hors de mon périmètre : inconnu");
                Assert.That(InfraMcpRules.FindDatacenter(mine, ""), Is.Null);
            });
        }

        void Lines_WhenMoreThanTheLimitOrNone_ShouldSayHowManyMoreOrNoResult()
        {
            var text = InfraMcpRules.Lines([1, 2, 3], i => $"ligne {i}", 2);

            Assert.Multiple(() =>
            {
                Assert.That(text, Does.Contain("ligne 1").And.Contain("ligne 2").And.Not.Contain("ligne 3"));
                Assert.That(text, Does.Contain("Et 1 de plus"));
                Assert.That(InfraMcpRules.Lines(Array.Empty<int>(), i => "", 2), Is.EqualTo("Aucun résultat."));
                Assert.That(InfraMcpRules.Limit(null), Is.EqualTo(InfraMcpRules.DefaultLimit));
                Assert.That(InfraMcpRules.Limit(10_000), Is.EqualTo(InfraMcpRules.MaxLimit));
            });
        }

        void FindDatacenter_WhenTheShortNameOfTheAddresses_ShouldFindIt()
        {
            IReadOnlyList<DatacenterDto> mine = [Dc("0f8e-guid", "Lyon Lab", 2), Dc("1a2b-guid", "Paris DC1", 1)];
            Assert.Multiple(() =>
            {
                Assert.That(InfraMcpRules.FindDatacenter(mine, "lyon-lab")?.Id, Is.EqualTo("0f8e-guid"), "nom d'adresse (liens, armement)");
                Assert.That(InfraMcpRules.FindDatacenter(mine, "paris-dc1")?.Id, Is.EqualTo("1a2b-guid"));
                Assert.That(InfraMcpRules.FindDatacenter(mine, "lyon"), Is.Null, "pas de début de nom");
            });
        }

        void Backups_WhenADatacenterIsAsked_ShouldSayTheFiguresAreForAllDatacenters()
        {
            var report = new BackupsReportDto { Guests = 36, Late = 5 };
            Assert.Multiple(() =>
            {
                Assert.That(InfraMcpRules.Backups(report, "dc1", null, 10), Does.Contain("tous les datacenters"));
                Assert.That(InfraMcpRules.Backups(report, null, null, 10), Does.Not.Contain("tous les datacenters"));
            });
        }

        void Job_WhenTheJobRunsInPhases_ShouldCountThePhasesNotZeroSteps()
        {
            var job = new JobDto
            {
                Id = "j1", Tool = "guest-delete", Title = "Supprimer web01", DatacenterId = "dc1", DatacenterName = "Paris", RequestedBy = "x",
                Phases = [new JobPhaseDto { Index = 0, Label = "web01 (101)" }]
            };
            Assert.That(InfraMcpRules.Job("Suppression de web01 (101)", job), Does.Contain("étapes : 1"));
        }

        void Sheet_WhenAQemuVmIsPaused_ShouldSayPausedNotRunning()
        {
            var detail = new GuestDetailDto
            {
                Datacenter = new DatacenterRef("dc1", "Paris", DatacenterProtection.Test), Summary = Guest(113, "sandbox"), QmpStatus = "paused"
            };
            Assert.That(InfraMcpRules.Sheet(detail, null, null), Does.StartWith("sandbox (113) : VM en pause sur pve1"));
        }

        void Vulnerabilities_WhenMoreUnreadVmsThanTheLimit_ShouldCountThemAll()
        {
            var report = new VulnerabilityReportDto
            {
                Unread = [.. Enumerable.Range(100, 5).Select(i => new UnreadGuestDto { Guest = new GuestRefDto { Name = $"vm{i}", VmId = i }, Reason = "clé" })]
            };
            Assert.That(InfraMcpRules.Vulnerabilities(report, 2), Does.Contain("Non lues (5) : vm100 (100) : clé, vm101 (101) : clé, +3"));
        }

        void TaskLog_WhenLongerThanTheLimit_ShouldGiveTheStateAndTheLastLines()
        {
            var log = new TaskLogDto { State = TaskState.Error, ExitStatus = "ERROR: backup failed", Lines = ["un", "deux", "trois", "quatre"] };
            var text = InfraMcpRules.TaskLog("UPID:pve1:1", log, 2);
            Assert.That(text, Is.EqualTo(string.Join(Environment.NewLine, "Tâche UPID:pve1:1 : ERROR: backup failed. Dernières lignes du journal : 2 sur 4.", "trois", "quatre")));
        }

        void Node_WhenCpuIsShown_ShouldWritePercentLikeTheScreens(double cpu, string whole)
        {
            var line = InfraMcpRules.Node(new NodeSummary { DatacenterId = "dc1", Name = "pve1", DatacenterName = "Paris", CpuUsage = cpu });
            Assert.That(line, Does.Contain(DisplayFormat.WholePercent(cpu)).And.Contain(whole + DisplayFormat.PercentSign));
        }

        void Guest_WhenChangesArePending_ShouldSayTheCountOnce()
        {
            var line = InfraMcpRules.Guest(Guest(106, "backup-srv") with { PendingChanges = [new("memory", "1024", "2048", false), new("cores", "2", "4", false), new("agent", null, "1", false)] });
            Assert.That(line, Does.EndWith(", 3 changements de config en attente"));
        }

        void Guest_ShouldSayTheStatusInTheAnswerLanguage() =>
            // "VM stopped, Labo sur pve-demo3": English and French mixed.
            Assert.That(InfraMcpRules.Guest(Guest(102, "db01", "stopped")), Does.StartWith("db01 (102) : VM arrêtée, "));

        void NewVmOptions_WhenNoContainerTemplate_ShouldNotMentionContainers() =>
            Assert.That(InfraMcpRules.NewVmOptions(new NewVmOptionsDto()), Does.Not.Contain("conteneurs"));

        // Preview of a bulk action, RAM per VM, schedule read from JSON.
        void MassPreview_WhenSomeVmsAreLeftOut_ShouldCountThemWithoutNamingThem()
        {
            var text = InfraMcpRules.MassPreview("démarrer", "Paris", [new McpMassItem("web-01", 101, "stopped")], ["db-02 (102) : modèle"], 2, "abc123abc123",
                "web-01", 100);

            Assert.That(text, Does.StartWith("Aperçu (démarrer) : 1 VM du datacenter Paris.").And.Contain("web-01 (101) : stopped")
                .And.Contain("Laissée de côté : db-02 (102) : modèle").And.Contain("Écartées : 2 VM").And.Contain("previewId : abc123abc123").And.Contain("« web-01 »"));
        }

        void MemoryItems_WhenAnItemIsMalformedOrRepeated_ShouldRefuseIt()
        {
            var (items, _) = InfraMcpRules.MemoryItems(["101=2048", " 102 = 1024 "]);
            Assert.That(items, Is.EqualTo(new[] { (101, 2048L), (102, 1024L) }));
            foreach (var wrong in new[] { "101", "101=0", "x=1", "101=-5" })
                Assert.That(InfraMcpRules.MemoryItems([wrong]).Items, Is.Null, wrong);
            Assert.That(InfraMcpRules.MemoryItems(["101=1", "101=2"]).Error, Does.Contain("101=2"), "une VM deux fois");
        }

        void Schedule_WhenJsonIsGiven_ShouldTakeTheToolDatacenterAndNoPasskey()
        {
            var (request, _) = InfraMcpRules.Schedule("""{"datacenterId":"autre","name":"Nuit","steps":[{"kind":"Reboot"}],"passkey":{}}""", "dc1");
            Assert.That(request is { DatacenterId: "dc1", Name: "Nuit", Passkey: null } && request.Steps[0].Kind == ActionStepKind.Reboot, Is.True);
            Assert.That(InfraMcpRules.Schedule("{pas du json", "dc1").Error, Does.StartWith("Programmation illisible"));
        }

        void Schedule_WhenAMemberOrAnItemIsNull_ShouldBeUnreadable()
        {
            string[] nulls =
            [
                """{"name":null}""", """{"name":"n","steps":null}""", """{"name":"n","vmIds":null,"steps":[{"kind":"Start"}]}""",
                """{"name":"n","when":null,"steps":[{"kind":"Start"}]}""", """{"name":"n","steps":[null]}""",
                """{"name":"n","nodeNames":[null],"steps":[{"kind":"Start"}]}""", """{"name":"n","steps":[{"kind":"Start","groups":[null]}]}"""
            ];
            foreach (var json in nulls)
            {
                var (request, error) = InfraMcpRules.Schedule(json, "dc1");
                Assert.That(request is null && error is not null && error.StartsWith("Programmation illisible", StringComparison.Ordinal), Is.True, json);
                // "Programmation illisible : null" did not say what to fix.
                Assert.That(error, Does.Not.EndWith(": null"), json);
            }
        }

        void States_WhenAJobACloudInitOrANodeCheckIsShown_ShouldBeInTheAnswerLanguage()
        {
            // "Job "x" : Running", "cloud-init UpToDate", "NTP : Fix" remained in raw English.
            var job = new JobDto { Id = "j1", Tool = "t", Title = "Mise à jour", DatacenterId = "dc1", DatacenterName = "Paris", RequestedBy = "x", State = JobState.Running };
            var fix = new NodeFixResultDto
            {
                Checks = new NodeChecksDto
                {
                    Datacenter = new DatacenterRef("dc1", "Paris", DatacenterProtection.Test), Node = "pve1",
                    Checks = [new NodeCheckDto { Code = "clock", Label = "Horloge", State = NodeCheckState.Fix, Message = "décalée" }]
                }
            };
            Assert.Multiple(() =>
            {
                Assert.That(InfraMcpRules.JobAction("Étape relancée", job), Does.Contain(Messages.Mcp_Val_JobState_Running).And.Not.Contain("Running"));
                Assert.That(InfraMcpRules.CloudInit("web01", new CloudInitDto { State = CloudInitState.UpToDate }), Does.Not.Contain("UpToDate"));
                Assert.That(InfraMcpRules.NodeFix("Corriger", fix), Does.Contain("Horloge : " + Messages.Mcp_Val_NodeCheckState_Fix + " ;"));
            });
        }

        void HasNullItem_WhenAListCarriesANull_ShouldSaySo()
        {
            Assert.That(InfraMcpRules.HasNullItem(System.Text.Json.JsonSerializer.SerializeToElement(new string?[] { "a", null })), Is.True);
            Assert.That(InfraMcpRules.HasNullItem(System.Text.Json.JsonSerializer.SerializeToElement(new[] { "a" })), Is.False);
            Assert.That(InfraMcpRules.HasNullItem(System.Text.Json.JsonSerializer.SerializeToElement("x")), Is.False);
            Assert.That(InfraMcpRules.HasNullItem(System.Text.Json.JsonSerializer.SerializeToElement<string?>(null)), Is.False, "null seul : absent");
        }
    }
}
