using Entities.Models;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Portail.Annuaire;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Portail;

/// <summary>Controller of the client directory: a refused secret renewal is audited as a failure.</summary>
[TestFixture]
public sealed class PortailAnnuaireControllerTests
{
    [Test]
    public async Task RotateSecret_WhenTheProvisionerFails_ShouldAuditAFailureAndRethrow()
    {
        var annuaire = Substitute.For<IClientDirectoryProvisioner>();
        annuaire.RotateSecretAsync(Arg.Any<CancellationToken>()).Returns<Task<ClientDirectoryStateDto>>(_ => throw ApiException.InvalidState("Insufficient privileges"));
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([new DatacenterRecord { Id = "dc1", Name = "Paris", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" }]);
        var arming = Substitute.For<IArmingService>();
        arming.IsArmed(Arg.Any<string>(), Arg.Any<DatacenterRecord>()).Returns(true);
        var audit = Substitute.For<IAuditService>();
        var users = Substitute.For<ICurrentUserAccessor>();
        users.Current.Returns(AppUser.System);
        var controleur = new PortailAnnuaireController(annuaire, datacenters, arming, audit, users);

        await Assert.ThatAsync(() => controleur.RotateSecretAsync(CancellationToken.None), Throws.TypeOf<ApiException>());

        await audit.Received(1).LogAsync(Arg.Any<AppUser>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Is<AuditContext?>(c => c != null && !c.Success && c.Details == "Insufficient privileges"));
    }
}
