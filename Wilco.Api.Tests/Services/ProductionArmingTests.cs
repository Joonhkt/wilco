using Entities.Models;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Portail.Annuaire;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;
using Wilco.Api.Services.PublicAddress;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Armed actions outside Proxmox (application address, Entra ID connection, client directory, core key): an armed
///     production datacenter; without production, all datacenters; a test datacenter armed by default next to
///     production is no longer enough.
/// </summary>
[TestFixture]
public sealed class ProductionArmingTests
{
    private static readonly DatacenterRecord _Test = TestData.Datacenter("dc-test", DatacenterProtection.Test);
    private static readonly DatacenterRecord _Prod = TestData.Datacenter("dc-prod");

    /// <summary>Mixed installation: the test datacenter armed by default, the production one armed or not.</summary>
    private static (IDatacenterRepository Datacenters, IArmingService Arming) Mixed(bool prodArmed)
    {
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([_Test, _Prod]);
        var arming = Substitute.For<IArmingService>();
        arming.IsArmed(Arg.Any<string>(), Arg.Any<DatacenterRecord>())
            .Returns(call => call.Arg<DatacenterRecord>().Protection == DatacenterProtection.Test || prodArmed);
        return (datacenters, arming);
    }

    private static ICurrentUserAccessor Users()
    {
        var users = Substitute.For<ICurrentUserAccessor>();
        users.Current.Returns(AppUser.System);
        return users;
    }

    [Test]
    public void IsArmed_WhenProductionAndTestDatacentersVary_ShouldAskOneProductionElseEveryDatacenter()
    {
        var prod2 = TestData.Datacenter("dc-prod2");
        var test2 = TestData.Datacenter("dc-test2", DatacenterProtection.Test);

        bool Rule(DatacenterRecord[] all, params DatacenterRecord[] armed) =>
            ProductionArmingRules.IsArmed(all, d => d.Protection, armed.Contains);

        Assert.Multiple(() =>
        {
            Assert.That(Rule([_Test, _Prod], _Test), Is.False, "seul le test armé");
            Assert.That(Rule([_Test, _Prod], _Prod), Is.True, "la production armée");
            Assert.That(Rule([_Test, _Prod, prod2], _Test, _Prod), Is.True, "une production sur deux suffit");
            Assert.That(Rule([_Test, _Prod, prod2], _Prod, prod2), Is.True, "toute la production");
            Assert.That(Rule([_Test, _Prod, prod2], _Test), Is.False, "aucune production armée");
            Assert.That(Rule([_Test, test2], _Test, test2), Is.True, "sans production, tous armés");
            Assert.That(Rule([_Test, test2], _Test), Is.False, "sans production, un non armé");
            Assert.That(Rule([]), Is.False, "aucun datacenter : refusé, comme avant");
            Assert.That(ProductionArmingRules.ToArm([_Test, _Prod, test2, prod2], d => d.Protection), Is.EqualTo(new[] { _Prod, prod2 }));
            Assert.That(ProductionArmingRules.ToArm([_Test, test2], d => d.Protection), Is.EqualTo(new[] { _Test, test2 }));
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task PublicAddress_WhenOnlyTheTestDatacenterIsArmed_ShouldRefuseUntilProductionIsArmed(bool prodArmed)
    {
        var service = Substitute.For<IPublicAddressService>();
        var (datacenters, arming) = Mixed(prodArmed);
        var controller = new PublicAddressController(service, datacenters, arming, Substitute.For<IAuditService>(), Users());
        var request = new PublicAddressRequest { Url = "https://wilco.example.com" };

        if (prodArmed)
            await controller.SetAsync(request, CancellationToken.None);
        else
            Assert.That((await AssertRefused(() => controller.SetAsync(request, CancellationToken.None))).Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));

        await service.Received(prodArmed ? 1 : 0).SetAsync(Arg.Any<string?>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task ClientDirectory_WhenOnlyTheTestDatacenterIsArmed_ShouldRefuseWithoutTouchingAzure()
    {
        var annuaire = Substitute.For<IClientDirectoryProvisioner>();
        var (datacenters, arming) = Mixed(prodArmed: false);
        var controller = new PortailAnnuaireController(annuaire, datacenters, arming, Substitute.For<IAuditService>(), Users());

        await AssertRefused(() => controller.SignInAsync(CancellationToken.None));
        await AssertRefused(() => controller.RunAsync(CancellationToken.None));
        await AssertRefused(() => controller.RotateSecretAsync(CancellationToken.None));
        Assert.That(annuaire.ReceivedCalls(), Is.Empty);
    }

    [Test]
    public async Task EntraConnection_WhenOnlyTheTestDatacenterIsArmed_ShouldRefuseWithoutTouchingAzure()
    {
        var entra = Substitute.For<IEntraAppProvisioner>();
        var disconnect = Substitute.For<IEntraAppDisconnect>();
        var (datacenters, arming) = Mixed(prodArmed: false);
        var controller = new ConnexionEntraController(entra, disconnect, datacenters, arming, Substitute.For<IAuditService>(), Users());

        await AssertRefused(() => controller.SignInAsync(CancellationToken.None));
        await AssertRefused(() => controller.RunAsync(false, null, null, CancellationToken.None));
        await AssertRefused(() => controller.DisconnectAsync(false, CancellationToken.None));
        Assert.Multiple(() =>
        {
            Assert.That(entra.ReceivedCalls(), Is.Empty);
            Assert.That(disconnect.ReceivedCalls(), Is.Empty);
        });
    }

    private static async Task<ApiException> AssertRefused<T>(Func<Task<T>> action)
    {
        try
        {
            await action();
        }
        catch (ApiException e)
        {
            return e;
        }

        Assert.Fail("geste accepté avec le seul datacenter de test armé");
        throw new InvalidOperationException();
    }
}
