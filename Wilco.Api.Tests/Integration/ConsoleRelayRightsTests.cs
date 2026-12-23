extern alias WilcoWeb;

using System.Reflection;
using Entities.Constants;
using Wilco.Api.Auth;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;
using WebRelay = WilcoWeb::Wilco.Services.ConsoleRelayEndpoint;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Console relay: the interface relay required "VM console" while the API one and the window also accept
///     a client's "VM access": Support opened the window and the stream was refused.
/// </summary>
[TestFixture]
public sealed class ConsoleRelayRightsTests
{
    [Test]
    public void ConsoleRelayEndpoint_WhenComparedToApiHub_ShouldRequireSameRoles()
    {
        var web = RolesOf(typeof(WebRelay));
        var api = RolesOf(typeof(Hubs.ConsoleRelay));
        Assert.Multiple(() =>
        {
            Assert.That(web, Is.EquivalentTo(api));
            Assert.That(api, Is.EquivalentTo(UserRoles.ConsoleRelay.Split(',')));
            Assert.That(web, Does.Contain(UserRoles.FunctionPrefix + Capabilities.ClientsAccess));
        });
    }

    [Test]
    public async Task ConsoleCheck_WhenTheSourceNoLongerFindsThePerson_ShouldReportTheAccountAsInactive()
    {
        var presence = Substitute.For<IExternalPresence>();
        presence.StillPresentAsync("ext-1", Arg.Any<CancellationToken>()).Returns(false);
        var inputs = new AccessInputs("ext-1", "Marie", [], []);
        var logger = Substitute.For<Microsoft.Extensions.Logging.ILogger>();

        var console = await Hubs.ConsoleRelay.CheckAsync(inputs, "dc", 100, Substitute.For<IAccessResolver>(), Substitute.For<IInventoryService>(), logger,
            CancellationToken.None, presence: presence);
        var shell = await Hubs.NodeShellRelay.CheckAsync(inputs, "dc", Substitute.For<IAccessResolver>(), Substitute.For<IInventoryService>(), logger,
            CancellationToken.None, presence);

        Assert.Multiple(() =>
        {
            Assert.That(console?.AccountActive, Is.False, "console, terminal, journaux Docker");
            Assert.That(shell?.AccountActive, Is.False, "shell d'un nœud");
        });
    }

    [Test]
    public async Task ShellCheck_WhenTheArmingEnded_ShouldReportItNotArmed()
    {
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetDatacenterAsync("dc", Arg.Any<CancellationToken>()).Returns(Wilco.Api.Tests.Support.TestData.Datacenter("dc"));
        var logger = Substitute.For<Microsoft.Extensions.Logging.ILogger>();

        var ended = await Hubs.NodeShellRelay.CheckAsync(null, "dc", Substitute.For<IAccessResolver>(), inventory, logger, CancellationToken.None, armed: _ => false);
        var still = await Hubs.NodeShellRelay.CheckAsync(null, "dc", Substitute.For<IAccessResolver>(), inventory, logger, CancellationToken.None, armed: _ => true);

        Assert.Multiple(() =>
        {
            Assert.That(ended?.Armed, Is.False);
            Assert.That(Hubs.ConsoleSessionRules.CloseReason(TimeSpan.Zero, TimeSpan.FromHours(1), ended), Does.Contain("armement terminé"));
            Assert.That(still?.Armed, Is.True);
        });
    }

    private static string[] RolesOf(Type relay) =>
        ((string)relay.GetField("Roles", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)!.GetRawConstantValue()!).Split(',');
}
