extern alias WilcoWeb;

using Entities.Constants;
using Entities.Localization;
using Entities.Services;
using Microsoft.AspNetCore.Hosting;
using DocsService = WilcoWeb::Wilco.Services.DocsService;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Tiled table of contents of the help: label and description of each page (docs/README.md), "Where to start" steps of a help
///     home page, search, and icons; then the repository's documentation as the table of contents reads it.
/// </summary>
[TestFixture]
public sealed class DocsSummaryTests
{
    private const string Readme = """
        ## Infrastructure

        - [L'espace Infrastructure](espace-infrastructure.md) — à qui il sert.

        ### Mettre en place

        - [Installation](installation.md) — conteneurs, **configuration**, `docker compose`.
        - [Intégrations](integrations.md) — messagerie (SMTP) ; connecteurs Semaphore et
          Uptime Kuma de l'espace Clients.
        - [Sans description](premiers-pas.md)

        Un paragraphe qui ne continue rien.
        - ![Capture](images/sante.png) [Santé](sante.md "Vue") — vérifications et seuils.
        """;

    private const string Home = """
        # L'espace Labo

        ## À qui il sert

        1. [Hors section](labo.md)

        ## Par où commencer

        Les étapes :

        1. Ouvrez **Mes environnements** (barre latérale) : votre quota ([détail](labo.md#mes-environnements)).
        2. **nouvel environnement** : choisissez un modèle,
           un nom et une durée ([détail](labo.md#creer-un-environnement)).
        3. Une étape sans lien vers une page de l'aide ([site](https://example.org)).
        4. [Premiers pas](premiers-pas.md) sans gras.

        Ensuite :

        - **Pas une étape** : [Outils](outils.md).

        ```
        1. **Dans un bloc de code** [x](x.md)
        ```

        ## Bon à savoir

        1. **Après la section** [Labo](labo.md).
        """;

    private string _Docs = "";

    [OneTimeSetUp]
    public void FindDocs()
    {
        for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "docs", "README.md")) && File.Exists(Path.Combine(dir.FullName, "Wilco.slnx")))
            {
                _Docs = Path.Combine(dir.FullName, "docs");
                return;
            }
        }

        Assert.Fail("docs/README.md introuvable au-dessus du dossier des tests.");
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Sections_WithAppMarkers_ShouldReplaceThemWithTheAppName", Sections_WithAppMarkers_ShouldReplaceThemWithTheAppName),
            ("Repository_EveryHelpHome_ShouldHaveStartSteps", Repository_EveryHelpHome_ShouldHaveStartSteps),
            ("StartParse_WhenOrderedListUnderHeading_ShouldListStepsWithLinks", StartParse_WhenOrderedListUnderHeading_ShouldListStepsWithLinks),
            ("Repository_EveryPageOfTheSummary_ShouldHaveItsOwnIconLabelAndDescription", Repository_EveryPageOfTheSummary_ShouldHaveItsOwnIconLabelAndDescription),
            ("Parse_WhenEntryHasDash_ShouldKeepLinkTextAsLabelAndPlainDescription", Parse_WhenEntryHasDash_ShouldKeepLinkTextAsLabelAndPlainDescription),
            ("HelpIcons_WhenAnchorKnown_ShouldPreferIt", HelpIcons_WhenAnchorKnown_ShouldPreferIt),
            ("StartParse_WhenNoStartSection_ShouldBeEmpty", StartParse_WhenNoStartSection_ShouldBeEmpty),
            ("Parse_WhenDescriptionWraps_ShouldJoinIndentedLines", Parse_WhenDescriptionWraps_ShouldJoinIndentedLines),
            ("Parse_WhenGroupsAndDescriptions_ShouldKeepGroups", Parse_WhenGroupsAndDescriptions_ShouldKeepGroups),
            ("""Plain_WhenMarkdown_ShouldKeepTextOnly ("Voir **la fiche** [VM](fiche-vm.md) et `qm` *ici*.", "Voir la fiche VM et qm ici.")""", () => Plain_WhenMarkdown_ShouldKeepTextOnly("Voir **la fiche** [VM](fiche-vm.md) et `qm` *ici*.", "Voir la fiche VM et qm ici.")),
            ("""Plain_WhenMarkdown_ShouldKeepTextOnly ("![Capture](images/x.png)  Texte\t sur  deux", "Texte sur deux")""", () => Plain_WhenMarkdown_ShouldKeepTextOnly("![Capture](images/x.png)  Texte\t sur  deux", "Texte sur deux")),
            ("""Plain_WhenMarkdown_ShouldKeepTextOnly (null, "")""", () => Plain_WhenMarkdown_ShouldKeepTextOnly(null, "")),
            ("StartParse_WhenHeadingWithoutAccentsOrCase_ShouldStillBeFound", StartParse_WhenHeadingWithoutAccentsOrCase_ShouldStillBeFound),
            ("StartParse_WhenHeadingHasAnAnchor_ShouldStillBeFound", StartParse_WhenHeadingHasAnAnchor_ShouldStillBeFound),
            ("""Matches_WhenQuery_ShouldFindEveryWordWithoutCaseOrAccents ("", true)""", () => Matches_WhenQuery_ShouldFindEveryWordWithoutCaseOrAccents("", true)),
            ("""Matches_WhenQuery_ShouldFindEveryWordWithoutCaseOrAccents ("sante", true)""", () => Matches_WhenQuery_ShouldFindEveryWordWithoutCaseOrAccents("sante", true)),
            ("""Matches_WhenQuery_ShouldFindEveryWordWithoutCaseOrAccents ("SANTÉ seuils", true)""", () => Matches_WhenQuery_ShouldFindEveryWordWithoutCaseOrAccents("SANTÉ seuils", true)),
            ("""Matches_WhenQuery_ShouldFindEveryWordWithoutCaseOrAccents ("ceph", false)""", () => Matches_WhenQuery_ShouldFindEveryWordWithoutCaseOrAccents("ceph", false)),
            ("""Matches_WhenQuery_ShouldFindEveryWordWithoutCaseOrAccents ("santé ceph", false)""", () => Matches_WhenQuery_ShouldFindEveryWordWithoutCaseOrAccents("santé ceph", false)),
            ("""Matches_WhenQuery_ShouldFindEveryWordWithoutCaseOrAccents ("euils", false)""", () => Matches_WhenQuery_ShouldFindEveryWordWithoutCaseOrAccents("euils", false)),
            ("Rank_WhenTheTitleMatches_ShouldComeBeforeADescriptionOnlyMatch", Rank_WhenTheTitleMatches_ShouldComeBeforeADescriptionOnlyMatch));

        void Sections_WithAppMarkers_ShouldReplaceThemWithTheAppName()
        {
            var root = Path.Combine(Path.GetTempPath(), "docs-sections-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "app"));
            Directory.CreateDirectory(Path.Combine(root, "docs"));
            try
            {
                File.WriteAllText(Path.Combine(root, "docs", "README.md"), "## Labo\n\n- [{app} par Claude (MCP)](labo-mcp.md) — Claude Code lit l'infrastructure.\n");
                var environment = Substitute.For<IWebHostEnvironment>();
                environment.ContentRootPath.Returns(Path.Combine(root, "app"));
                environment.EnvironmentName.Returns("Development");

                var entries = new DocsService(environment).Sections().SelectMany(s => s.Entries).ToList();

                Assert.That(entries.Select(e => e.Label), Is.EqualTo(new[] { $"{AppIdentity.Name} par Claude (MCP)" }));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        void Repository_EveryHelpHome_ShouldHaveStartSteps()
        {
            var sections = DocsSections.Parse(ReadSource(Path.Combine(_Docs, "README.md")));

            Assert.Multiple(() =>
            {
                foreach (var space in new[] { Spaces.Infrastructure, Spaces.Labo, Spaces.Clients })
                {
                    var home = DocsSections.HelpOf(sections, space)!.Home!;
                    var steps = DocsStart.Parse(ReadSource(Path.Combine(_Docs, home + ".md")));
                    Assert.That(steps, Is.Not.Empty, $"docs/{home}.md : « ## Par où commencer » sans liste numérotée de liens");
                    Assert.That(steps.Select(s => HelpIcons.Of(s.Slug, s.Anchor)), Has.None.EqualTo(HelpIcons.Default), $"docs/{home}.md : étape sans icône");
                }
            });
        }

        void StartParse_WhenOrderedListUnderHeading_ShouldListStepsWithLinks()
        {
            var steps = DocsStart.Parse(Home);

            Assert.Multiple(() =>
            {
                Assert.That(steps.Select(s => s.Number), Is.EqualTo(new[] { 1, 2, 3 }), "l'étape sans page de l'aide est écartée, la numérotation suit");
                Assert.That(steps.Select(s => s.Label), Is.EqualTo(new[] { "Mes environnements", "Nouvel environnement", "Premiers pas" }));
                Assert.That(steps.Select(s => s.Slug), Is.EqualTo(new[] { "labo", "labo", "premiers-pas" }));
                Assert.That(steps.Select(s => s.Anchor), Is.EqualTo(new[] { "mes-environnements", "creer-un-environnement", null }));
                Assert.That(steps[1].Hint, Is.EqualTo("nouvel environnement : choisissez un modèle, un nom et une durée (détail)."));
            });
        }

        void Repository_EveryPageOfTheSummary_ShouldHaveItsOwnIconLabelAndDescription()
        {
            var entries = DocsSections.Parse(ReadSource(Path.Combine(_Docs, "README.md"))).Where(s => s.Space is not null || s.IsCommon)
                .SelectMany(s => s.Entries).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(entries.Select(e => e.Slug).Except(HelpIcons.Pages), Is.Empty, "page du sommaire sans icône : l'ajouter à HelpIcons");
                Assert.That(entries.Where(e => string.IsNullOrEmpty(e.Label)).Select(e => e.Slug), Is.Empty, "page sans libellé");
                Assert.That(entries.Where(e => string.IsNullOrEmpty(e.Description)).Select(e => e.Slug), Is.Empty,
                    "page sans description « — … » dans docs/README.md (survol de sa tuile)");
            });
        }

        void Parse_WhenEntryHasDash_ShouldKeepLinkTextAsLabelAndPlainDescription()
        {
            var entries = DocsSections.Parse(Readme)[0].Entries;

            Assert.Multiple(() =>
            {
                Assert.That(entries.Select(e => e.Label), Is.EqualTo(new[] { "L'espace Infrastructure", "Installation", "Intégrations", "Sans description", "Santé" }));
                Assert.That(entries[1].Description, Is.EqualTo("conteneurs, configuration, docker compose."));
                Assert.That(entries[3].Description, Is.Null);
                Assert.That(entries[4].Description, Is.EqualTo("vérifications et seuils."), "une image devant le lien n'est pas le libellé");
            });
        }

        void HelpIcons_WhenAnchorKnown_ShouldPreferIt() =>
            Assert.Multiple(() =>
            {
                Assert.That(HelpIcons.Of("labo", "snapshots-perso"), Is.EqualTo("bi-camera-fill"));
                Assert.That(HelpIcons.Of("labo", "inconnue"), Is.EqualTo(HelpIcons.Of("labo")));
                Assert.That(HelpIcons.Of("page-inconnue"), Is.EqualTo(HelpIcons.Default));
                Assert.That(HelpIcons.Of("espace-labo"), Is.EqualTo(HelpIcons.SpaceIcon(Spaces.Labo)));
            });

        void StartParse_WhenNoStartSection_ShouldBeEmpty() =>
            Assert.Multiple(() =>
            {
                Assert.That(DocsStart.Parse("# Page\n\n## Autre\n\n1. **Étape** [Labo](labo.md)"), Is.Empty);
                Assert.That(DocsStart.Parse(null), Is.Empty);
            });

        void Parse_WhenDescriptionWraps_ShouldJoinIndentedLines() =>
            Assert.That(DocsSections.Parse(Readme)[0].Entries[2].Description,
                Is.EqualTo("messagerie (SMTP) ; connecteurs Semaphore et Uptime Kuma de l'espace Clients."));

        void Parse_WhenGroupsAndDescriptions_ShouldKeepGroups() =>
            Assert.That(DocsSections.Parse(Readme)[0].Entries.Select(e => e.Group), Is.EqualTo(new[] { null, "Mettre en place", "Mettre en place", "Mettre en place", "Mettre en place" }));

        void Plain_WhenMarkdown_ShouldKeepTextOnly(string? markdown, string expected) =>
            Assert.That(DocsSections.Plain(markdown), Is.EqualTo(expected));

        void StartParse_WhenHeadingWithoutAccentsOrCase_ShouldStillBeFound() =>
            Assert.That(DocsStart.Parse("## PAR OU COMMENCER\n\n1. **Lire** [Labo](labo.md)").Select(s => s.Label), Is.EqualTo(new[] { "Lire" }));

        // The English pages keep the anchors of the French ones: "## Getting started {#par-ou-commencer}".
        void StartParse_WhenHeadingHasAnAnchor_ShouldStillBeFound() =>
            Assert.That(DocsStart.Parse("## Par où commencer {#par-ou-commencer}\n\n1. **Lire** [Labo](labo.md)").Select(s => s.Label), Is.EqualTo(new[] { "Lire" }));

        void Matches_WhenQuery_ShouldFindEveryWordWithoutCaseOrAccents(string query, bool expected) =>
            Assert.That(DocsSections.Matches(query, "Santé", null, "Vérifications et seuils"), Is.EqualTo(expected));

        void Rank_WhenTheTitleMatches_ShouldComeBeforeADescriptionOnlyMatch()
        {
            var mcp = DocsSections.Rank("sante", "wilco par Claude (MCP)", "wilco par Claude (MCP)");
            var health = DocsSections.Rank("sante", "Santé", "Santé");
            var inside = DocsSections.Rank("sante", "Alertes de santé", "Alertes de santé");

            Assert.Multiple(() =>
            {
                Assert.That(health, Is.EqualTo(0), "titre qui commence par la saisie, accents ignorés");
                Assert.That(inside, Is.EqualTo(1), "titre qui contient la saisie");
                Assert.That(mcp, Is.EqualTo(2), "saisie seulement dans la description");
                Assert.That(DocsSections.Rank("", "x", "x"), Is.EqualTo(0));
            });
        }
    }
}
