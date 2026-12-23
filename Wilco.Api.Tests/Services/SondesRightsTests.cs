using System.Reflection;
using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Wilco.Api.Controllers;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class SondesRightsTests
{
    [Test]
    public void ReadProbes_WhenSupportSeesClients_ShouldIncludeClientRoleAndIntegrations()
    {
        var roles = UserRoles.ReadProbes.Split(',');
        Assert.Multiple(() =>
        {
            Assert.That(roles, Does.Contain(UserRoles.WilcoClients));
            Assert.That(UserRoles.ManageIntegrations.Split(','), Is.SubsetOf(roles.Concat([UserRoles.WilcoClients])));
            Assert.That(UserRoles.ManageIntegrations.Split(','), Does.Not.Contain(UserRoles.WilcoClients));
        });
    }

    [TestCase("ListAsync", true)]
    [TestCase("GetStatusAsync", true)]
    [TestCase("AddAsync", false)]
    [TestCase("UpdateAsync", false)]
    [TestCase("DeleteAsync", false)]
    [TestCase("GetAlertsAsync", false)]
    [TestCase("SetAlertsAsync", false)]
    [TestCase("WriteConfigAsync", false)]
    public void Controller_WhenAnActionIsCalled_ShouldOnlyOpenReadsToClientViewers(string action, bool readOnlyForSupport)
    {
        var method = typeof(SondesController).GetMethod(action)!;
        var roles = method.GetCustomAttribute<AuthorizeAttribute>()!.Roles;
        Assert.That(roles, Is.EqualTo(readOnlyForSupport ? UserRoles.ReadProbes : UserRoles.ManageIntegrations));
    }
}

[TestFixture]
public sealed class SondesReadRuleTests
{
    private static ClientDto Client(string code) => new() { Code = code, Name = code, DatacenterId = "dc1", Pool = "pool-" + code };

    private static IClientRegistry Registry()
    {
        var registry = Substitute.For<IClientRegistry>();
        registry.FindAsync("alpha", Arg.Any<CancellationToken>()).Returns(Client("alpha"));
        registry.FindAsync("beta", Arg.Any<CancellationToken>()).Returns(Client("beta"));
        return registry;
    }

    private static EffectiveAccessDto SeesAlphaOnly() => new()
    {
        PrincipalId = "u1",
        Grants = [new AccessGrant(Capabilities.ClientsView, ScopeType.Client, "alpha", "alpha")],
    };

    [Test]
    public async Task CanRead_WhenTheCallerSeesOneClientOnly_ShouldRefuseAnotherClientAndTheWholeList()
    {
        var registry = Registry();
        var whole = await SondesController.CanReadAsync(false, SeesAlphaOnly(), null, registry, CancellationToken.None);
        var other = await SondesController.CanReadAsync(false, SeesAlphaOnly(), "beta", registry, CancellationToken.None);
        var own = await SondesController.CanReadAsync(false, SeesAlphaOnly(), "alpha", registry, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(whole, Is.False, "toutes les sondes");
            Assert.That(other, Is.False, "client d'un autre");
            Assert.That(own, Is.True, "son client");
        });
    }

    [Test]
    public async Task CanRead_WhenTheCallerManagesIntegrations_ShouldListAll() =>
        Assert.That(await SondesController.CanReadAsync(true, null, null, Registry(), CancellationToken.None), Is.True);

    [Test]
    public void ListProbes_WhenCalledByMcp_ShouldReplayTheClientRuleOfThePage()
    {
        var tool = File.ReadAllText(Path.Combine(RepositoryRoot(), "Wilco.Api", "Mcp", "InfraMcpGestures.SanteCertificatsSondes.cs"));
        var body = tool[tool.IndexOf("ListProbesAsync(", StringComparison.Ordinal)..tool.IndexOf("\"create_probe\"", StringComparison.Ordinal)];

        Assert.That(body, Does.Contain("SondesController.CanReadAsync("));
    }
}
