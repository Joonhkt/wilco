using System.Reflection;
using System.Text.Json.Nodes;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Api.Tunnel;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Tests.Tunnel;

/// <summary>
///     "Change the core key": challenge then rotation signed by an admin passkey; refusals audited, key unchanged; reserved to
///     ManageSettings, on the API side as in the page.
/// </summary>
[TestFixture]
public sealed class CleCoeurRotationTests
{
    private const string Admin = "oid-admin";

    [Test]
    public void AllRules() =>
        Scenarios.Run(
            ("RenewCoreKeyAsync_WhenSignedByAdminPasskey_ShouldRotateAndAuditSuccess", RenewCoreKeyAsync_WhenSignedByAdminPasskey_ShouldRotateAndAuditSuccess),
            ("RenewCoreKeyAsync_WhenChallengeUnknown_ShouldRefuseAuditAndKeepKey", RenewCoreKeyAsync_WhenChallengeUnknown_ShouldRefuseAuditAndKeepKey),
            ("RenewCoreKeyChallengeAsync_WhenNoAdminPasskey_ShouldRefuseAndAuditFailure", RenewCoreKeyChallengeAsync_WhenNoAdminPasskey_ShouldRefuseAndAuditFailure),
            ("RenewCoreKeyAsync_WhenUnsignedAndNotArmed_ShouldRefuseAuditAndKeepKey", RenewCoreKeyAsync_WhenUnsignedAndNotArmed_ShouldRefuseAuditAndKeepKey),
            ("RenewCoreKeyAsync_WhenUnsignedAndArmed_ShouldRotateUnderItsCode", RenewCoreKeyAsync_WhenUnsignedAndArmed_ShouldRotateUnderItsCode),
            ("RenewCoreKeyAsync_WhenOnlyATestDatacenterIsArmed_ShouldRefuse", RenewCoreKeyAsync_WhenOnlyATestDatacenterIsArmed_ShouldRefuse),
            ("CoreKeyEndpoints_ShouldRequireManageSettings", CoreKeyEndpoints_ShouldRequireManageSettings),
            ("EtatWilcoPage_WhenCorePieceShown_ShouldOfferKeyRotationToManageSettingsOnly", EtatWilcoPage_WhenCorePieceShown_ShouldOfferKeyRotationToManageSettingsOnly));

    private static void RenewCoreKeyAsync_WhenSignedByAdminPasskey_ShouldRotateAndAuditSuccess()
    {
        using var banc = new Banc(passkeyAdmin: true);
        var avant = banc.Cles.Kid;

        var defi = Donnees(banc.Controleur.RenewCoreKeyChallengeAsync(CancellationToken.None).GetAwaiter().GetResult());
        var fait = Donnees(banc.Controleur.RenewCoreKeyAsync(new PasskeyResponseRequest { ChallengeId = defi.ChallengeId, Response = Reponse(defi.Options) },
            CancellationToken.None).GetAwaiter().GetResult());

        Assert.Multiple(() =>
        {
            Assert.That(fait.Precedente, Is.EqualTo(avant));
            Assert.That(fait.Kid, Is.EqualTo(banc.Cles.Kid).And.Not.EqualTo(avant));
            Assert.That(banc.Cles.Depuis, Is.Not.Null, "la clé née d'une rotation a une date");
            banc.Audit.Received(1).LogAsync(Arg.Any<AppUser>(), AuditActions.Update, AuditEntityTypes.Security, "cle-coeur",
                Arg.Is<AuditContext>(c => c.Success));
        });
    }

    private static void RenewCoreKeyAsync_WhenChallengeUnknown_ShouldRefuseAuditAndKeepKey()
    {
        using var banc = new Banc(passkeyAdmin: true);
        var avant = banc.Cles.Kid;

        var erreur = Assert.ThrowsAsync<ApiException>(() =>
            banc.Controleur.RenewCoreKeyAsync(new PasskeyResponseRequest { ChallengeId = "expire", Response = "{}" }, CancellationToken.None)).GetAwaiter().GetResult();

        Assert.Multiple(() =>
        {
            Assert.That(erreur!.Message, Is.EqualTo(Messages.Error_CleCoeur_PasskeyRefused));
            Assert.That(banc.Cles.Kid, Is.EqualTo(avant));
            banc.Audit.Received(1).LogAsync(Arg.Any<AppUser>(), AuditActions.Update, AuditEntityTypes.Security, "cle-coeur",
                Arg.Is<AuditContext>(c => !c.Success));
        });
    }

    private static void RenewCoreKeyChallengeAsync_WhenNoAdminPasskey_ShouldRefuseAndAuditFailure()
    {
        using var banc = new Banc(passkeyAdmin: false);

        var erreur = Assert.ThrowsAsync<ApiException>(() => banc.Controleur.RenewCoreKeyChallengeAsync(CancellationToken.None)).GetAwaiter().GetResult();

        Assert.Multiple(() =>
        {
            Assert.That(erreur!.Message, Is.EqualTo(Messages.Error_CleCoeur_PasskeyRequired));
            banc.Audit.Received(1).LogAsync(Arg.Any<AppUser>(), AuditActions.Update, AuditEntityTypes.Security, "cle-coeur",
                Arg.Is<AuditContext>(c => !c.Success));
        });
    }

    // Passkey setting off (default, production): never with one click, arming is required.
    private static void RenewCoreKeyAsync_WhenUnsignedAndNotArmed_ShouldRefuseAuditAndKeepKey()
    {
        using var banc = new Banc(passkeyAdmin: false, passkeyRequise: false, arme: false);
        var avant = banc.Cles.Kid;

        var erreur = Assert.ThrowsAsync<ApiException>(() => banc.Controleur.RenewCoreKeyAsync(null, CancellationToken.None)).GetAwaiter().GetResult();

        Assert.Multiple(() =>
        {
            Assert.That(erreur!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(banc.Cles.Kid, Is.EqualTo(avant));
            banc.Audit.Received(1).LogAsync(Arg.Any<AppUser>(), AuditActions.Update, AuditEntityTypes.Security, "cle-coeur",
                Arg.Is<AuditContext>(c => !c.Success && c.Code == global::Entities.Services.OperationCodes.CoreKeyRenew));
        });
    }

    /// <summary>A test datacenter (armed by default) next to production is no longer enough.</summary>
    private static void RenewCoreKeyAsync_WhenOnlyATestDatacenterIsArmed_ShouldRefuse()
    {
        using var banc = new Banc(passkeyAdmin: false, passkeyRequise: false, arme: false, avecTest: true);
        var avant = banc.Cles.Kid;

        var erreur = Assert.ThrowsAsync<ApiException>(() => banc.Controleur.RenewCoreKeyAsync(null, CancellationToken.None)).GetAwaiter().GetResult();

        Assert.Multiple(() =>
        {
            Assert.That(erreur!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(banc.Cles.Kid, Is.EqualTo(avant));
        });
    }

    private static void RenewCoreKeyAsync_WhenUnsignedAndArmed_ShouldRotateUnderItsCode()
    {
        using var banc = new Banc(passkeyAdmin: false, passkeyRequise: false, arme: true);
        var avant = banc.Cles.Kid;

        var fait = Donnees(banc.Controleur.RenewCoreKeyAsync(null, CancellationToken.None).GetAwaiter().GetResult());

        Assert.Multiple(() =>
        {
            Assert.That(fait.Kid, Is.Not.EqualTo(avant));
            banc.Audit.Received(1).LogAsync(Arg.Any<AppUser>(), AuditActions.Update, AuditEntityTypes.Security, "cle-coeur",
                Arg.Is<AuditContext>(c => c.Success && c.Code == global::Entities.Services.OperationCodes.CoreKeyRenew));
        });
    }

    private static void CoreKeyEndpoints_ShouldRequireManageSettings()
    {
        string?[] roles =
        [
            .. new[] { nameof(ConnecteursController.RenewCoreKeyChallengeAsync), nameof(ConnecteursController.RenewCoreKeyAsync) }
                .Select(n => typeof(ConnecteursController).GetMethod(n)!.GetCustomAttribute<AuthorizeAttribute>()?.Roles)
        ];

        Assert.That(roles, Is.All.EqualTo(UserRoles.ManageSettings));
    }

    private static void EtatWilcoPage_WhenCorePieceShown_ShouldOfferKeyRotationToManageSettingsOnly()
    {
        var page = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "EtatWilco", "EtatWilcoPage.razor"));

        Assert.That(page, Does.Contain("<AuthorizeView Roles=\"@UserRoles.ManageSettings\"><ChangerCleCoeurDialog/></AuthorizeView>"));
    }

    private static T Donnees<T>(ActionResult<ApiResponse<T>> resultat) where T : class =>
        ((ApiResponse<T>)((OkObjectResult)resultat.Result!).Value!).Data!;

    private static string Reponse(string options) =>
        new JsonObject { ["simule"] = true, ["id"] = "pk-admin", ["challenge"] = JsonNode.Parse(options)!["challenge"]!.GetValue<string>() }.ToJsonString();

    /// <summary>Controller on an in-memory key, simulated passkeys, "Production arming by passkey" setting on or off, chosen arming.</summary>
    private sealed class Banc : IDisposable
    {
        public Banc(bool passkeyAdmin, bool passkeyRequise = true, bool arme = false, bool avecTest = false)
        {
            var stock = new StockPasskeysMemoire();
            if (passkeyAdmin)
                stock.EcrireAsync(new PasskeyConnue("pk-admin", Admin, "pk-admin", [], [], 0, true, EtatPasskey.Active, DateTimeOffset.UtcNow, null, true),
                    CancellationToken.None).GetAwaiter().GetResult();
            var passkeys = new ServicePasskeys("local", stock, new VerificateurSimule(), new DefisPasskey(TimeProvider.System),
                new RegistrePortees(TimeProvider.System), TimeProvider.System, NullLogger.Instance);
            Cles = ClesCoeur.ChargerOuCreer(null, TimeProvider.System);
            var settings = Substitute.For<ISettingsService>();
            settings.GetBoolean(ZoneSettings.ProductionPasskey).Returns(passkeyRequise);
            var datacenters = Substitute.For<IDatacenterRepository>();
            DatacenterRecord[] tous = avecTest
                ? [TestData.Datacenter("dc0", DatacenterProtection.Test), TestData.Datacenter("dc1", DatacenterProtection.Production)]
                : [TestData.Datacenter("dc1", DatacenterProtection.Production)];
            datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns(tous);
            var arming = Substitute.For<IArmingService>();
            arming.IsArmed(Admin, Arg.Any<DatacenterRecord>()).Returns(call => arme || call.Arg<DatacenterRecord>().Protection == DatacenterProtection.Test);
            settings.GetInteger(ZoneSettings.CoreKeyOverlapHours).Returns(24);
            var users = Substitute.For<ICurrentUserAccessor>();
            users.Current.Returns(new AppUser(Admin, "admin@x", [UserRoles.DevOps], null, null));
            Controleur = new ConnecteursController(null!, new RegistreConnecteurs(TimeProvider.System, NullLoggerFactory.Instance), passkeys, Cles, null!,
                datacenters, arming, settings, Audit, null!, users);
        }

        public ClesCoeur Cles { get; }
        public IAuditService Audit { get; } = Substitute.For<IAuditService>();
        public ConnecteursController Controleur { get; }

        public void Dispose() => Cles.Dispose();
    }
}
