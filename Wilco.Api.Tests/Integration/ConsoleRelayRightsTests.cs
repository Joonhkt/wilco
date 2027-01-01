extern alias WilcoWeb;

using System.Reflection;
using Entities.Constants;
using Entities.Models;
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

    [TestCase(Capabilities.VmConsole, false)]
    [TestCase(Capabilities.VmCommand, true)]
    public async Task ConsoleCheck_WhenOnlyOneFunctionIsLeft_ShouldKeepTheTerminalOnlyWithVmCommand(string left, bool open)
    {
        // Docker terminal: opened with "VM command" (root in the guest); "VM console" alone does not keep it open.
        var resolver = Substitute.For<IAccessResolver>();
        resolver.ResolveAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(new EffectiveAccessDto { PrincipalId = "u", Active = true, Grants = [new AccessGrant(left, ScopeType.Vm, "dc/100", null)] });
        var inventory = Substitute.For<IInventoryService>();
        inventory.FindGuestAsync("dc", 100, Arg.Any<CancellationToken>()).Returns(new GuestContext(Wilco.Api.Tests.Support.TestData.Datacenter("dc"),
            new GuestSummary { DatacenterId = "dc", DatacenterName = "DC", VmId = 100, Name = "vm100", Node = "pve1" }));

        var check = await Hubs.ConsoleRelay.CheckAsync(new AccessInputs("u", "Marie", [], []), "dc", 100, resolver, inventory,
            Substitute.For<Microsoft.Extensions.Logging.ILogger>(), CancellationToken.None, function: Capabilities.VmCommand);

        Assert.That(check?.CanOperate, Is.EqualTo(open));
    }

    [Test]
    public void DockerRelay_WhenItRechecksTheRights_ShouldUseTheFunctionOfTheSession()
    {
        // Set at the opening, passed on at each recheck: the test above covers what the recheck does with it.
        var relay = File.ReadAllText(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Api", "Hubs", "DockerRelay.cs"));
        var service = File.ReadAllText(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Api", "Services", "DockerService.Actions.cs"));

        Assert.Multiple(() =>
        {
            Assert.That(relay, Does.Contain("function: session.Function"));
            Assert.That(service, Does.Contain("Function = terminal ? Capabilities.VmCommand : Capabilities.VmConsole"));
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
