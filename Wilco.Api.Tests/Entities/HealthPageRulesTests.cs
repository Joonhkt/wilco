using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Health page: severity, ring, link and title of a block, items of the chosen block, search, busy button, author name.</summary>
[TestFixture]
public sealed class HealthPageRulesTests
{
    private static HealthFindingDto Finding(string title, string category = "Nœud", string? dc = null, params string[] items) => new()
    {
        Category = category, Title = title, Severity = HealthSeverity.Warning, DatacenterName = dc,
        Items = items.Select(i => new HealthItemDto { Label = i }).ToList()
    };

    private static HealthReportDto Report(HealthFindingDto onParis, HealthFindingDto onLyon) => new()
    {
        Findings = [onParis, onLyon],
        Skipped = ["a", "b"],
        Sections =
        [
            new HealthSectionDto { Id = "dc-1", Name = "Paris", Findings = [onParis], Skipped = ["a"] },
            new HealthSectionDto { Id = "dc-2", Name = "Lyon", Findings = [onLyon], Skipped = ["b"] }
        ]
    };

    [Test]
    public void NothingToRefresh_WhenEveryBlockIsReducedToHerVms_ShouldBeTrue()
    {
        // Account limited to VMs: "Run the checks again" ran nothing again (the API returns the last report).
        static HealthReportDto R(HealthSectionDto[] sections, params HealthTargetDto[] notChecked) => new() { Sections = sections, NotChecked = notChecked };
        var partial = new HealthSectionDto { Id = "dc-1", Name = "Labo" };
        var whole = new HealthSectionDto { Id = "dc-2", Name = "Paris" };
        var pbs = new HealthSectionDto { Id = "pbs-1", Name = "PBS", Kind = HealthSectionKind.Pbs };
        bool Whole(string id) => id == "dc-2";

        Assert.Multiple(() =>
        {
            Assert.That(HealthPageRules.NothingToRefresh(R([partial]), Whole), Is.True, "un bloc réduit à ses VM");
            Assert.That(HealthPageRules.NothingToRefresh(R([partial, pbs]), Whole), Is.False, "un PBS se relance");
            Assert.That(HealthPageRules.NothingToRefresh(R([partial, whole]), Whole), Is.False, "un datacenter entier se relance");
            Assert.That(HealthPageRules.NothingToRefresh(R([]), Whole), Is.False, "première vérification : bouton gardé");
            Assert.That(HealthPageRules.NothingToRefresh(null, Whole), Is.False, "rapport pas lu");
            Assert.That(HealthPageRules.NothingToRefresh(R([partial], new HealthTargetDto { Id = "dc-2", Name = "Paris" }), Whole), Is.False, "en attente d'une 1re vérification");
            Assert.That(HealthPageRules.NothingToRefresh(R([partial], new HealthTargetDto { Id = "dc-3", Name = "Lyon" }), Whole), Is.True, "en attente mais hors de son entier");
        });
    }

    [Test]
    public void SeverityCss_WhenEachSeverity_ShouldGiveItsClassIconAndNames()
    {
        Assert.Multiple(() =>
        {
            Assert.That(HealthPageRules.SeverityCss(HealthSeverity.Critical), Is.EqualTo("critical"));
            Assert.That(HealthPageRules.SeverityCss(HealthSeverity.Warning), Is.EqualTo("warning"));
            Assert.That(HealthPageRules.SeverityCss(HealthSeverity.Info), Is.EqualTo("info"));
            Assert.That(HealthPageRules.SeverityIcon(HealthSeverity.Critical), Is.EqualTo("bi-x-octagon-fill"));
            Assert.That(HealthPageRules.SeverityIcon(HealthSeverity.Warning), Is.EqualTo("bi-exclamation-triangle-fill"));
            Assert.That(HealthPageRules.SeverityIcon(HealthSeverity.Info), Is.EqualTo("bi-info-circle-fill"));
            foreach (var severity in new[] { HealthSeverity.Critical, HealthSeverity.Warning, HealthSeverity.Info })
            {
                Assert.That(HealthPageRules.SeverityPlural(severity), Is.Not.Empty);
                Assert.That(HealthPageRules.SeveritySingular(severity), Is.Not.EqualTo(HealthPageRules.SeverityPlural(severity)));
            }
        });
    }

    [Test]
    public void Number_WhenFractionOrWhole_ShouldKeepTwoDecimalsWithAPoint()
    {
        Assert.Multiple(() =>
        {
            Assert.That(HealthPageRules.Number(12.3456), Is.EqualTo("12.35"));
            Assert.That(HealthPageRules.Number(4), Is.EqualTo("4"));
            Assert.That(HealthPageRules.Circumference, Is.EqualTo(2 * Math.PI * 34).Within(1e-9));
        });
    }

    [Test]
    public void RuleAnchor_WhenNumberOrText_ShouldPrefixTheSameWay()
    {
        Assert.Multiple(() =>
        {
            Assert.That(HealthPageRules.RuleAnchor(12L), Is.EqualTo("health-ignored-12"));
            Assert.That(HealthPageRules.RuleAnchor("abc"), Is.EqualTo("health-ignored-abc"));
        });
    }

    [Test]
    public void BlockLink_WhenIdGiven_ShouldPointToTheListOfThatBlock()
    {
        Assert.That(HealthPageRules.BlockLink("dc-1"), Does.StartWith("/health?dc="));
    }

    [Test]
    public void BlockTitle_WhenErrorOrSkippedChecks_ShouldNameTheBlockAndTheState()
    {
        var failed = new HealthSectionDto { Id = "x", Name = "Metz", Error = "boom" };
        var one = new HealthSectionDto { Id = "x", Name = "Paris", Skipped = ["a"] };
        var two = new HealthSectionDto { Id = "x", Name = "Paris", Skipped = ["a", "b"] };
        var none = new HealthSectionDto { Id = "x", Name = "Paris" };

        Assert.Multiple(() =>
        {
            Assert.That(HealthPageRules.BlockTitle(failed), Does.StartWith("Metz").And.Not.Contain("boom"));
            Assert.That(HealthPageRules.BlockTitle(one), Does.StartWith("Paris").And.Contain("1"));
            Assert.That(HealthPageRules.BlockTitle(two), Does.StartWith("Paris").And.Contain("2"));
            Assert.That(HealthPageRules.BlockTitle(one), Is.Not.EqualTo(HealthPageRules.BlockTitle(none)));
            Assert.That(HealthPageRules.BlockTitle(failed), Is.Not.EqualTo(HealthPageRules.BlockTitle(none)));
        });
    }

    [Test]
    public void Scoped_WhenBlockChosenOrNot_ShouldKeepOnlyThatBlockOrEverything()
    {
        var paris = Finding("RAM", dc: "Paris");
        var lyon = Finding("CPU", dc: "Lyon");
        var report = Report(paris, lyon);

        Assert.Multiple(() =>
        {
            Assert.That(HealthPageRules.Scoped(report, null), Is.EqualTo(new[] { paris, lyon }));
            Assert.That(HealthPageRules.Scoped(report, "dc-2"), Is.EqualTo(new[] { lyon }));
            Assert.That(HealthPageRules.Scoped(report, "inconnu"), Is.Empty);
            Assert.That(HealthPageRules.UnknownBlock(report, "inconnu"), Is.True);
            Assert.That(HealthPageRules.UnknownBlock(report, "dc-2"), Is.False);
            Assert.That(HealthPageRules.UnknownBlock(report, null), Is.False);
            Assert.That(HealthPageRules.ScopedSkipped(report, null), Is.EqualTo(new[] { "a", "b" }));
            Assert.That(HealthPageRules.ScopedSkipped(report, "dc-1"), Is.EqualTo(new[] { "a" }));
        });
    }

    private static HealthIgnoredDto Ignored(long id, string? section, string category, HealthSeverity severity, string title, params string[] keys) => new()
    {
        Decision = new HealthDecisionDto
        {
            Id = id, Scope = section is null ? HealthIgnoreScope.Check : HealthIgnoreScope.Alert, Check = "c", SectionId = section, SectionName = section,
            Category = category, Title = title, Severity = severity, CreatedBy = "x"
        },
        Findings = keys.Select(k => new HealthFindingDto { Category = category, Title = title, Key = k, Severity = severity }).ToList()
    };

    [Test]
    public void IgnoredShown_WhenBlockSeverityFamilyOrSearchChosen_ShouldFollowTheSameFiltersAsTheList()
    {
        var report = new HealthReportDto
        {
            Ignored =
            [
                Ignored(1, "dc-a", "Nœud", HealthSeverity.Warning, "RAM de A", "dc-a/ram/n1"),
                Ignored(2, "dc-b", "Nœud", HealthSeverity.Warning, "RAM de B", "dc-b/ram/n1"),
                Ignored(3, null, "Sauvegardes", HealthSeverity.Info, "Partout", "dc-a/bk/x", "dc-b/bk/y", "dc-b/bk/z")
            ]
        };
        var none = new HashSet<HealthSeverity>();
        var noFamily = new HashSet<string>();
        string[] families = ["Nœud", "Sauvegardes"];
        List<long> Ids(IReadOnlyList<HealthIgnoredDto> shown) => [.. shown.Select(i => i.Decision.Id)];

        var all = HealthPageRules.IgnoredShown(report, null, none, noFamily, families, null, null);
        var blockA = HealthPageRules.IgnoredShown(report, "dc-a", none, noFamily, families, null, null);
        var blockB = HealthPageRules.IgnoredShown(report, "dc-b", none, noFamily, families, null, null);
        var warnings = HealthPageRules.IgnoredShown(report, null, new HashSet<HealthSeverity> { HealthSeverity.Warning }, noFamily, families, null, null);
        var family = HealthPageRules.IgnoredShown(report, null, none, new HashSet<string> { "Sauvegardes" }, families, null, null);
        var unknownFamily = HealthPageRules.IgnoredShown(report, null, none, new HashSet<string> { "Sauvegardes" }, ["Sauvegardes"], null, null);
        var search = HealthPageRules.IgnoredShown(report, null, none, noFamily, families, "ram de b", null);
        var focused = HealthPageRules.IgnoredShown(report, "dc-a", new HashSet<HealthSeverity> { HealthSeverity.Critical }, noFamily, families, null, "2");

        Assert.Multiple(() =>
        {
            Assert.That(Ids(all), Is.EqualTo(new long[] { 1, 2, 3 }));
            Assert.That(Ids(blockA), Is.EqualTo(new long[] { 1, 3 }), "sa décision et celle de « tous les blocs »");
            Assert.That(blockA.Single(i => i.Decision.Id == 3).Findings, Has.Count.EqualTo(1), "« N de ce type » : ceux du bloc");
            Assert.That(blockB.Single(i => i.Decision.Id == 3).Findings, Has.Count.EqualTo(2));
            Assert.That(Ids(warnings), Is.EqualTo(new long[] { 1, 2 }));
            Assert.That(Ids(family), Is.EqualTo(new long[] { 3 }));
            Assert.That(Ids(unknownFamily), Is.EqualTo(new long[] { 1, 2, 3 }), "une famille sans case n'est jamais masquée");
            Assert.That(Ids(search), Is.EqualTo(new long[] { 2 }));
            Assert.That(Ids(focused), Is.EqualTo(new long[] { 2 }), "la règle du lien reste, quels que soient les filtres");
        });
    }

    [Test]
    public void KindIcon_WhenDatacenterOrPbs_ShouldDifferAndBlockTitleShouldNameTheKind()
    {
        var dc = new HealthSectionDto { Id = "a", Name = "Production", Kind = HealthSectionKind.Datacenter };
        var pbs = dc with { Id = "b", Kind = HealthSectionKind.Pbs };

        Assert.Multiple(() =>
        {
            Assert.That(HealthPageRules.KindIcon(HealthSectionKind.Datacenter), Is.EqualTo("bi-buildings"));
            Assert.That(HealthPageRules.KindIcon(HealthSectionKind.Pbs), Is.EqualTo("bi-archive"));
            Assert.That(HealthPageRules.BlockTitle(dc), Is.Not.EqualTo(HealthPageRules.BlockTitle(pbs)));
            Assert.That(HealthPageRules.BlockTitle(pbs), Does.Contain(HealthPageRules.KindName(HealthSectionKind.Pbs)));
        });
    }

    [Test]
    public void MatchesSearch_WhenTextInAnyFieldOrEmpty_ShouldIgnoreCaseAndKeepAllOnEmpty()
    {
        var finding = Finding("RAM haute", "Nœud", "Paris", "pve1", "pve2");

        Assert.Multiple(() =>
        {
            Assert.That(HealthPageRules.MatchesSearch(finding, null), Is.True);
            Assert.That(HealthPageRules.MatchesSearch(finding, "  "), Is.True);
            Assert.That(HealthPageRules.MatchesSearch(finding, " ram "), Is.True);
            Assert.That(HealthPageRules.MatchesSearch(finding, "NŒUD"), Is.True);
            Assert.That(HealthPageRules.MatchesSearch(finding, "paris"), Is.True);
            Assert.That(HealthPageRules.MatchesSearch(finding, "PVE2"), Is.True);
            Assert.That(HealthPageRules.MatchesSearch(finding, "disque"), Is.False);
        });
    }

    [Test]
    public void Searched_WhenTextGiven_ShouldKeepOnlyMatchingPointsForCountersPrioritiesAndList()
    {
        var ram = Finding("RAM haute", "Nœud", "Paris", "pve1");
        var disk = Finding("Disque plein", "Stockage", "Paris", "pve2");

        Assert.Multiple(() =>
        {
            Assert.That(HealthPageRules.Searched([ram, disk], null), Has.Count.EqualTo(2));
            Assert.That(HealthPageRules.Searched([ram, disk], "disque"), Is.EqualTo(new[] { disk }));
            Assert.That(HealthPageRules.Searched([ram, disk], "introuvable"), Is.Empty);
        });
    }

    [Test]
    public void LastChecked_WhenABlockWasRecheckedAfterTheFullRun_ShouldGiveTheBlockTime()
    {
        var full = new DateTimeOffset(2026, 11, 6, 16, 28, 0, TimeSpan.Zero);
        var block = full.AddMinutes(10);

        Assert.Multiple(() =>
        {
            Assert.That(HealthPageRules.LastChecked(full, [new HealthSectionDto { Id = "a", Name = "A", FinishedAt = block }]), Is.EqualTo((block, false)));
            Assert.That(HealthPageRules.LastChecked(full, [new HealthSectionDto { Id = "a", Name = "A", FinishedAt = full.AddMinutes(-5) }]), Is.EqualTo((full, true)));
            Assert.That(HealthPageRules.LastChecked(null, []), Is.Null);
        });
    }

    [Test]
    public void IsBusy_WhenPendingOrRunCovers_ShouldBeBusyOnlyForTheCoveredTargets()
    {
        IReadOnlySet<string> none = new HashSet<string>();
        IReadOnlySet<string> all = new HashSet<string> { "*" };
        IReadOnlySet<string> one = new HashSet<string> { "dc-1" };
        var full = new HealthRunDto { Targets = null };
        var partial = new HealthRunDto { Targets = [new HealthTargetDto { Id = "dc-2", Name = "Lyon" }] };

        Assert.Multiple(() =>
        {
            Assert.That(HealthPageRules.IsBusy(none, null, null), Is.False);
            Assert.That(HealthPageRules.IsBusy(none, null, "dc-1"), Is.False);
            Assert.That(HealthPageRules.IsBusy(all, null, "dc-1"), Is.True);
            Assert.That(HealthPageRules.IsBusy(one, null, "dc-1"), Is.True);
            Assert.That(HealthPageRules.IsBusy(one, null, "dc-2"), Is.False);
            Assert.That(HealthPageRules.IsBusy(one, null, null), Is.False);
            Assert.That(HealthPageRules.IsBusy(none, full, "dc-1"), Is.True);
            Assert.That(HealthPageRules.IsBusy(none, partial, null), Is.True);
            Assert.That(HealthPageRules.IsBusy(none, partial, "dc-2"), Is.True);
            Assert.That(HealthPageRules.IsBusy(none, partial, "dc-1"), Is.False);
        });
    }

    [Test]
    public void MayName_WhenWhoRequested_ShouldShowTheNameToAccountReadersTheAuthorAndForAutomaticRuns()
    {
        Assert.Multiple(() =>
        {
            Assert.That(HealthPageRules.MayName(true, "me", "other"), Is.True);
            Assert.That(HealthPageRules.MayName(false, "me", "other"), Is.False);
            Assert.That(HealthPageRules.MayName(false, "me", "ME"), Is.True);
            Assert.That(HealthPageRules.MayName(false, "me", null), Is.True);
            Assert.That(HealthPageRules.MayName(false, "me", ""), Is.True);
            Assert.That(HealthPageRules.MayName(false, null, "other"), Is.False);
            // "View as": the rights and name of the viewed person, not those of the admin who is looking.
            var support = new UiAccess(new HashSet<string> { UserRoles.WilcoClients }, [Spaces.Clients], ViewingAs: true);
            var (sees, me) = HealthPageRules.Reader(support, "admin@example.org", "sarah@example.org");
            Assert.That(HealthPageRules.MayName(sees, me, "admin@example.org"), Is.False, "« manuel, par une autre personne », comme sa vraie connexion");
            Assert.That(HealthPageRules.MayName(sees, me, "sarah@example.org"), Is.True);
        });
    }
}
