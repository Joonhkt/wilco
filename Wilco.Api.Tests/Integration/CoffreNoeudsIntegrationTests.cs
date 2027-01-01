using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Constants;
using Entities.Interfaces;
using Entities.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Coffre;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Maintenance SSH key and passwords of the management cards in the connector vault on PostgreSQL: stored in the
///     vault on save, empty column, never in a response or an audit; read by the connector itself (the card answers without
///     the core rereading the password); single and idempotent transfer from an earlier database, rollback, erasure with the card, the key
///     or the datacenter.
/// </summary>
[TestFixture]
public sealed class CoffreNoeudsIntegrationTests
{
    private const string IpmiPassword = "ipmi-coffre-2026";
    private const string RedfishPassword = "mot-de-passe-idrac-coffre";

    private WebApplication _Services = null!;
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [SetUp]
    public async Task SetUpAsync()
    {
        _Services = FakeServicesApp.Build(new FakeServicesOptions
        {
            SmtpPort = -1, Redfish = new FakeRedfishOptions { User = "root", Password = RedfishPassword },
            Ipmi = new FakeIpmiOptions { Port = 0, BindAddress = "127.0.0.1", Password = IpmiPassword }
        }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();
        _Factory = new ApiFactory { FakeServices = () => _Services.GetTestServer() };
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [TearDown]
    public async Task TearDownAsync()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
        await _Services.DisposeAsync();
    }

    private ICoffreSecrets Coffre => _Factory.Services.GetRequiredService<ICoffreSecrets>();
    private CoffreTransfert Transfert => _Factory.Services.GetRequiredService<CoffreTransfert>();
    private IEncryptionService Encryption => _Factory.Services.GetRequiredService<IEncryptionService>();

    [Test]
    public async Task SaveCard_WhenAPasswordIsGiven_ShouldKeepItInTheVaultOnlyAndTheConnectorShouldReachTheCard()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        await _Client.ArmAsync(dc.Id);
        var card = new ManagementCardRequest { Kind = ManagementCardKind.Idrac, Address = "http://bmc.test/pve1", Username = "root", Password = RedfishPassword };

        var saved = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/nodes/pve1/hardware/card", card, ApiFactory.Json);
        var savedRaw = await saved.Content.ReadAsStringAsync();
        // Test without a typed password: the kept one, read from the vault by the connector.
        var test = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/nodes/pve1/hardware/card/test", card with { Password = null }, ApiFactory.Json);
        var tested = (await test.Content.ReadFromJsonAsync<ApiResponse<ManagementCardTestDto>>(ApiFactory.Json))!.Data!;

        Assert.Multiple(async () =>
        {
            Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK), savedRaw);
            Assert.That(await CardColumnAsync(dc.Id, "pve1"), Is.Empty, "aucun mot de passe dans la base du cœur");
            Assert.That(Coffre.Lire(CleSecret.DeLaCarte(dc.Id, "pve1")), Is.EqualTo(RedfishPassword));
            Assert.That(savedRaw, Does.Not.Contain(RedfishPassword));
            Assert.That(tested.Ok, Is.True, tested.Error);
            Assert.That(await AuditTextAsync(), Does.Not.Contain(RedfishPassword), "ni dans l'audit");
        });
    }

    [Test]
    public async Task SaveCard_WhenTheDatabaseRefusesTheNewAddress_ShouldKeepTheNewPasswordOutOfTheVault()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        await _Client.ArmAsync(dc.Id);
        var card = new ManagementCardRequest { Kind = ManagementCardKind.Idrac, Address = "http://bmc.test/pve1", Username = "root", Password = RedfishPassword };
        var saved = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/nodes/pve1/hardware/card", card, ApiFactory.Json);
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK), await saved.Content.ReadAsStringAsync());
        var contexts = await BeforeWriteContexts.CreateAsync(Contexts, "node_management_cards", () => throw new InvalidOperationException("base arrêtée"));
        await using var scope = _Factory.Services.CreateAsyncScope();
        var user = new AppUser("oid-a", "a@b", [UserRoles.DevOps], null, null);
        var service = ActivatorUtilities.CreateInstance<NodeHardwareService>(scope.ServiceProvider, contexts, Substitute.For<IProxmoxClientFactory>());

        await Assert.ThatAsync(() => service.SaveCardAsync(dc.Id, "pve1", card with { Address = "http://bmc.test/pve2", Password = "nouveau" }, user, CancellationToken.None),
            Throws.InstanceOf<DbUpdateException>());

        Assert.That(Coffre.Lire(CleSecret.DeLaCarte(dc.Id, "pve1")), Is.EqualTo(RedfishPassword), "ancienne adresse : ancien mot de passe");
    }

    [Test]
    public async Task TestCard_WhenAnIpmiCardIsSaved_ShouldReachItWithThePasswordReadFromTheVault()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        await _Client.ArmAsync(dc.Id);
        var address = $"127.0.0.1:{_Services.Services.GetRequiredService<FakeIpmiServer>().Port}";
        var card = new ManagementCardRequest { Kind = ManagementCardKind.Ipmi, Address = address, Username = "pve1", Password = IpmiPassword };
        var saved = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/nodes/pve1/hardware/card", card, ApiFactory.Json);
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK), await saved.Content.ReadAsStringAsync());

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/nodes/pve1/hardware/card/test", card with { Password = "" }, ApiFactory.Json);
        var tested = (await response.Content.ReadFromJsonAsync<ApiResponse<ManagementCardTestDto>>(ApiFactory.Json))!.Data!;

        Assert.Multiple(async () =>
        {
            Assert.That(tested.Ok, Is.True, tested.Error);
            Assert.That(await CardColumnAsync(dc.Id, "pve1"), Is.Empty);
        });
    }

    [Test]
    public async Task Transferer_WhenSshKeyAndCardPasswordAreInLegacyColumns_ShouldMoveThemToTheVaultAndBeIdempotent()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        const string Pem = "-----BEGIN EC PRIVATE KEY-----\nancienne-cle\n-----END EC PRIVATE KEY-----";
        await using (var db = await Contexts.CreateDbContextAsync())
        {
            db.NodeSshKeys.Add(new NodeSshKeyRow { PrivateKey = Encryption.Encrypt(Pem)!, PublicKey = "ecdsa-sha2-nistp256 AAAA", Fingerprint = "SHA256:x" });
            db.NodeManagementCards.Add(new NodeManagementCardRow
            {
                DatacenterId = dc.Id, Node = "pve3", Address = "http://bmc.test/pve3", Username = "root", Password = Encryption.Encrypt(RedfishPassword)!
            });
            await db.SaveChangesAsync();
        }

        var premier = await Transfert.TransfererAsync(CancellationToken.None);
        var second = await Transfert.TransfererAsync(CancellationToken.None);
        await using var apres = await Contexts.CreateDbContextAsync();

        Assert.Multiple(async () =>
        {
            Assert.That(premier, Is.GreaterThanOrEqualTo(2));
            Assert.That(second, Is.Zero, "rien à refaire au démarrage suivant");
            Assert.That(await apres.NodeSshKeys.CountAsync(k => k.PrivateKey != ""), Is.Zero, "aucune clé privée en base");
            Assert.That(await apres.NodeManagementCards.CountAsync(c => c.Password != ""), Is.Zero, "aucun mot de passe de carte en base");
            Assert.That(Coffre.Lire(CleSecret.DeLaCleSsh()), Is.EqualTo(Pem));
            Assert.That(Coffre.Lire(CleSecret.DeLaCarte(dc.Id, "pve3")), Is.EqualTo(RedfishPassword));
        });
    }

    [Test]
    public async Task RetourBase_WhenTheVaultHoldsTheSshKeyAndACardPassword_ShouldWriteThemBackEncryptedThenTransferEmptiesThemAgain()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        await _Client.ArmAsync(dc.Id);
        await _Client.PostAsync("/api/node-ssh/key", null);
        var card = new ManagementCardRequest { Kind = ManagementCardKind.Idrac, Address = "http://bmc.test/pve4", Username = "root", Password = RedfishPassword };
        await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/nodes/pve4/hardware/card", card, ApiFactory.Json);

        await Transfert.RetourBaseAsync(CancellationToken.None);
        var colonne = await CardColumnAsync(dc.Id, "pve4");
        string cle;
        await using (var db = await Contexts.CreateDbContextAsync())
            cle = (await db.NodeSshKeys.SingleAsync()).PrivateKey;
        await Transfert.TransfererAsync(CancellationToken.None);

        Assert.Multiple(async () =>
        {
            Assert.That(Encryption.Decrypt(colonne), Is.EqualTo(RedfishPassword), "la version d'avant relit sa colonne chiffrée par la clé maîtresse");
            Assert.That(Encryption.Decrypt(cle), Does.Contain("PRIVATE KEY"));
            Assert.That(await CardColumnAsync(dc.Id, "pve4"), Is.Empty);
            Assert.That(Coffre.Lire(CleSecret.DeLaCarte(dc.Id, "pve4")), Is.EqualTo(RedfishPassword), "le coffre garde le mot de passe");
        });
    }

    [Test]
    public async Task CreateKey_WhenTheSshKeyIsCreated_ShouldKeepItInTheVaultOnlyAndEraseItWithTheKey()
    {
        var created = await _Client.PostAsync("/api/node-ssh/key", null);
        var raw = await created.Content.ReadAsStringAsync();
        string colonne;
        await using (var db = await Contexts.CreateDbContextAsync())
            colonne = (await db.NodeSshKeys.SingleAsync()).PrivateKey;
        var pem = Coffre.Lire(CleSecret.DeLaCleSsh());
        var lue = await _Factory.Services.GetRequiredService<NodeSshService>().PrivateKeyAsync(CancellationToken.None);

        var deleted = await _Client.DeleteAsync("/api/node-ssh/key");

        Assert.Multiple(async () =>
        {
            Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.OK), raw);
            Assert.That(colonne, Is.Empty, "aucune clé privée dans la base du cœur");
            Assert.That(pem, Does.Contain("PRIVATE KEY"));
            Assert.That(lue, Is.EqualTo(pem));
            Assert.That(raw, Does.Not.Contain("PRIVATE KEY"));
            Assert.That(await AuditTextAsync(), Does.Not.Contain("PRIVATE KEY"));
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(Coffre.Lire(CleSecret.DeLaCleSsh()), Is.Null, "clé supprimée : retirée du coffre");
        });
    }

    [Test]
    public async Task Delete_WhenTheCardOrItsDatacenterIsRemoved_ShouldEraseThePasswordFromTheVault()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        await _Client.ArmAsync(dc.Id);
        foreach (var node in new[] { "pve5", "pve6" })
            await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/nodes/{node}/hardware/card",
                new ManagementCardRequest { Kind = ManagementCardKind.Idrac, Address = $"http://bmc.test/{node}", Username = "root", Password = RedfishPassword },
                ApiFactory.Json);

        await _Client.DeleteAsync($"/api/datacenters/{dc.Id}/nodes/pve5/hardware/card");
        var apresCarte = Coffre.Lire(CleSecret.DeLaCarte(dc.Id, "pve5"));
        await _Factory.Services.GetRequiredService<IDatacenterRepository>().DeleteAsync(dc.Id, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(apresCarte, Is.Null);
            Assert.That(Coffre.Lire(CleSecret.DeLaCarte(dc.Id, "pve6")), Is.Null, "cartes retirées avec leur datacenter");
        });
    }

    private IDbContextFactory<WilcoDbContext> Contexts => _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();

    private async Task<string> CardColumnAsync(string datacenterId, string node)
    {
        await using var db = await Contexts.CreateDbContextAsync();
        return await db.NodeManagementCards.Where(c => c.DatacenterId == datacenterId && c.Node == node).Select(c => c.Password).SingleAsync();
    }

    private async Task<string> AuditTextAsync()
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        return JsonSerializer.Serialize(await db.AuditLog.AsNoTracking().ToListAsync());
    }
}
