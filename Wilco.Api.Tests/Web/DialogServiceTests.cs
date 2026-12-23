extern alias WilcoWeb;

using ConfirmDialogRequest = WilcoWeb::Wilco.Services.ConfirmDialogRequest;
using DialogService = WilcoWeb::Wilco.Services.DialogService;
using Entities.Models;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Layout windows (confirmation, detail): they outlive the page that opened them. Page left (browser Back)
///     = confirmation cancelled, never an action confirmed from another page; a tab or a filter in the address closes nothing.
/// </summary>
[TestFixture]
public sealed class DialogServiceTests
{
    [TestCase("https://wilco/inventory?dc=labo", "https://wilco/tasks", true)]
    [TestCase("https://wilco/datacenters/labo/vms/217", "https://wilco/datacenters/labo/vms/218", true)]
    [TestCase("https://wilco/", "https://wilco/inventory", true)]
    [TestCase("https://wilco/inventory", "https://wilco/inventory?dc=labo", false)]
    [TestCase("https://wilco/datacenters/labo?tab=ceph", "https://wilco/datacenters/labo?tab=nodes#osd", false)]
    [TestCase("https://wilco/settings/", "https://wilco/Settings", false)]
    [TestCase("inventory?dc=labo", "tasks", true)]
    [TestCase("inventory?dc=labo", "inventory#haut", false)]
    public void LeavesPage_WhenTheAddressChanges_ShouldTellAPageFromATabOrAFilter(string from, string to, bool expected) =>
        Assert.That(DialogService.LeavesPage(from, to), Is.EqualTo(expected));

    [Test]
    public async Task ConfirmAsync_WhenThePageIsLeft_ShouldAnswerNoAndForgetWhatWasTyped()
    {
        var service = new DialogService();
        var first = service.ConfirmAsync("Redémarrer app-demo1", "", "Redémarrer");
        service.SetConfirmResult(true, " app-demo1 ");
        Assert.That(await first, Is.True);
        Assert.That(service.Typed, Is.EqualTo("app-demo1"));

        var open = service.ConfirmAsync("Supprimer app-demo1", "", "Supprimer");
        // What DialogContainer does when LeavesPage is true.
        service.SetConfirmResult(false);

        Assert.Multiple(async () =>
        {
            Assert.That(await open, Is.False);
            Assert.That(service.Typed, Is.Empty);
        });
    }

    [Test]
    public async Task ConfirmAsync_WhenShutdownIsChosen_ShouldKeepTheChoiceUntilTheNextAnswer()
    {
        var service = new DialogService();
        var first = service.ConfirmAsync(new ConfirmDialogRequest("Éteindre app-demo1", "", "Éteindre", ShutdownChoice: true));
        service.SetConfirmResult(true, shutdown: new ShutdownOptions(60, true));
        Assert.That(await first, Is.True);
        Assert.That(service.Shutdown, Is.EqualTo(new ShutdownOptions(60, true)));

        var cancelled = service.ConfirmAsync(new ConfirmDialogRequest("Éteindre app-demo1", "", "Éteindre", ShutdownChoice: true));
        service.SetConfirmResult(false, shutdown: new ShutdownOptions(60, true));
        Assert.That(await cancelled, Is.False);
        Assert.That(service.Shutdown, Is.Null, "un refus n'envoie jamais le choix");
    }
}
