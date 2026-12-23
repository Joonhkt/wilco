using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Docker page: tab, starting view, classes of a row, "⋯" menu, stack counts, gauge of a stack.</summary>
[TestFixture]
public sealed class DockerPageRulesTests
{
    private static DockerCandidateDto Candidate(string? project = null, IReadOnlyList<string>? projects = null) => new()
    {
        DatacenterId = "lab", DatacenterName = "Labo", VmName = "vm", Project = project, Projects = projects ?? []
    };

    private static DockerContainerDto Container(string name, string? stack) => new() { Id = name, Name = name, Stack = stack };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("TabDatacenter_WhenSingleTabOrAll_ShouldGiveTheOnlyOneOrNone", TabDatacenter_WhenSingleTabOrAll_ShouldGiveTheOnlyOneOrNone),
            ("IsAll_WhenAllChosenOrOneTab_ShouldBeTrue", IsAll_WhenAllChosenOrOneTab_ShouldBeTrue),
            ("InitialView_WhenRememberedOrNot_ShouldStartOnStacksUnlessAnotherViewWasChosen", InitialView_WhenRememberedOrNot_ShouldStartOnStacksUnlessAnotherViewWasChosen),
            ("Forced_ShouldGiveKillAndForceRestartOnly", Forced_ShouldGiveKillAndForceRestartOnly),
            ("CandidateStacks_WhenProjectsOrSingleProject_ShouldListThem", CandidateStacks_WhenProjectsOrSingleProject_ShouldListThem),
            ("PileWidth_WhenOutOfRange_ShouldClampToZeroAndHundredPercent", PileWidth_WhenOutOfRange_ShouldClampToZeroAndHundredPercent),
            ("MenuActions_WhenRights_ShouldOfferOnlyWhatIsAllowed", MenuActions_WhenRights_ShouldOfferOnlyWhatIsAllowed),
            ("RowCss_WhenStaleSelectedOrInAStack_ShouldCombineClasses", RowCss_WhenStaleSelectedOrInAStack_ShouldCombineClasses),
            ("HidesEmptyStacks_WhenOnlyRunningOrAnImageIsChosen_ShouldHide", HidesEmptyStacks_WhenOnlyRunningOrAnImageIsChosen_ShouldHide),
            ("StackCount_WhenStacksAndLooseContainerStacks_ShouldCountEachNameOnce", StackCount_WhenStacksAndLooseContainerStacks_ShouldCountEachNameOnce),
            ("StackNames_ShouldSortByNameAndKeepNoStackLast", StackNames_ShouldSortByNameAndKeepNoStackLast),
            ("JoinDates_WhenAPartIsMissing_ShouldOmitIt", JoinDates_WhenAPartIsMissing_ShouldOmitIt));
    }

    private static void TabDatacenter_WhenSingleTabOrAll_ShouldGiveTheOnlyOneOrNone()
    {
        Assert.That(DockerPageRules.TabDatacenter(["lab"], "x", true), Is.EqualTo("lab"));
        Assert.That(DockerPageRules.TabDatacenter(["lab", "prod"], "", true), Is.Null);
        Assert.That(DockerPageRules.TabDatacenter(["lab", "prod"], "prod", false), Is.EqualTo("prod"));
    }

    private static void IsAll_WhenAllChosenOrOneTab_ShouldBeTrue()
    {
        Assert.That(DockerPageRules.IsAll("", "", 3), Is.True);
        Assert.That(DockerPageRules.IsAll("lab", "", 1), Is.True);
        Assert.That(DockerPageRules.IsAll("lab", "", 2), Is.False);
    }

    private static void InitialView_WhenRememberedOrNot_ShouldStartOnStacksUnlessAnotherViewWasChosen()
    {
        Assert.That(DockerPageRules.InitialView(null), Is.EqualTo(DockerViewRules.ByStack));
        Assert.That(DockerPageRules.InitialView(DockerViewRules.ByStack), Is.EqualTo(DockerViewRules.ByStack));
        Assert.That(DockerPageRules.InitialView(DockerViewRules.ByHost), Is.EqualTo(DockerViewRules.ByHost));
        Assert.That(DockerPageRules.InitialView(""), Is.Empty);
    }

    private static void Forced_ShouldGiveKillAndForceRestartOnly()
    {
        Assert.That(DockerPageRules.Forced(DockerAction.Stop), Is.EqualTo(DockerAction.Kill));
        Assert.That(DockerPageRules.Forced(DockerAction.Restart), Is.EqualTo(DockerAction.ForceRestart));
        Assert.That(DockerPageRules.Forced(DockerAction.Start), Is.Null);
    }

    private static void CandidateStacks_WhenProjectsOrSingleProject_ShouldListThem()
    {
        Assert.That(DockerPageRules.CandidateStacks(Candidate(projects: ["outils", "web"])), Is.EqualTo("outils, web"));
        Assert.That(DockerPageRules.CandidateStacks(Candidate(project: "web")), Is.EqualTo("web"));
        Assert.That(DockerPageRules.CandidateStacks(Candidate()), Is.Empty);
    }

    private static void PileWidth_WhenOutOfRange_ShouldClampToZeroAndHundredPercent()
    {
        Assert.That(DockerPageRules.PileWidth(0.456), Is.EqualTo("46%"));
        Assert.That(DockerPageRules.PileWidth(-1), Is.EqualTo("0%"));
        Assert.That(DockerPageRules.PileWidth(7), Is.EqualTo("100%"));
    }

    private static void MenuActions_WhenRights_ShouldOfferOnlyWhatIsAllowed()
    {
        Assert.That(DockerPageRules.MenuActions(false, false), Is.Empty);
        Assert.That(DockerPageRules.MenuActions(true, false), Is.EqualTo(new[] { DockerAction.Restart }));
        Assert.That(DockerPageRules.MenuActions(true, true), Is.EqualTo(new[] { DockerAction.Restart, DockerAction.Update, DockerAction.Remove }));
        Assert.That(DockerPageRules.MenuActions(false, true), Is.EqualTo(new[] { DockerAction.Update, DockerAction.Remove }));
    }

    private static void RowCss_WhenStaleSelectedOrInAStack_ShouldCombineClasses()
    {
        Assert.That(DockerPageRules.RowCss(true, true, DockerViewRules.ByStack, true), Is.EqualTo("dkc-stale dkp-in-pile"));
        Assert.That(DockerPageRules.RowCss(false, true, DockerViewRules.ByHost, true), Is.EqualTo("row-selected"));
        Assert.That(DockerPageRules.RowCss(false, false, DockerViewRules.ByStack, false), Is.Empty);
    }

    private static void HidesEmptyStacks_WhenOnlyRunningOrAnImageIsChosen_ShouldHide()
    {
        IReadOnlySet<string> none = new HashSet<string>();
        Assert.That(DockerPageRules.HidesEmptyStacks(none, "stopped", none), Is.False);
        Assert.That(DockerPageRules.HidesEmptyStacks(new HashSet<string> { "running" }, "stopped", none), Is.True);
        Assert.That(DockerPageRules.HidesEmptyStacks(new HashSet<string> { "stopped" }, "stopped", none), Is.False);
        Assert.That(DockerPageRules.HidesEmptyStacks(none, "stopped", new HashSet<string> { "nginx" }), Is.True);
    }

    private static void StackCount_WhenStacksAndLooseContainerStacks_ShouldCountEachNameOnce()
    {
        var read = new DockerHostReadDto
        {
            DatacenterId = "lab",
            Stacks = [new DockerStackDto { Name = "web" }, new DockerStackDto { Name = "db" }],
            Containers = [Container("a", "web"), Container("b", "tools"), Container("c", null)]
        };
        Assert.That(DockerPageRules.StackCount(read), Is.EqualTo(3));
    }

    private static void StackNames_ShouldSortByNameAndKeepNoStackLast()
    {
        Assert.That(DockerPageRules.StackNames(["web", null, "db", "web"], ""), Is.EqualTo(new[] { "db", "web", "" }));
    }

    private static void JoinDates_WhenAPartIsMissing_ShouldOmitIt()
    {
        Assert.That(DockerPageRules.JoinDates("a", "b"), Is.EqualTo("a · b"));
        Assert.That(DockerPageRules.JoinDates(null, "b"), Is.EqualTo("b"));
        Assert.That(DockerPageRules.JoinDates(null, null), Is.Empty);
    }

    [Test]
    public void ImageLabel_WhenDockerGivesOnlyTheDigest_ShouldSayLocalImageWithTheShortDigestInTheTitle()
    {
        // outils-redis-1 showed "sha256:98c6…" (64 characters) in Docker and the Inventory.
        const string digest = "sha256:98c6ca8f397f86e469be0123456789abcdef0123456789abcdef0123456789ab";
        Assert.Multiple(() =>
        {
            Assert.That(DockerPageRules.ImageLabel(digest), Is.EqualTo("image locale"));
            Assert.That(DockerPageRules.ImageTitle(digest), Does.EndWith("sha256:98c6ca8f397f"));
            Assert.That(DockerPageRules.ImageLabel("98c6ca8f397f"), Is.EqualTo("image locale"));
            Assert.That(DockerPageRules.ImageLabel("redis:7-alpine"), Is.EqualTo("redis:7-alpine"));
            Assert.That(DockerPageRules.ImageTitle("ghcr.io/acme/app@sha256:98c6ca8f397f86e4"), Is.EqualTo("ghcr.io/acme/app@sha256:98c6ca8f397f86e4"));
            Assert.That(DockerPageRules.ImageLabel("cafe"), Is.EqualTo("cafe"));
            Assert.That(DockerPageRules.ImageLabel(null), Is.Empty);
        });
    }
}
