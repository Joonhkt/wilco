using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class NavigationTrailTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ClientCode_WhenReadFromALink_ShouldNameTheClientSheetOnly", ClientCode_WhenReadFromALink_ShouldNameTheClientSheetOnly),
            ("Previous_WhenComingBackToAVmOpenedFromAClient_ShouldStillBeTheClient", Previous_WhenComingBackToAVmOpenedFromAClient_ShouldStillBeTheClient),
            ("Back_WhenGoingBack_ShouldForgetTheLeftPageSoTheNextBackGoesFurther", Back_WhenGoingBack_ShouldForgetTheLeftPageSoTheNextBackGoesFurther),
            ("Previous_WhenOpeningAVmFromTheInventory_ShouldBeTheInventoryWithItsFilters", Previous_WhenOpeningAVmFromTheInventory_ShouldBeTheInventoryWithItsFilters),
            ("Previous_WhenGoingBackToThePreviousPage_ShouldNotStackIt", Previous_WhenGoingBackToThePreviousPage_ShouldNotStackIt),
            ("Previous_WhenThePageWasOpenedDirectly_ShouldBeUnknown", Previous_WhenThePageWasOpenedDirectly_ShouldBeUnknown),
            ("""IsInventory_WhenUrlIsGiven_ShouldRecogniseTheInventory ("/inventory?dc=paris", true)""", () => IsInventory_WhenUrlIsGiven_ShouldRecogniseTheInventory("/inventory?dc=paris", true)),
            ("""IsInventory_WhenUrlIsGiven_ShouldRecogniseTheInventory ("inventory", true)""", () => IsInventory_WhenUrlIsGiven_ShouldRecogniseTheInventory("inventory", true)),
            ("""IsInventory_WhenUrlIsGiven_ShouldRecogniseTheInventory ("/vms/archive", false)""", () => IsInventory_WhenUrlIsGiven_ShouldRecogniseTheInventory("/vms/archive", false)),
            ("""IsInventory_WhenUrlIsGiven_ShouldRecogniseTheInventory ("/datacenters/paris/vms/101", false)""", () => IsInventory_WhenUrlIsGiven_ShouldRecogniseTheInventory("/datacenters/paris/vms/101", false)));

        void ClientCode_WhenReadFromALink_ShouldNameTheClientSheetOnly()
        {
            (string? url, string? expected)[] table =
            [
                ("/clients/DELTA", "DELTA"),
                ("clients/DELTA?tab=vms", "DELTA"),
                ("/clients/ACME%20LYON/historique", "ACME LYON"),
                ("/clients/registry", null),
                ("/clients/catalog", null),
                ("/clients/new", null),
                ("/clients", null),
                ("/inventory?q=delta", null),
                (null, null),
            ];
            var fautes = new List<string>();
            foreach (var (url, expected) in table)
                try { ClientCode_WhenReadFromALink_ShouldNameTheClientSheetOnlyCas(url, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({url}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Previous_WhenComingBackToAVmOpenedFromAClient_ShouldStillBeTheClient()
        {
            // Breadcrumb: client → VM → click on the node in the trail → browser back; the VM kept its
            // "← client" the first time and lost it on return.
            var trail = new NavigationTrail();
            trail.Visit("/clients/delta");
            trail.Visit("/datacenters/metz/vms/5030");
            trail.Visit("/datacenters/metz/vms/5030?tab=console");
            trail.Visit("/datacenters/metz/nodes/metz-pve-01");

            trail.Visit("/datacenters/metz/vms/5030?tab=console");

            Assert.Multiple(() =>
            {
                Assert.That(trail.Previous, Is.EqualTo("/clients/delta"));
                Assert.That(NavigationTrail.ClientCode(trail.Previous), Is.EqualTo("delta"));
            });
        }

        void Back_WhenGoingBack_ShouldForgetTheLeftPageSoTheNextBackGoesFurther()
        {
            var trail = new NavigationTrail();
            trail.Visit("/");
            trail.Visit("/inventory");
            trail.Visit("/datacenters/paris/vms/101");

            trail.Back();
            trail.Visit("/inventory");

            Assert.That(trail.Previous, Is.EqualTo("/"));
        }

        void Previous_WhenOpeningAVmFromTheInventory_ShouldBeTheInventoryWithItsFilters()
        {
            var trail = new NavigationTrail();
            trail.Visit("inventory?dc=paris");
            trail.Visit("inventory?dc=paris&node=pve-01");
            trail.Visit("datacenters/paris/vms/101");
            trail.Visit("datacenters/paris/vms/101?tab=disks");

            Assert.That(trail.Previous, Is.EqualTo("/inventory?dc=paris&node=pve-01"), "un filtre ou un onglet ne fait pas une nouvelle page");
        }

        void Previous_WhenGoingBackToThePreviousPage_ShouldNotStackIt()
        {
            var trail = new NavigationTrail();
            trail.Visit("/");
            trail.Visit("/clients/delta");
            trail.Visit("/datacenters/metz/vms/5030");

            trail.Visit("/clients/delta?tab=vms");

            Assert.That(trail.Previous, Is.EqualTo("/"), "le client repris garde la page d'avant la sienne, pas la VM quittée");
        }

        void Previous_WhenThePageWasOpenedDirectly_ShouldBeUnknown()
        {
            var trail = new NavigationTrail();
            trail.Visit("/datacenters/paris/vms/101");

            Assert.That(trail.Previous, Is.Null);
        }

        void IsInventory_WhenUrlIsGiven_ShouldRecogniseTheInventory(string url, bool expected) =>
            Assert.That(NavigationTrail.IsInventory(url), Is.EqualTo(expected));
    }

    private static void ClientCode_WhenReadFromALink_ShouldNameTheClientSheetOnlyCas(string? url, string? expected) =>
        Assert.That(NavigationTrail.ClientCode(url), Is.EqualTo(expected));
}
