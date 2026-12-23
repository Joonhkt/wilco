using Entities.Models;
using Entities.Services;
using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Trash: the 5 pages of the objects that
///     go through the trash carry the same icon (<c>TrashLink</c>) to /trash?type=…, and a new trash type must have its own.
/// </summary>
[TestFixture]
public sealed class TrashLinkMarkupTests
{
    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine([DemoCompose.Root, .. parts]));

    private static readonly (string Page, string Kind, string Constant)[] _Pages =
    [
        ("Wilco.Web/Pages/Reports/WallsPage.razor", TrashKinds.Wall, "TrashKinds.Wall"),
        ("Wilco.Web/Pages/Tools/FirewallProfilesPage.razor", TrashKinds.FirewallProfile, "TrashKinds.FirewallProfile"),
        ("Wilco.Web/Pages/Tools/ActionPlannerPage.razor", TrashKinds.ActionSchedule, "TrashKinds.ActionSchedule"),
        ("Wilco.Web/Pages/Settings/SettingsPage.razor", TrashKinds.Theme, "TrashKinds.Theme"),
        ("Wilco.Web/Pages/Clients/ProbesPanel.razor", TrashKinds.Probe, "TrashKinds.Probe")
    ];

    [Test]
    public void Pages_WhenTheirObjectsGoThroughTheBin_ShouldCarryTheTrashLink()
    {
        Assert.Multiple(() =>
        {
            foreach (var (page, _, constant) in _Pages)
                Assert.That(Read(page.Split('/')), Does.Contain($"<TrashLink Kind=\"@{constant}\""), $"{page} : l'icône de la corbeille de son type");
            Assert.That(_Pages.Select(p => p.Kind).Order(), Is.EqualTo(TrashKinds.All.Order()), "chaque type de la corbeille a sa page ici : en ajouter une");
        });
    }

    [Test]
    public void TrashLink_ShouldBeOneIconButtonToTheFilteredBinWithTheRightsOfTheKind()
    {
        var link = Read("Wilco.Web", "Shared", "Components", "TrashLink.razor");
        Assert.Multiple(() =>
        {
            Assert.That(link, Does.Contain("btn-icon").And.Contain("CommandIcons.Trash").And.Contain("AppLinks.Trash(Kind)"), "icône seule (zone de clic de 40 px), icône et adresse communes");
            Assert.That(link, Does.Contain("title=\"@Tip\"").And.Contain("aria-label=\"@Label\"").And.Contain("restaurables"), "bulle et libellé accessible");
            Assert.That(link, Does.Contain("TrashRules.RolesOf(Kind)"), "cachée sans le droit de supprimer ce type");
            Assert.That(AppLinks.Trash(TrashKinds.Wall), Is.EqualTo("/trash?type=wall"));
            Assert.That(CommandIcons.Trash, Is.EqualTo("bi-trash3"));
        });
    }

    [Test]
    public void TrashPage_WhenOpenedWithAType_ShouldFilterOnIt()
    {
        var page = Read("Wilco.Web", "Pages", "Corbeille", "TrashPage.razor");
        Assert.That(page, Does.Contain("SupplyParameterFromQuery(Name = \"type\")").And.Contain("TrashKinds.All.Contains(Type)"));
    }

    [Test]
    public void Administration_ShouldListTheBin()
    {
        Assert.That(Read("Entities", "Services", "AdministrationMenu.cs"), Does.Contain("\"/trash\"").And.Contain("UserRoles.OpenTrash"));
    }
}
