using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Core of the Health page: ring of a block, "To handle first" items, filters ticked by default in the list view.</summary>
[TestFixture]
public sealed class HealthOverviewTests
{
    private const double Circumference = 213.6;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("KindsByKey_WhenTheFindingBelongsToAPbsBlock_ShouldReadThePbsNotTheDatacenter", KindsByKey_WhenTheFindingBelongsToAPbsBlock_ShouldReadThePbsNotTheDatacenter),
            ("Priorities_ShouldKeepTheMostSevereFirstInTheReceivedOrder", Priorities_ShouldKeepTheMostSevereFirstInTheReceivedOrder),
            ("Rest_WhenPrioritiesAreShownFirst_ShouldListOnlyTheOthersInTheReceivedOrder", Rest_WhenPrioritiesAreShownFirst_ShouldListOnlyTheOthersInTheReceivedOrder),
            ("Order_WhenSeverityIsEqual_ShouldGoByProductionThenDatacenterThenCategory", Order_WhenSeverityIsEqual_ShouldGoByProductionThenDatacenterThenCategory),
            ("SectionsByKey_WhenTheReportComesFromJson_ShouldFindTheBlockOfAFlattenedFinding", SectionsByKey_WhenTheReportComesFromJson_ShouldFindTheBlockOfAFlattenedFinding),
            ("ParseSeverity_WhenAddressGivesAValue_ShouldKeepOnlyKnownSeverities", ParseSeverity_WhenAddressGivesAValue_ShouldKeepOnlyKnownSeverities),
            ("ToggleChecked_WhenTheLastCheckedValueIsUnchecked_ShouldKeepIt", ToggleChecked_WhenTheLastCheckedValueIsUnchecked_ShouldKeepIt),
            ("ShowOnly_ShouldRetainOneSeverityThenClearTheFilter", ShowOnly_ShouldRetainOneSeverityThenClearTheFilter),
            ("Priorities_WhenSeverityIsEqual_ShouldPutProductionFirst", Priorities_WhenSeverityIsEqual_ShouldPutProductionFirst),
            ("Checked_WhenTheDatacenterWasAddedAfterTheLastRun_ShouldBeFalse", Checked_WhenTheDatacenterWasAddedAfterTheLastRun_ShouldBeFalse),
            ("CheckedAt_WhenTheBlockWasRecheckedAfterTheFullRun_ShouldGiveTheBlockTime", CheckedAt_WhenTheBlockWasRecheckedAfterTheFullRun_ShouldGiveTheBlockTime),
            ("RingArcs_WhenSeveralSeverities_ShouldSplitTheCircleInOrderWithAGap", RingArcs_WhenSeveralSeverities_ShouldSplitTheCircleInOrderWithAGap),
            ("RingArcs_WhenNothingToReport_ShouldDrawNoArc", RingArcs_WhenNothingToReport_ShouldDrawNoArc),
            ("SeverityLink_WhenACounterIsClicked_ShouldOpenTheListFilteredOnItsSeverity", SeverityLink_WhenACounterIsClicked_ShouldOpenTheListFilteredOnItsSeverity),
            ("RingArcs_WhenOneSeverity_ShouldDrawTheFullCircleWithoutGap", RingArcs_WhenOneSeverity_ShouldDrawTheFullCircleWithoutGap),
            ("RingArcs_WhenAShareIsShorterThanTheGap_ShouldKeepHalfOfIt", RingArcs_WhenAShareIsShorterThanTheGap_ShouldKeepHalfOfIt),
            ("ToggleChecked_WhenNothingIsFiltered_ShouldUncheckOnlyThisValue", ToggleChecked_WhenNothingIsFiltered_ShouldUncheckOnlyThisValue),
            ("ToggleChecked_WhenEveryValueIsCheckedAgain_ShouldStopFiltering", ToggleChecked_WhenEveryValueIsCheckedAgain_ShouldStopFiltering),
            ("ToggleChecked_WhenAValueNoLongerProposedIsRetained_ShouldStillUncheckTheOthers", ToggleChecked_WhenAValueNoLongerProposedIsRetained_ShouldStillUncheckTheOthers));

        void KindsByKey_WhenTheFindingBelongsToAPbsBlock_ShouldReadThePbsNotTheDatacenter()
        {
            var onPbs = new HealthFindingDto { Category = "Sauvegardes", Title = "Job en échec", Severity = HealthSeverity.Warning, Key = "pbs-1|job-failed|j1" };
            var onDc = new HealthFindingDto { Category = "Nœud", Title = "RAM", Severity = HealthSeverity.Warning, Key = "dc-1|node-ram|pve1" };
            var report = new HealthReportDto
            {
                Findings = [onPbs, onDc],
                Sections =
                [
                    new HealthSectionDto { Id = "dc-1", Name = "Paris", Kind = HealthSectionKind.Datacenter, Findings = [onDc] },
                    new HealthSectionDto { Id = "pbs-1", Name = "Sauvegarde", Kind = HealthSectionKind.Pbs, Findings = [onPbs] }
                ]
            };

            var kinds = HealthOverview.KindsByKey(report);

            Assert.Multiple(() =>
            {
                Assert.That(kinds.GetValueOrDefault(onPbs.Key!), Is.EqualTo(EndpointKind.Pbs));
                Assert.That(kinds.GetValueOrDefault(onDc.Key!), Is.EqualTo(EndpointKind.Pve));
            });
        }

        void Priorities_ShouldKeepTheMostSevereFirstInTheReceivedOrder()
        {
            HealthFindingDto[] findings =
            [
                Finding("info", HealthSeverity.Info),
                Finding("avertissement 1", HealthSeverity.Warning),
                Finding("critique 1", HealthSeverity.Critical),
                Finding("avertissement 2", HealthSeverity.Warning),
                Finding("critique 2", HealthSeverity.Critical)
            ];

            Assert.Multiple(() =>
            {
                Assert.That(HealthOverview.Priorities(findings, 3).Select(f => f.Title), Is.EqualTo(new[] { "critique 1", "critique 2", "avertissement 1" }));
                Assert.That(HealthOverview.Priorities(findings, 10), Has.Count.EqualTo(5));
                Assert.That(HealthOverview.Priorities(findings, 0), Is.Empty);
            });
        }

        void Rest_WhenPrioritiesAreShownFirst_ShouldListOnlyTheOthersInTheReceivedOrder()
        {
            HealthFindingDto[] findings =
            [
                Finding("info", HealthSeverity.Info),
                Finding("avertissement 1", HealthSeverity.Warning),
                Finding("critique 1", HealthSeverity.Critical),
                Finding("avertissement 2", HealthSeverity.Warning)
            ];
            var priorities = HealthOverview.Priorities(findings, 2);

            Assert.Multiple(() =>
            {
                Assert.That(HealthOverview.Rest(findings, priorities).Select(f => f.Title), Is.EqualTo(new[] { "info", "avertissement 2" }));
                Assert.That(HealthOverview.Rest(findings, []), Has.Count.EqualTo(4));
                Assert.That(HealthOverview.Rest(findings, HealthOverview.Priorities(findings, 10)), Is.Empty);
            });
        }

        void Order_WhenSeverityIsEqual_ShouldGoByProductionThenDatacenterThenCategory()
        {
            HealthFindingDto[] findings =
            [
                new() { Severity = HealthSeverity.Warning, Category = "Stockage", Title = "d", DatacenterName = "Lyon Lab" },
                new() { Severity = HealthSeverity.Warning, Category = "Sauvegardes", Title = "c", DatacenterName = "Metz" },
                new() { Severity = HealthSeverity.Warning, Category = "Nœud", Title = "b", DatacenterName = "Metz" },
                new() { Severity = HealthSeverity.Warning, Category = "Nœud", Title = "a", DatacenterName = "Lyon Lab" },
                new() { Severity = HealthSeverity.Critical, Category = "Zone", Title = "critique", DatacenterName = "Lyon Lab" }
            ];

            var ordered = HealthOverview.Order(findings, f => f.DatacenterName == "Metz");

            Assert.Multiple(() =>
            {
                Assert.That(ordered.Select(f => f.Title), Is.EqualTo(new[] { "critique", "b", "c", "a", "d" }));
                Assert.That(HealthOverview.Order(ordered, f => f.DatacenterName == "Metz").Select(f => f.Title), Is.EqualTo(ordered.Select(f => f.Title)), "idempotent : écran, API et MCP s'accordent");
            });
        }

        void SectionsByKey_WhenTheReportComesFromJson_ShouldFindTheBlockOfAFlattenedFinding()
        {
            var finding = new HealthFindingDto
            {
                Category = "Nœud", Title = "RAM", Severity = HealthSeverity.Warning, Key = "dc-1|node-ram|pve1",
                Items = [new HealthItemDto { Label = "pve1" }]
            };
            var sent = new HealthReportDto { Findings = [finding], Sections = [new HealthSectionDto { Id = "dc-1", Name = "Paris", Findings = [finding] }] };
            var report = System.Text.Json.JsonSerializer.Deserialize<HealthReportDto>(System.Text.Json.JsonSerializer.Serialize(sent))!;

            var sections = HealthOverview.SectionsByKey(report);

            Assert.Multiple(() =>
            {
                Assert.That(report.Findings[0], Is.Not.EqualTo(report.Sections[0].Findings[0]), "copies distinctes après JSON");
                Assert.That(sections.TryGetValue(report.Findings[0].Key!, out var section) ? section : null, Is.EqualTo("dc-1"));
            });
        }

        void ParseSeverity_WhenAddressGivesAValue_ShouldKeepOnlyKnownSeverities()
        {
            var fautes = new List<string>();
            foreach (var (value, expected) in ParseSeverity_WhenAddressGivesAValue_ShouldKeepOnlyKnownSeveritiesCases)
            {
                try { Check(value, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({value}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? value, HealthSeverity? expected)
            {
                Assert.That(HealthOverview.ParseSeverity(value), Is.EqualTo(expected));
            }
        }

        void ToggleChecked_WhenTheLastCheckedValueIsUnchecked_ShouldKeepIt()
        {
            var selected = new HashSet<string> { "PBS" };

            Assert.Multiple(() =>
            {
                Assert.That(HealthOverview.ToggleChecked(selected, "PBS", ["Ceph", "Nœud", "PBS"]), Is.SameAs(selected), "le filtre ne vide jamais la liste");
                Assert.That(HealthOverview.IsLastChecked(selected, "PBS", ["Ceph", "Nœud", "PBS"]), Is.True);
                Assert.That(HealthOverview.IsLastChecked(selected, "Ceph", ["Ceph", "Nœud", "PBS"]), Is.False, "case décochée");
                Assert.That(HealthOverview.IsLastChecked(new HashSet<string>(), "PBS", ["PBS"]), Is.True, "seule famille proposée");
                Assert.That(HealthOverview.IsLastChecked(new HashSet<string>(), "PBS", ["Ceph", "PBS"]), Is.False);
            });
        }

        void ShowOnly_ShouldRetainOneSeverityThenClearTheFilter()
        {
            var critical = HealthOverview.ShowOnly(new HashSet<HealthSeverity>(), HealthSeverity.Critical);

            Assert.Multiple(() =>
            {
                Assert.That(critical, Is.EquivalentTo(new[] { HealthSeverity.Critical }));
                Assert.That(HealthOverview.IsOnly(critical, HealthSeverity.Critical), Is.True);
                Assert.That(HealthOverview.ShowOnly(critical, HealthSeverity.Critical), Is.Empty, "second clic : toutes les gravités");
                Assert.That(HealthOverview.ShowOnly(critical, HealthSeverity.Info), Is.EquivalentTo(new[] { HealthSeverity.Info }));
                Assert.That(HealthOverview.IsOnly(new HashSet<HealthSeverity>(), HealthSeverity.Info), Is.False, "sans filtre, aucun compteur enfoncé");
            });
        }

        void Priorities_WhenSeverityIsEqual_ShouldPutProductionFirst()
        {
            HealthFindingDto[] findings =
            [
                new() { Severity = HealthSeverity.Warning, Category = "Nœud", Title = "labo", DatacenterName = "Lyon Lab" },
                new() { Severity = HealthSeverity.Warning, Category = "Sauvegardes", Title = "boréal", DatacenterName = "Metz" },
                new() { Severity = HealthSeverity.Critical, Category = "Nœud", Title = "critique labo", DatacenterName = "Lyon Lab" }
            ];

            var top = HealthOverview.Priorities(findings, 3, f => f.DatacenterName == "Metz");

            Assert.That(top.Select(f => f.Title), Is.EqualTo(new[] { "critique labo", "boréal", "labo" }), "la gravité d'abord, puis la production");
        }

        void Checked_WhenTheDatacenterWasAddedAfterTheLastRun_ShouldBeFalse()
        {
            HealthSectionDto[] sections = [new() { Kind = HealthSectionKind.Datacenter, Id = "dc1", Name = "Paris" }, new() { Kind = HealthSectionKind.Pbs, Id = "dc2", Name = "PBS" }];
            Assert.Multiple(() =>
            {
                Assert.That(HealthOverview.Checked(sections, "dc1"), Is.True);
                Assert.That(HealthOverview.Checked(sections, "dc2"), Is.False);
                Assert.That(HealthOverview.Checked([], "dc1"), Is.False);
            });
        }

        void CheckedAt_WhenTheBlockWasRecheckedAfterTheFullRun_ShouldGiveTheBlockTime()
        {
            var full = new DateTimeOffset(2026, 11, 17, 18, 12, 0, TimeSpan.Zero);
            var report = new HealthReportDto
            {
                CheckedAt = full,
                Sections =
                [
                    new() { Id = "labo", Name = "Labo", Kind = HealthSectionKind.Datacenter, FinishedAt = full.AddMinutes(30) },
                    new() { Id = "pbs1", Name = "pbs1", Kind = HealthSectionKind.Pbs, FinishedAt = full.AddMinutes(45) },
                    new() { Id = "sans-heure", Name = "Sans heure", Kind = HealthSectionKind.Datacenter }
                ]
            };
            var root = RepositoryFiles.RepositoryRoot();
            Assert.Multiple(() =>
            {
                Assert.That(HealthOverview.CheckedAt(report, "labo"), Is.EqualTo(full.AddMinutes(30)));
                Assert.That(HealthOverview.CheckedAt(report, "pbs1"), Is.EqualTo(full), "un bloc PBS ne déplace pas l'heure d'un datacenter");
                Assert.That(HealthOverview.CheckedAt(report, "sans-heure"), Is.EqualTo(full));
                Assert.That(HealthOverview.CheckedAt(report, "absent"), Is.EqualTo(full));
                Assert.That(RepositoryFiles.ReadSource(Path.Combine(root, "Wilco.Web/Pages/Datacenters/DatacenterCard.razor")), Does.Not.Contain("DisplayFormat.Time(health.CheckedAt)"));
                Assert.That(RepositoryFiles.ReadSource(Path.Combine(root, "Wilco.Web/Shared/Components/Widgets/HealthWidget.razor")), Does.Not.Contain("DisplayFormat.DateTime(report.CheckedAt)"));
            });
        }

        void RingArcs_WhenSeveralSeverities_ShouldSplitTheCircleInOrderWithAGap()
        {
            var arcs = HealthOverview.RingArcs(1, 4, 2, Circumference, 2);

            Assert.Multiple(() =>
            {
                Assert.That(arcs.Select(a => a.Severity), Is.EqualTo(new[] { HealthSeverity.Critical, HealthSeverity.Warning, HealthSeverity.Info }));
                Assert.That(arcs.Select(a => Math.Round(a.Length, 1)), Is.EqualTo(new[] { 28.5, 120.1, 59.0 }), "part de chaque gravité moins l'écart");
                Assert.That(arcs.Select(a => Math.Round(a.DashOffset, 1)), Is.EqualTo(new[] { 0, -30.5, -152.6 }), "chaque arc part où finit la part du précédent");
            });
        }

        void RingArcs_WhenNothingToReport_ShouldDrawNoArc()
        {
            Assert.Multiple(() =>
            {
                Assert.That(HealthOverview.RingArcs(0, 0, 0, Circumference, 2), Is.Empty);
                Assert.That(HealthOverview.RingArcs(-1, 0, 0, Circumference, 2), Is.Empty, "compte négatif ignoré");
            });
        }

        void SeverityLink_WhenACounterIsClicked_ShouldOpenTheListFilteredOnItsSeverity()
        {
            var link = HealthOverview.SeverityLink(HealthSeverity.Warning);

            Assert.That(link, Is.EqualTo("/health?view=list&severity=warning"));
            Assert.That(HealthOverview.ParseSeverity(link[(link.IndexOf("severity=", StringComparison.Ordinal) + 9)..]), Is.EqualTo(HealthSeverity.Warning));
        }

        void RingArcs_WhenOneSeverity_ShouldDrawTheFullCircleWithoutGap()
        {
            var arcs = HealthOverview.RingArcs(0, 2, 0, Circumference, 2);

            Assert.That(arcs, Is.EqualTo(new[] { new HealthRingArc(HealthSeverity.Warning, Circumference, 0) }));
        }

        void RingArcs_WhenAShareIsShorterThanTheGap_ShouldKeepHalfOfIt()
        {
            var arcs = HealthOverview.RingArcs(1, 300, 0, Circumference, 2);

            Assert.That(arcs[0].Length, Is.EqualTo(Circumference / 301 / 2).Within(1e-9), "arc d'un seul point toujours visible");
        }

        void ToggleChecked_WhenNothingIsFiltered_ShouldUncheckOnlyThisValue()
        {
            var selected = HealthOverview.ToggleChecked(new HashSet<string>(), "Ceph", ["Ceph", "Nœud", "PBS"]);

            Assert.That(selected, Is.EquivalentTo(new[] { "Nœud", "PBS" }));
        }

        void ToggleChecked_WhenEveryValueIsCheckedAgain_ShouldStopFiltering()
        {
            var selected = HealthOverview.ToggleChecked(new HashSet<string> { "Nœud", "PBS" }, "Ceph", ["Ceph", "Nœud", "PBS"]);

            Assert.That(selected, Is.Empty, "tout coché : aucun filtre, une seule façon de dire « tout »");
        }

        void ToggleChecked_WhenAValueNoLongerProposedIsRetained_ShouldStillUncheckTheOthers()
        {
            var selected = HealthOverview.ToggleChecked(new HashSet<string> { "Ancienne", "Ceph", "PBS" }, "Ceph", ["Ceph", "PBS"]);

            Assert.That(selected, Is.EquivalentTo(new[] { "Ancienne", "PBS" }));
        }
    }

    private static HealthFindingDto Finding(string title, HealthSeverity severity) => new() { Category = "Nœud", Title = title, Severity = severity };

    private static readonly (string? value, HealthSeverity? expected)[] ParseSeverity_WhenAddressGivesAValue_ShouldKeepOnlyKnownSeveritiesCases =
    [
        ("critical", HealthSeverity.Critical),
        ("warning", HealthSeverity.Warning),
        ("info", HealthSeverity.Info),
        ("Critical", null),
        ("", null),
        (null, null),
    ];
}
