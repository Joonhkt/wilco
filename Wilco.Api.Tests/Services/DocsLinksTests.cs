using Entities.Services;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class DocsLinksTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Rewrite_ShouldMapRepositoryLinksToHelpPage", Rewrite_ShouldMapRepositoryLinksToHelpPage),
            ("""Rewrite_WhenAnchorOfTheSamePage_ShouldKeepThePage ("#detruire-un-client", "clients-admin", "/help/clients-admin#detruire-un-client")""", () => Rewrite_WhenAnchorOfTheSamePage_ShouldKeepThePage("#detruire-un-client", "clients-admin", "/help/clients-admin#detruire-un-client")),
            ("""Rewrite_WhenAnchorOfTheSamePage_ShouldKeepThePage ("#sommaire", "README", "/help#sommaire")""", () => Rewrite_WhenAnchorOfTheSamePage_ShouldKeepThePage("#sommaire", "README", "/help#sommaire")),
            ("""Rewrite_WhenAnchorOfTheSamePage_ShouldKeepThePage ("sante.md#seuils", "clients-admin", "/help/sante#seuils")""", () => Rewrite_WhenAnchorOfTheSamePage_ShouldKeepThePage("sante.md#seuils", "clients-admin", "/help/sante#seuils")),
            ("""Rewrite_WhenAnchorOfTheSamePage_ShouldKeepThePage ("#seuils", "../x", "#seuils")""", () => Rewrite_WhenAnchorOfTheSamePage_ShouldKeepThePage("#seuils", "../x", "#seuils")),
            ("""WithSiteAddress_WhenHelpShowsTheProductionAddress_ShouldShowTheVisitedSite ("https://wilco-labo.example.local:8082/", "<code>claude mcp add wilco https://wilco-labo.example.local:8082/mcp</code>")""", () => WithSiteAddress_WhenHelpShowsTheProductionAddress_ShouldShowTheVisitedSite("https://wilco-labo.example.local:8082/", "<code>claude mcp add wilco https://wilco-labo.example.local:8082/mcp</code>")),
            ("""WithSiteAddress_WhenHelpShowsTheProductionAddress_ShouldShowTheVisitedSite ("http://172.21.3.2:8081", "<code>claude mcp add wilco http://172.21.3.2:8081/mcp</code>")""", () => WithSiteAddress_WhenHelpShowsTheProductionAddress_ShouldShowTheVisitedSite("http://172.21.3.2:8081", "<code>claude mcp add wilco http://172.21.3.2:8081/mcp</code>")),
            ("""Rewrite_WhenTheLinkRunsAScript_ShouldBeNeutralized ("javascript:alert(1)")""", () => Rewrite_WhenTheLinkRunsAScript_ShouldBeNeutralized("javascript:alert(1)")),
            ("""Rewrite_WhenTheLinkRunsAScript_ShouldBeNeutralized ("JavaScript:alert(1)")""", () => Rewrite_WhenTheLinkRunsAScript_ShouldBeNeutralized("JavaScript:alert(1)")),
            ("""Rewrite_WhenTheLinkRunsAScript_ShouldBeNeutralized ("java\tscript:alert(1)")""", () => Rewrite_WhenTheLinkRunsAScript_ShouldBeNeutralized("java\tscript:alert(1)")),
            ("""Rewrite_WhenTheLinkRunsAScript_ShouldBeNeutralized (" javascript:alert(1)")""", () => Rewrite_WhenTheLinkRunsAScript_ShouldBeNeutralized(" javascript:alert(1)")),
            ("""Rewrite_WhenTheLinkRunsAScript_ShouldBeNeutralized ("javascript://%0aalert(1)")""", () => Rewrite_WhenTheLinkRunsAScript_ShouldBeNeutralized("javascript://%0aalert(1)")),
            ("""Rewrite_WhenTheLinkRunsAScript_ShouldBeNeutralized ("data:text/html,<script>alert(1)</script>")""", () => Rewrite_WhenTheLinkRunsAScript_ShouldBeNeutralized("data:text/html,<script>alert(1)</script>")),
            ("""Rewrite_WhenTheLinkRunsAScript_ShouldBeNeutralized ("vbscript:msgbox(1)")""", () => Rewrite_WhenTheLinkRunsAScript_ShouldBeNeutralized("vbscript:msgbox(1)")),
            ("""IsSafeAttribute_ShouldOnlyKeepHarmlessAttributes ("id", true)""", () => IsSafeAttribute_ShouldOnlyKeepHarmlessAttributes("id", true)),
            ("""IsSafeAttribute_ShouldOnlyKeepHarmlessAttributes ("class", true)""", () => IsSafeAttribute_ShouldOnlyKeepHarmlessAttributes("class", true)),
            ("""IsSafeAttribute_ShouldOnlyKeepHarmlessAttributes ("data-step", true)""", () => IsSafeAttribute_ShouldOnlyKeepHarmlessAttributes("data-step", true)),
            ("""IsSafeAttribute_ShouldOnlyKeepHarmlessAttributes ("onclick", false)""", () => IsSafeAttribute_ShouldOnlyKeepHarmlessAttributes("onclick", false)),
            ("""IsSafeAttribute_ShouldOnlyKeepHarmlessAttributes ("OnMouseOver", false)""", () => IsSafeAttribute_ShouldOnlyKeepHarmlessAttributes("OnMouseOver", false)),
            ("""IsSafeAttribute_ShouldOnlyKeepHarmlessAttributes ("style", false)""", () => IsSafeAttribute_ShouldOnlyKeepHarmlessAttributes("style", false)),
            ("""IsSafeAttribute_ShouldOnlyKeepHarmlessAttributes ("href", false)""", () => IsSafeAttribute_ShouldOnlyKeepHarmlessAttributes("href", false)),
            ("""IsSafeAttribute_ShouldOnlyKeepHarmlessAttributes ("src", false)""", () => IsSafeAttribute_ShouldOnlyKeepHarmlessAttributes("src", false)),
            ("""IsSlug_ShouldOnlyAcceptPageNames ("sante", true)""", () => IsSlug_ShouldOnlyAcceptPageNames("sante", true)),
            ("""IsSlug_ShouldOnlyAcceptPageNames ("../appsettings", false)""", () => IsSlug_ShouldOnlyAcceptPageNames("../appsettings", false)),
            ("""IsSlug_ShouldOnlyAcceptPageNames ("Sante", false)""", () => IsSlug_ShouldOnlyAcceptPageNames("Sante", false)),
            ("""IsSlug_ShouldOnlyAcceptPageNames ("", false)""", () => IsSlug_ShouldOnlyAcceptPageNames("", false)),
            ("""IsImage_ShouldRejectPathsAndOtherFiles ("dashboard.png", true)""", () => IsImage_ShouldRejectPathsAndOtherFiles("dashboard.png", true)),
            ("""IsImage_ShouldRejectPathsAndOtherFiles ("../../etc/passwd", false)""", () => IsImage_ShouldRejectPathsAndOtherFiles("../../etc/passwd", false)),
            ("""IsImage_ShouldRejectPathsAndOtherFiles ("note.md", false)""", () => IsImage_ShouldRejectPathsAndOtherFiles("note.md", false)));

        void Rewrite_ShouldMapRepositoryLinksToHelpPage()
        {
            (string url, string expected)[] cases =
            [
                ("sante.md", "/help/sante"),
                ("./outils.md#evacuer-un-noeud", "/help/outils#evacuer-un-noeud"),
                ("README.md", "/help"),
                ("images/dashboard.png", "/help/images/dashboard.png"),
                ("https://pve.proxmox.com/wiki", "https://pve.proxmox.com/wiki"),
                ("#seuils", "#seuils"),
                ("../README.md", "../README.md"),
            ];
            var fautes = new List<string>();
            foreach (var (url, expected) in cases)
            {
                var obtenu = DocsLinks.Rewrite(url);
                if (!Equals(obtenu, expected))
                    fautes.Add($"({url}) : attendu {expected}, obtenu {obtenu}");
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Rewrite_WhenAnchorOfTheSamePage_ShouldKeepThePage(string url, string page, string expected) =>
            Assert.That(DocsLinks.Rewrite(url, page), Is.EqualTo(expected));

        void WithSiteAddress_WhenHelpShowsTheProductionAddress_ShouldShowTheVisitedSite(string baseUri, string expected) =>
            Assert.That(DocsLinks.WithSiteAddress($"<code>claude mcp add wilco {DocsLinks.DocumentedSiteAddress}/mcp</code>", baseUri), Is.EqualTo(expected));

        // <summary>A "javascript:" link in the docs was rendered as is in the Help page (script on click).</summary>
        void Rewrite_WhenTheLinkRunsAScript_ShouldBeNeutralized(string url) => Assert.That(DocsLinks.Rewrite(url, "sante"), Is.EqualTo("#"));

        void IsSafeAttribute_ShouldOnlyKeepHarmlessAttributes(string name, bool safe) => Assert.That(DocsLinks.IsSafeAttribute(name), Is.EqualTo(safe));

        void IsSlug_ShouldOnlyAcceptPageNames(string slug, bool valid) => Assert.That(DocsLinks.IsSlug(slug), Is.EqualTo(valid));

        void IsImage_ShouldRejectPathsAndOtherFiles(string file, bool valid) => Assert.That(DocsLinks.IsImage(file), Is.EqualTo(valid));
    }
}
