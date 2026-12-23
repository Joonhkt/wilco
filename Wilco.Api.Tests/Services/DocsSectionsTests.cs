using Entities.Constants;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class DocsSectionsTests
{
    private const string Readme = """
        # wilco — documentation

        Intro : [Installation](installation.md) est citée hors section.

        - [Liste d'introduction](intro.md)

        ## Infrastructure

        - [L'espace Infrastructure](espace-infrastructure.md) — par où commencer.

        ### Mettre en place

        - [Installation](installation.md) — conteneurs.
        - [Premiers pas](./premiers-pas.md#jeton) — jetons.

        ### Utiliser

        - ![Capture](images/sante.png) [Santé](sante.md)
        - [Proxmox](https://pve.proxmox.com) puis [Dashboard](dashboard.md "Vue d'ensemble")

        ## Labo

        1. [L'espace Labo](espace-labo.md)
        2. [Guide du labo](labo.md)
        * [Doublon](sante.md)

        ```
        ## Pas une section
        - [Faux](faux.md)
        ```

        ## Clients

        - [L'espace Clients](espace-clients.md)

        ## Commun

        - [Navigation](navigation.md)
        - [Accueil du dépôt](README.md)
        - Texte sans lien

        # Annexe

        - [Hors section](annexe.md)
        """;

    private static readonly IReadOnlyList<DocsSection> _Sections = DocsSections.Parse(Readme);

    private static readonly string[] _Admin = [Spaces.Infrastructure, Spaces.Labo, Spaces.Clients];

    private static readonly string[] _Developer = [Spaces.Labo];

    private static IEnumerable<string> Slugs(string title) => _Sections.Single(s => s.Title == title).Entries.Select(e => e.Slug);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ReservedFor_WhenAdminOrDevPage_ShouldGiveTheRolesThatDescribeItsRights", ReservedFor_WhenAdminOrDevPage_ShouldGiveTheRolesThatDescribeItsRights),
            ("SpaceOf_ShouldOnlyRecognizeSpacesWithoutCase", SpaceOf_ShouldOnlyRecognizeSpacesWithoutCase),
            ("Section_ShouldGiveItsSpaceAndHomePage", Section_ShouldGiveItsSpaceAndHomePage),
            ("Parse_WhenSubHeadings_ShouldGroupPagesUnderThem", Parse_WhenSubHeadings_ShouldGroupPagesUnderThem),
            ("Parse_ShouldIgnoreCodeBlocksTextOutsideSectionsAndReadme", Parse_ShouldIgnoreCodeBlocksTextOutsideSectionsAndReadme),
            ("Resolve_WhenSpaceAskedOrCurrent_ShouldOpenThatHelp", Resolve_WhenSpaceAskedOrCurrent_ShouldOpenThatHelp),
            ("Parse_WhenReadmeHasSpaceSections_ShouldListFirstPageLinkOfEachItemInOrder", Parse_WhenReadmeHasSpaceSections_ShouldListFirstPageLinkOfEachItemInOrder),
            ("Resolve_WhenNoPageNorSpaceAsked_ShouldOpenHomeOfHomeSpace", Resolve_WhenNoPageNorSpaceAsked_ShouldOpenHomeOfHomeSpace),
            ("Resolve_WhenCommonOrUnlistedPage_ShouldShowItInTheAskedOrCurrentHelp", Resolve_WhenCommonOrUnlistedPage_ShouldShowItInTheAskedOrCurrentHelp),
            ("Resolve_WhenPersonHasNoSpace_ShouldOnlyOpenCommonPages", Resolve_WhenPersonHasNoSpace_ShouldOnlyOpenCommonPages),
            ("Excerpt_WhenLongText_ShouldCenterOnTheFirstMatchedWord", Excerpt_WhenLongText_ShouldCenterOnTheFirstMatchedWord),
            ("PageUrl_WhenSpaceGiven_ShouldKeepThatHelp", PageUrl_WhenSpaceGiven_ShouldKeepThatHelp),
            ("Resolve_WhenPageBelongsToPermittedSpace_ShouldShowItInItsOwnHelp", Resolve_WhenPageBelongsToPermittedSpace_ShouldShowItInItsOwnHelp),
            ("Outline_WhenLongPage_ShouldListOnlyLevelTwoHeadings", Outline_WhenLongPage_ShouldListOnlyLevelTwoHeadings),
            ("Outline_WhenFewSections_ShouldBeEmpty", Outline_WhenFewSections_ShouldBeEmpty),
            ("Resolve_WhenSpaceAskedIsNotPermitted_ShouldDenyAndKeepOwnHelp", Resolve_WhenSpaceAskedIsNotPermitted_ShouldDenyAndKeepOwnHelp),
            ("Resolve_WhenPageBelongsToAnotherSpace_ShouldDenyPolitely", Resolve_WhenPageBelongsToAnotherSpace_ShouldDenyPolitely),
            ("Parse_WhenPageListedTwice_ShouldKeepItInItsFirstSection", Parse_WhenPageListedTwice_ShouldKeepItInItsFirstSection),
            ("HelpUrl_ShouldOpenTheHelpOfTheSpace", HelpUrl_ShouldOpenTheHelpOfTheSpace),
            ("Excerpt_WhenShortText_ShouldGiveItWhole", Excerpt_WhenShortText_ShouldGiveItWhole));

        void SpaceOf_ShouldOnlyRecognizeSpacesWithoutCase()
        {
            (string? name, string? expected)[] cases =
            [
                ("labo", Spaces.Labo),
                (" INFRASTRUCTURE ", Spaces.Infrastructure),
                ("Clients", Spaces.Clients),
                ("Commun", null),
                ("admin", null),
                (null, null),
            ];
            var fautes = new List<string>();
            foreach (var (name, expected) in cases)
            {
                var obtenu = DocsSections.SpaceOf(name);
                if (!Equals(obtenu, expected))
                    fautes.Add($"({name}) : attendu {expected}, obtenu {obtenu}");
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Section_ShouldGiveItsSpaceAndHomePage()
        {
            Assert.Multiple(() =>
            {
                Assert.That(_Sections.Select(s => s.Space), Is.EqualTo(new[] { Spaces.Infrastructure, Spaces.Labo, Spaces.Clients, null }));
                Assert.That(_Sections[1].Home, Is.EqualTo("espace-labo"));
                Assert.That(_Sections[3].IsCommon, Is.True);
                Assert.That(DocsSections.HelpOf(_Sections, Spaces.Clients)?.Home, Is.EqualTo("espace-clients"));
                Assert.That(DocsSections.CommonOf(_Sections)?.Title, Is.EqualTo(DocsSections.Common));
                Assert.That(DocsSections.SectionOf(_Sections, "labo")?.Space, Is.EqualTo(Spaces.Labo));
                Assert.That(DocsSections.SectionOf(_Sections, "inconnue"), Is.Null);
            });
        }

        void Parse_WhenSubHeadings_ShouldGroupPagesUnderThem()
        {
            var entries = _Sections[0].Entries;

            Assert.Multiple(() =>
            {
                Assert.That(entries[0].Group, Is.Null);
                Assert.That(entries.Single(e => e.Slug == "installation").Group, Is.EqualTo("Mettre en place"));
                Assert.That(entries.Single(e => e.Slug == "dashboard").Group, Is.EqualTo("Utiliser"));
                Assert.That(_Sections[1].Entries.All(e => e.Group is null), Is.True, "un sous-titre ne déborde pas sur la section suivante");
            });
        }

        void Parse_ShouldIgnoreCodeBlocksTextOutsideSectionsAndReadme()
        {
            var all = _Sections.SelectMany(s => s.Entries).Select(e => e.Slug).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(Slugs("Commun"), Is.EqualTo(new[] { "navigation" }));
                Assert.That(all.Intersect(new[] { "faux", "annexe", "intro" }), Is.Empty);
                Assert.That(_Sections.Select(s => s.Title), Has.None.EqualTo("Pas une section"));
            });
        }

        void Resolve_WhenSpaceAskedOrCurrent_ShouldOpenThatHelp()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DocsSections.Resolve(_Sections, _Admin, null, "clients", Spaces.Labo), Is.EqualTo(new HelpTarget(Spaces.Clients, "espace-clients")));
                Assert.That(DocsSections.Resolve(_Sections, _Admin, null, null, Spaces.Labo), Is.EqualTo(new HelpTarget(Spaces.Labo, "espace-labo")));
                // Current area not allowed (page refused, address typed): the help of the home area.
                Assert.That(DocsSections.Resolve(_Sections, _Developer, null, null, Spaces.Infrastructure), Is.EqualTo(new HelpTarget(Spaces.Labo, "espace-labo")));
            });
        }

        void Parse_WhenReadmeHasSpaceSections_ShouldListFirstPageLinkOfEachItemInOrder()
        {
            Assert.Multiple(() =>
            {
                Assert.That(_Sections.Select(s => s.Title), Is.EqualTo(new[] { "Infrastructure", "Labo", "Clients", "Commun" }));
                Assert.That(Slugs("Infrastructure"), Is.EqualTo(new[] { "espace-infrastructure", "installation", "premiers-pas", "sante", "dashboard" }));
                Assert.That(Slugs("Clients"), Is.EqualTo(new[] { "espace-clients" }));
            });
        }

        void Resolve_WhenNoPageNorSpaceAsked_ShouldOpenHomeOfHomeSpace()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DocsSections.Resolve(_Sections, _Developer, null, null, null), Is.EqualTo(new HelpTarget(Spaces.Labo, "espace-labo")));
                Assert.That(DocsSections.Resolve(_Sections, _Admin, null, null, null), Is.EqualTo(new HelpTarget(Spaces.Infrastructure, "espace-infrastructure")));
                Assert.That(DocsSections.Resolve(_Sections, _Admin, "README", null, null).Slug, Is.EqualTo("espace-infrastructure"));
            });
        }

        void Resolve_WhenCommonOrUnlistedPage_ShouldShowItInTheAskedOrCurrentHelp()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DocsSections.Resolve(_Sections, _Admin, "navigation", null, Spaces.Labo), Is.EqualTo(new HelpTarget(Spaces.Labo, "navigation")));
                Assert.That(DocsSections.Resolve(_Sections, _Admin, "navigation", "clients", Spaces.Labo), Is.EqualTo(new HelpTarget(Spaces.Clients, "navigation")));
                Assert.That(DocsSections.Resolve(_Sections, _Developer, "annexe", null, null), Is.EqualTo(new HelpTarget(Spaces.Labo, "annexe")));
            });
        }

        void Resolve_WhenPersonHasNoSpace_ShouldOnlyOpenCommonPages()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DocsSections.Resolve(_Sections, [], null, null, null), Is.EqualTo(new HelpTarget(null, null)));
                Assert.That(DocsSections.Resolve(_Sections, [], "navigation", null, null), Is.EqualTo(new HelpTarget(null, "navigation")));
                Assert.That(DocsSections.Resolve(_Sections, [], "labo", null, null), Is.EqualTo(new HelpTarget(null, null, Spaces.Labo)));
            });
        }

        void Excerpt_WhenLongText_ShouldCenterOnTheFirstMatchedWord()
        {
            var text = string.Concat(Enumerable.Repeat("alpha beta gamma ", 30)) + "Erreur 595 : certificat refusé " + string.Concat(Enumerable.Repeat("delta ", 30));
            var excerpt = DocsSections.Excerpt(text, "CERTIFICAT", 80);

            Assert.That(excerpt, Does.Contain("certificat"));
            Assert.That(excerpt.Length, Is.LessThanOrEqualTo(80));
            Assert.That(excerpt, Does.Not.StartWith(" ").And.Not.EndWith(" "));
        }

        void PageUrl_WhenSpaceGiven_ShouldKeepThatHelp()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DocsSections.PageUrl("labo"), Is.EqualTo("/help/labo"));
                Assert.That(DocsSections.PageUrl("navigation", Spaces.Clients), Is.EqualTo("/help/navigation?espace=clients"));
            });
        }

        void Resolve_WhenPageBelongsToPermittedSpace_ShouldShowItInItsOwnHelp()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DocsSections.Resolve(_Sections, _Admin, "labo", "infrastructure", Spaces.Infrastructure), Is.EqualTo(new HelpTarget(Spaces.Labo, "labo")));
                Assert.That(DocsSections.Resolve(_Sections, _Developer, "labo", null, null), Is.EqualTo(new HelpTarget(Spaces.Labo, "labo")));
            });
        }

        void Outline_WhenLongPage_ShouldListOnlyLevelTwoHeadings()
        {
            var headings = Enumerable.Range(1, 4).Select(i => new DocsHeading($"S{i}", $"s{i}", 2))
                .Append(new DocsHeading("Sous-section", "sous", 3)).ToList();

            Assert.That(DocsSections.Outline(headings, 4).Select(h => h.Anchor), Is.EqualTo(new[] { "s1", "s2", "s3", "s4" }));
        }

        void Outline_WhenFewSections_ShouldBeEmpty()
        {
            var headings = Enumerable.Range(1, 4 - 1).Select(i => new DocsHeading($"S{i}", $"s{i}", 2)).ToList();

            Assert.That(DocsSections.Outline(headings, 4), Is.Empty);
        }

        void Resolve_WhenSpaceAskedIsNotPermitted_ShouldDenyAndKeepOwnHelp() =>
            Assert.That(DocsSections.Resolve(_Sections, _Developer, null, "infrastructure", null),
                Is.EqualTo(new HelpTarget(Spaces.Labo, null, Spaces.Infrastructure)));

        void Resolve_WhenPageBelongsToAnotherSpace_ShouldDenyPolitely() =>
            Assert.That(DocsSections.Resolve(_Sections, _Developer, "sante", null, Spaces.Labo),
                Is.EqualTo(new HelpTarget(Spaces.Labo, null, Spaces.Infrastructure)));

        void Parse_WhenPageListedTwice_ShouldKeepItInItsFirstSection() =>
            Assert.That(Slugs("Labo"), Is.EqualTo(new[] { "espace-labo", "labo" }));

        void ReservedFor_WhenAdminOrDevPage_ShouldGiveTheRolesThatDescribeItsRights()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DocsSections.ReservedFor("labo-admin"), Is.EqualTo(UserRoles.ManageLabo));
                Assert.That(DocsSections.ReservedFor("clients-admin"), Does.Contain(UserRoles.ManageClientsRegistry));
                Assert.That(DocsSections.ReservedFor("developpement"), Is.EqualTo(UserRoles.ManageSettings));
                Assert.That(DocsSections.ReservedFor("numeros"), Is.EqualTo(UserRoles.ReadAudit));
                Assert.That(DocsSections.ReservedFor("configuration"), Is.EqualTo(UserRoles.ManageSettings));
                Assert.That(DocsSections.ReservedFor("etat-wilco"), Is.EqualTo(UserRoles.ReadWilcoState));
                Assert.That(DocsSections.ReservedFor("labo"), Is.Null);
            });
        }

        void HelpUrl_ShouldOpenTheHelpOfTheSpace() =>
            Assert.That(DocsSections.HelpUrl(Spaces.Labo), Is.EqualTo("/help?espace=labo"));

        void Excerpt_WhenShortText_ShouldGiveItWhole() =>
            Assert.That(DocsSections.Excerpt("  Un  texte   court ", "texte"), Is.EqualTo("Un texte court"));
    }
}
