namespace Wilco.Api.Tests.Services;

/// <summary>Support: actions under a VM's card and console of a client, checked in the sources.</summary>
[TestFixture]
public sealed class SupportN1MarkupTests
{
    [Test]
    public void ClientDetail_WhenTheCardAsksForAGesture_ShouldUseTheOneConfirmationOfTheClientPage()
    {
        var markup = Source("Wilco.Web", "Pages", "Clients", "ClientDetail.razor");
        var power = Source("Wilco.Web", "Pages", "Clients", "ClientVmPower.cs");
        Assert.Multiple(() =>
        {
            Assert.That(markup, Does.Contain("ClientVmPower.RunAsync(_Runner, _Api, d, vm, action, MaintenanceNotice())"), "même fenêtre que les cartes des VM");
            Assert.That(markup, Does.Contain("OnPower=\"args => PowerVmAsync(args.Vm, args.Action)\""));
            Assert.That(markup, Does.Contain("AppLinks.ClientConsole(d.Client.Code, vm.VmId)"));
            Assert.That(power, Does.Contain("Client: detail.Client.Code"), "le client visé dans la fenêtre, avec son datacenter");
            Assert.That(power, Does.Contain("api.ClientPowerAsync(detail.Client.Code, vm.VmId, action)"), "route du client : armement du client, n° d'opération");
        });
    }

    private static string Source(params string[] parts) => ReadSource(Path.Combine([RepositoryRoot(), .. parts]));
}
