using Entities.Constants;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Management help: the dashboards, filed in the infrastructure help, stay open to them without that area.</summary>
[TestFixture]
public sealed class DocsSectionsPilotageTests
{
    private const string Readme = """
        ## Infrastructure

        - [L'espace Infrastructure](espace-infrastructure.md)
        - [Dashboard](dashboard.md)
        - [Pilotage](pilotage.md)
        - [Santé](sante.md)

        ## Labo

        - [L'espace Labo](espace-labo.md)

        ## Commun

        - [Navigation](navigation.md)
        """;

    private static readonly IReadOnlyList<DocsSection> _Sections = DocsSections.Parse(Readme);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Resolve_WhenAdminOpensPilotageFromTheLaboHelp_ShouldStayInTheLaboHelp", Resolve_WhenAdminOpensPilotageFromTheLaboHelp_ShouldStayInTheLaboHelp),
            ("Resolve_WhenDirectionOnlyOpensPilotageOrDashboard_ShouldShowThem", Resolve_WhenDirectionOnlyOpensPilotageOrDashboard_ShouldShowThem),
            ("Resolve_WhenDirectionOnlyOpensAnotherInfrastructurePage_ShouldStillRefuseIt", Resolve_WhenDirectionOnlyOpensAnotherInfrastructurePage_ShouldStillRefuseIt),
            ("Resolve_WhenLaboAndDirection_ShouldShowThePilotagePageInTheLaboHelp", Resolve_WhenLaboAndDirection_ShouldShowThePilotagePageInTheLaboHelp),
            ("Resolve_WithoutExtraPages_ShouldKeepTheRefusal", Resolve_WithoutExtraPages_ShouldKeepTheRefusal),
            ("Resolve_WhenDirectionOnlyOpensTheHelp_ShouldLandOnThePilotagePage", Resolve_WhenDirectionOnlyOpensTheHelp_ShouldLandOnThePilotagePage));

        void Resolve_WhenAdminOpensPilotageFromTheLaboHelp_ShouldStayInTheLaboHelp()
        {
            IReadOnlyList<string> admin = [Spaces.Infrastructure, Spaces.Labo];
            Assert.Multiple(() =>
            {
                Assert.That(DocsSections.Resolve(_Sections, admin, "pilotage", "labo", Spaces.Labo, DocsSections.PilotagePages),
                    Is.EqualTo(new HelpTarget(Spaces.Labo, "pilotage")));
                Assert.That(DocsSections.Resolve(_Sections, admin, "dashboard", "labo", Spaces.Labo, DocsSections.PilotagePages),
                    Is.EqualTo(new HelpTarget(Spaces.Labo, "dashboard")));
                // Without a requested help, the page stays in its own.
                Assert.That(DocsSections.Resolve(_Sections, admin, "dashboard", null, Spaces.Labo, DocsSections.PilotagePages),
                    Is.EqualTo(new HelpTarget(Spaces.Infrastructure, "dashboard")));
            });
        }

        void Resolve_WhenDirectionOnlyOpensPilotageOrDashboard_ShouldShowThem()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DocsSections.Resolve(_Sections, [], "pilotage", null, null, DocsSections.PilotagePages), Is.EqualTo(new HelpTarget(null, "pilotage")));
                Assert.That(DocsSections.Resolve(_Sections, [], "dashboard", null, null, DocsSections.PilotagePages), Is.EqualTo(new HelpTarget(null, "dashboard")));
            });
        }

        void Resolve_WhenDirectionOnlyOpensAnotherInfrastructurePage_ShouldStillRefuseIt() =>
            Assert.That(DocsSections.Resolve(_Sections, [], "sante", null, null, DocsSections.PilotagePages),
                Is.EqualTo(new HelpTarget(null, null, Spaces.Infrastructure)));

        void Resolve_WhenLaboAndDirection_ShouldShowThePilotagePageInTheLaboHelp() =>
            Assert.That(DocsSections.Resolve(_Sections, [Spaces.Labo], "pilotage", null, Spaces.Labo, DocsSections.PilotagePages),
                Is.EqualTo(new HelpTarget(Spaces.Labo, "pilotage")));

        void Resolve_WithoutExtraPages_ShouldKeepTheRefusal() =>
            Assert.That(DocsSections.Resolve(_Sections, [Spaces.Labo], "pilotage", null, Spaces.Labo),
                Is.EqualTo(new HelpTarget(Spaces.Labo, null, Spaces.Infrastructure)));

        void Resolve_WhenDirectionOnlyOpensTheHelp_ShouldLandOnThePilotagePage() =>
            Assert.That(DocsSections.Resolve(_Sections, [], null, null, null, DocsSections.PilotagePages), Is.EqualTo(new HelpTarget(null, "pilotage")));
    }
}
