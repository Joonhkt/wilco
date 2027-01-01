using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Portail.Annuaire;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Security of account exits: "Disconnect" Entra ID while removing the accounts revokes their API keys; a new secret of
///     the client directory is saved even if the old key no longer exists on the directory side.
/// </summary>
[TestFixture]
public sealed class ConnexionCleanupIntegrationTests
{
    private ApiFactory _Factory = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp() => _Factory = new ApiFactory();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Factory.DisposeAsync();

    private IDbContextFactory<WilcoDbContext> Contexts => _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();

    [Test]
    public async Task Disconnect_WhenAccountsAreRemoved_ShouldRevokeTheirApiKeys()
    {
        const string person = "7a1c2d3e-4f50-6172-8394-a5b6c7d8e9f1";
        await using (var db = await Contexts.CreateDbContextAsync())
        {
            await db.ApiTokens.Where(t => t.OwnerId == person).ExecuteDeleteAsync();
            await db.ExternalPeople.Where(p => p.Id == person).ExecuteDeleteAsync();
            db.ExternalPeople.Add(new ExternalPersonRow
            {
                Id = person, Source = "entra-x", Login = "ana@example.com", DisplayName = "Ana", GroupKeys = [], GroupNames = [],
                FirstLoginAt = DateTimeOffset.UtcNow, LastLoginAt = DateTimeOffset.UtcNow
            });
            var token = ApiTokenRules.Generate();
            db.ApiTokens.Add(new ApiTokenRow
            {
                OwnerId = person, OwnerLogin = "ana@example.com", Name = "script", Hash = ApiTokenRules.Hash(token), Hint = ApiTokenRules.Hint(token),
                CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddDays(30)
            });
            await db.SaveChangesAsync();
        }

        var store = Substitute.For<IEntraAppStateStore>();
        store.ReadAsync(Arg.Any<CancellationToken>()).Returns(new EtatConnexionEntra { FournisseurId = "entra-x" });
        var methods = Substitute.For<ISignInMethodStore>();
        methods.GetAsync(Arg.Any<CancellationToken>()).Returns(new SignInMethodsDto
        {
            LocalAccountCount = 1, Providers = [new SignInProviderDto { Id = "entra-x", Kind = SignInProviderKind.Entra }]
        });
        var people = Substitute.For<IExternalPeople>();
        people.ListAsync(Arg.Any<CancellationToken>()).Returns([new ExternalPersonDto { Id = person, DisplayName = "Ana", Source = "entra-x" }]);
        var disconnect = new EntraAppDisconnect(store, methods, people, Substitute.For<IRightsService>(), Contexts);

        var result = await disconnect.DisconnectAsync(new AppUser("local:admin", "admin", [], null, null), true, CancellationToken.None);
        await using var check = await Contexts.CreateDbContextAsync();
        var row = await check.ApiTokens.AsNoTracking().SingleAsync(t => t.OwnerId == person);

        Assert.Multiple(() =>
        {
            Assert.That(result.Removed, Is.EqualTo(1));
            Assert.That(row.RevokedAt, Is.Not.Null, "la clé d'une personne retirée ne vaut plus");
        });
    }

    [Test]
    public async Task Disconnect_WhenAccountsAreRemoved_ShouldForgetTheirCachedRights()
    {
        const string person = "7a1c2d3e-4f50-6172-8394-a5b6c7d8e9f2";
        await using (var db = await Contexts.CreateDbContextAsync())
        {
            var now = DateTimeOffset.UtcNow;
            db.Users.Add(new UserRow { Id = "local-cache", Login = "local.cache", DisplayName = "Local", Enabled = true });
            db.SignInProviders.Add(new SignInProviderRow { Id = "entra-cache", Kind = SignInProviderKind.Entra, ButtonName = "Entra", Tenant = "t", ClientId = "app-cache", CreatedAt = now });
            db.Groups.Add(new GroupRow { Id = "relie-cache", Name = "Relié", EntraGroupId = "grp-cache", CreatedAt = now });
            db.ExternalPeople.Add(new ExternalPersonRow
            {
                Id = person, Source = "entra-cache", Login = "bea@example.com", DisplayName = "Bea", GroupKeys = ["grp-cache"], GroupNames = ["Relié"], FirstLoginAt = now, LastLoginAt = now
            });
            await db.SaveChangesAsync();
        }

        await RightsSeed.GrantAsync(_Factory.Services, PrincipalType.Group, "relie-cache", Profiles.LectureInfra);
        var resolver = _Factory.Services.GetRequiredService<IAccessResolver>();
        await _Factory.Services.GetRequiredService<IEntraAppStateStore>().WriteAsync(new EtatConnexionEntra { FournisseurId = "entra-cache" }, CancellationToken.None);
        var before = (await resolver.PreviewAsync(person, CancellationToken.None)).Grants.Count;

        await _Factory.Services.GetRequiredService<IEntraAppDisconnect>().DisconnectAsync(new AppUser("local:admin", "admin", [], null, null), true, CancellationToken.None);
        var after = (await resolver.PreviewAsync(person, CancellationToken.None)).Grants.Count;

        Assert.That((before > 0, after), Is.EqualTo((true, 0)));
    }

    [Test]
    public async Task Rotate_WhenOldKeyRemovalFails_StillRecordsNewSecret()
    {
        var (graph, etat) = await RotateAsync(HttpStatusCode.BadRequest, "{\"error\":{\"code\":\"Request_BadRequest\",\"message\":\"No password credential found\"}}");

        Assert.Multiple(() =>
        {
            Assert.That(graph.Calls, Has.Some.Contain("removePassword"), "l'ancienne clé a été demandée au retrait");
            Assert.That(etat.SecretCle, Is.EqualTo("k2"), "clé déjà absente : le nouveau secret, créé et rangé, est retenu");
            Assert.That(etat.EnErreur, Is.Null);
        });
    }

    [Test]
    public async Task Rotate_WhenOldKeyRemovalIsRefused_ShouldKeepTheKeysAndSayIt()
    {
        var (graph, etat) = await RotateAsync(HttpStatusCode.Forbidden, "{\"error\":{\"code\":\"Authorization_RequestDenied\",\"message\":\"Insufficient privileges\"}}");

        Assert.Multiple(() =>
        {
            Assert.That(graph.Calls, Has.None.Contain("addPassword"), "aucun nouveau secret tant que l'ancienne clé n'est pas retirée");
            Assert.That((etat.SecretCle, etat.AncienneCle), Is.EqualTo(("k1", "k0")), "aucune clé oubliée : elles restent à retirer");
            Assert.That(etat.EnErreur, Is.EqualTo(EtapeAnnuaire.Secret), "le refus est dit");
        });
    }

    private async Task<(FakeDirectoryGraph Graph, EtatAnnuaire Etat)> RotateAsync(HttpStatusCode removal, string removalBody)
    {
        await using (var db = await Contexts.CreateDbContextAsync())
            await db.UpsertAsync(ClientDirectoryProvisioner.StateRow, JsonSerializer.Serialize(new EtatAnnuaire
            {
                ApplicationObjet = "app", SecretCle = "k1", AncienneCle = "k0", AncienRetrait = DateTimeOffset.UtcNow.AddDays(1)
            }), TimeProvider.System, "test", CancellationToken.None);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(call => long.Parse(call.Arg<SettingDefinition>().Default, CultureInfo.InvariantCulture));
        settings.GetText(Arg.Any<SettingDefinition>()).Returns("");
        var http = Substitute.For<IHttpClientFactory>();
        var graph = new FakeDirectoryGraph(removal, removalBody);
        http.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(graph, false));
        using var provisioner = new ClientDirectoryProvisioner(Contexts, _Factory.Services.GetRequiredService<SecretsIntegrations>(), settings,
            Substitute.For<IClientDirectoryGroups>(), http, TimeProvider.System, NullLogger<ClientDirectoryProvisioner>.Instance);
        var jeton = typeof(ClientDirectoryProvisioner).GetNestedType("Jeton", BindingFlags.NonPublic)!;
        typeof(ClientDirectoryProvisioner).GetField("_Graph", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(provisioner, Activator.CreateInstance(jeton, "jeton", null, DateTimeOffset.UtcNow.AddHours(1)));

        await provisioner.RotateSecretAsync(CancellationToken.None);
        await using var check = await Contexts.CreateDbContextAsync();
        return (graph, JsonSerializer.Deserialize<EtatAnnuaire>((await check.ValueAsync(ClientDirectoryProvisioner.StateRow, CancellationToken.None))!)!);
    }

    /// <summary>Graph of the client directory: new secret created; removal of the old "k0" key: the given answer.</summary>
    private sealed class FakeDirectoryGraph(HttpStatusCode removal, string removalBody) : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Calls.Add(url + " " + body);
            if (url.EndsWith("/addPassword", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, "{\"secretText\":\"nouveau\",\"keyId\":\"k2\",\"endDateTime\":\"2030-01-01T00:00:00Z\"}");
            return url.EndsWith("/removePassword", StringComparison.Ordinal) && body.Contains("k0", StringComparison.Ordinal)
                ? Json(removal, removalBody)
                : Json(HttpStatusCode.OK, "{}");
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
