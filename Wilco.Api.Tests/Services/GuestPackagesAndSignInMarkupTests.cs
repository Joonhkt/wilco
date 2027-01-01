namespace Wilco.Api.Tests.Services;

/// <summary>Defects of packages, SDN network and sign-in fixed in the pages: what is checked in their sources.</summary>
[TestFixture]
public sealed class GuestPackagesAndSignInMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("GuestPackagesDialog_WhenWindowsUpdateProposedNothing_ShouldSayTheListIsReadAtLaunchNeverZeroKb", GuestPackagesDialog_WhenWindowsUpdateProposedNothing_ShouldSayTheListIsReadAtLaunchNeverZeroKb),
            ("SdnNewVnetDialog_WhenDhcpIsImpossible_ShouldSayItInOneSentenceTheRightWayRound", SdnNewVnetDialog_WhenDhcpIsImpossible_ShouldSayItInOneSentenceTheRightWayRound),
            ("LoginPage_BeforeSignIn_ShouldNotNameAClientCompany", LoginPage_BeforeSignIn_ShouldNotNameAClientCompany));

        void GuestPackagesDialog_WhenWindowsUpdateProposedNothing_ShouldSayTheListIsReadAtLaunchNeverZeroKb()
        {
            var markup = Read("Wilco.Web", "Shared", "Components", "Proxmox", "GuestPackagesDialog.razor");

            Assert.Multiple(() =>
            {
                Assert.That(markup, Does.Contain("return T(\"liste lue au lancement (Windows Update)\");"), "« 0 KB · 0 o » faux : la liste est lue au lancement");
                Assert.That(markup, Does.Contain("g.Windows && g.Updates.Count == 0 ? T(\"liste au lancement\")"), "idem dans la liste des VM");
            });
        }

        void SdnNewVnetDialog_WhenDhcpIsImpossible_ShouldSayItInOneSentenceTheRightWayRound()
        {
            var markup = Read("Wilco.Web", "Pages", "Sdn", "SdnNewVnetDialog.razor");

            Assert.Multiple(() =>
            {
                Assert.That(markup, Does.Contain("T(\"Pas de DHCP dans une zone {0} : Proxmox ne le sert que dans une zone Simple.\""));
                Assert.That(markup, Does.Not.Contain("Zones Simple seulement"));
            });
        }

        void LoginPage_BeforeSignIn_ShouldNotNameAClientCompany()
        {
            var markup = Read("Wilco.Web", "Components", "LoginPage.razor");

            Assert.Multiple(() =>
            {
                Assert.That(markup, Does.Contain("@T(\"Failles et correctifs\")"));
                Assert.That(markup, Does.Not.Contain("Metz\")"), "page neutre avant la connexion");
            });
        }
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
