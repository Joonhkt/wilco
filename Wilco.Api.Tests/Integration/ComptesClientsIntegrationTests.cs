using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Portail.Annuaire;
using Wilco.Api.Services;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Portal account of a client (one local account per client, member of the "client-&lt;nom&gt;" group) end to end on
///     PostgreSQL, with a fake in-memory Microsoft Graph: creation, refusal of another client's account, group pass (creation,
///     renaming with same identifier, removal of a destroyed client), replacement and removal (group recreated), accesses pushed to the portal.
/// </summary>
[TestFixture]
public sealed class ComptesClientsIntegrationTests
{
    private const string Domaine = "contoso.onmicrosoft.com";
    private ApiFactory _Factory = null!;
    private FakeGraph _Graph = null!;
    private IAuditService _Audit = null!;
    private IClientDirectoryToken _Jeton = null!;
    private ClientPortalAccounts _Comptes = null!;
    private IRightsService _Droits = null!;
    private readonly AppUser _Admin = new("local:admin", "admin@example.com", [], null, null);

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Factory.DisposeAsync();

    [SetUp]
    public async Task SetUp()
    {
        _Graph = new FakeGraph();
        _Audit = Substitute.For<IAuditService>();
        _Jeton = Substitute.For<IClientDirectoryToken>();
        _Jeton.GraphToken.Returns("jeton-de-test");
        var annuaire = Substitute.For<IClientDirectoryProvisioner>();
        annuaire.StateAsync(Arg.Any<CancellationToken>()).Returns(new ClientDirectoryStateDto { Ready = true, Domain = Domaine });
        var http = Substitute.For<IHttpClientFactory>();
        http.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(_Graph, disposeHandler: false));
        _Droits = Substitute.For<IRightsService>();
        _Comptes = new ClientPortalAccounts(Contexts, new ClientDirectoryGraph(http, _Jeton), annuaire, _Audit, TimeProvider.System, NullLogger<ClientPortalAccounts>.Instance, _Droits);
        await using var db = await Contexts.CreateDbContextAsync();
        await db.ClientDirectoryAccounts.ExecuteDeleteAsync();
        await db.Clients.Where(c => c.Code == "acme" || c.Code == "orval").ExecuteDeleteAsync();
        db.Clients.AddRange(
            new ClientRow { Code = "acme", Name = "Acme", DatacenterId = "dc-comptes", Pool = "acme" },
            new ClientRow { Code = "orval", Name = "Orval", DatacenterId = "dc-comptes", Pool = "orval" });
        await db.SaveChangesAsync();
    }

    [TearDown]
    public void TearDown()
    {
        _Comptes.Dispose();
        _Graph.Dispose();
    }

    private IDbContextFactory<WilcoDbContext> Contexts => _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();

    private async Task<ClientDirectoryAccountRow?> RowAsync(string code)
    {
        await using var db = await Contexts.CreateDbContextAsync();
        return await db.ClientDirectoryAccounts.AsNoTracking().FirstOrDefaultAsync(r => r.ClientCode == code);
    }

    private async Task<IReadOnlyList<AccesAnnuaire>> AccesAsync() =>
        (await _Factory.Services.GetRequiredService<IClientDirectoryGroups>().AccesAsync(CancellationToken.None)).Where(a => a.Client is "acme" or "orval").ToList();

    private static async Task<ApiException?> RefusAsync(Func<Task> geste)
    {
        try
        {
            await geste();
            return null;
        }
        catch (ApiException ex)
        {
            return ex;
        }
    }

    [Test]
    public async Task SetAsync_WhenNewAddress_ShouldCreateGroupAndLocalAccountAndPushOnlyThatClient()
    {
        var dto = await _Comptes.SetAsync("acme", new ClientPortalAccountRequest { Email = " IT@Acme.example.com ", Role = PortalRole.Exploitation }, _Admin, CancellationToken.None);

        var row = (await RowAsync("acme"))!;
        var groupe = _Graph.Groups[row.GroupId];
        var compte = _Graph.Users[row.AccountId!];
        Assert.Multiple(async () =>
        {
            Assert.That(dto.GroupName, Is.EqualTo("client-acme"));
            Assert.That(dto.Email, Is.EqualTo("it@acme.example.com"));
            Assert.That(groupe.Name, Is.EqualTo("client-acme"));
            Assert.That(groupe.Members, Is.EquivalentTo(new[] { row.AccountId }));
            Assert.That(compte.Email, Is.EqualTo("it@acme.example.com"));
            Assert.That(compte.Issuer, Is.EqualTo(Domaine));
            Assert.That(await AccesAsync(), Is.EqualTo(new[] { new AccesAnnuaire(row.GroupId, "acme", RolePortail.Exploitation) }));
            await _Audit.Received(1).LogAsync(_Admin, AuditActions.ClientPortalAccount, AuditEntityTypes.Client, "acme", Arg.Is<AuditContext>(c => c.Success));
        });
    }

    [Test]
    public async Task SetAsync_WhenAddressIsAlreadyAnotherClientsAccount_ShouldRefuseAndCreateNothing()
    {
        await _Comptes.SetAsync("acme", new ClientPortalAccountRequest { Email = "it@acme.example.com" }, _Admin, CancellationToken.None);
        var groupes = _Graph.Groups.Count;

        var refus = await RefusAsync(() => _Comptes.SetAsync("orval", new ClientPortalAccountRequest { Email = "it@acme.example.com" }, _Admin, CancellationToken.None));

        Assert.That(refus?.StatusCode, Is.EqualTo(StatusCodes.Status409Conflict));
        Assert.That(refus!.Message, Does.Contain("Acme"));
        Assert.That(_Graph.Groups, Has.Count.EqualTo(groupes));
        Assert.That(await RowAsync("orval"), Is.Null);
    }

    [Test]
    public async Task SyncAsync_WhenClientsAddedRenamedOrDestroyed_ShouldCreateRenameKeepingIdAndRemoveGroups()
    {
        await _Comptes.SetAsync("acme", new ClientPortalAccountRequest { Email = "it@acme.example.com" }, _Admin, CancellationToken.None);
        var avant = (await RowAsync("acme"))!;
        await using (var db = await Contexts.CreateDbContextAsync())
            await db.Clients.Where(c => c.Code == "acme").ExecuteUpdateAsync(s => s.SetProperty(c => c.Name, "Acme Group"));

        await _Comptes.SyncAsync(_Admin, CancellationToken.None);

        var apres = (await RowAsync("acme"))!;
        var orval = (await RowAsync("orval"))!;
        Assert.Multiple(() =>
        {
            Assert.That(apres.GroupId, Is.EqualTo(avant.GroupId), "rename keeps the object id");
            Assert.That(_Graph.Groups[apres.GroupId].Name, Is.EqualTo("client-acme-group"));
            Assert.That(_Graph.Groups[orval.GroupId].Name, Is.EqualTo("client-orval"));
            Assert.That(orval.AccountId, Is.Null);
        });

        await using (var db = await Contexts.CreateDbContextAsync())
            await db.Clients.Where(c => c.Code == "acme").ExecuteUpdateAsync(s => s.SetProperty(c => c.DestroyedAt, DateTimeOffset.UtcNow));
        await _Comptes.SyncAsync(_Admin, CancellationToken.None);

        Assert.Multiple(async () =>
        {
            Assert.That(await RowAsync("acme"), Is.Null);
            Assert.That(_Graph.Groups.ContainsKey(apres.GroupId), Is.False);
            Assert.That(_Graph.Users.ContainsKey(apres.AccountId!), Is.False, "account in no other group: deleted");
            Assert.That((await AccesAsync()).Select(a => a.Client), Is.EqualTo(new[] { "orval" }));
        });
    }

    [Test]
    public async Task SetThenRemove_WhenAddressReplacedThenRemoved_ShouldRecreateTheGroupEachTimeAndDeleteOldAccounts()
    {
        await _Comptes.SetAsync("acme", new ClientPortalAccountRequest { Email = "it@acme.example.com" }, _Admin, CancellationToken.None);
        var premier = (await RowAsync("acme"))!;
        _Graph.Groups["eeeeeeee-0000-4000-8000-000000000001"] = new FakeGroup("partenaire", [premier.AccountId!]);

        await _Comptes.SetAsync("acme", new ClientPortalAccountRequest { Email = "dsi@acme.example.com" }, _Admin, CancellationToken.None);
        var second = (await RowAsync("acme"))!;
        Assert.Multiple(() =>
        {
            Assert.That(second.GroupId, Is.Not.EqualTo(premier.GroupId), "group recreated: old sessions cut");
            Assert.That(_Graph.Groups.ContainsKey(premier.GroupId), Is.False);
            Assert.That(_Graph.Users.ContainsKey(premier.AccountId!), Is.True, "still in another group: kept");
            Assert.That(_Graph.Groups[second.GroupId].Members, Is.EquivalentTo(new[] { second.AccountId }));
        });

        var dto = await _Comptes.RemoveAsync("acme", _Admin, CancellationToken.None);
        var vide = (await RowAsync("acme"))!;
        Assert.Multiple(async () =>
        {
            Assert.That(dto.Email, Is.Null);
            Assert.That(vide.GroupId, Is.Not.EqualTo(second.GroupId));
            Assert.That(_Graph.Groups[vide.GroupId].Members, Is.Empty);
            Assert.That(_Graph.Users.ContainsKey(second.AccountId!), Is.False);
            await _Audit.Received(1).LogAsync(_Admin, AuditActions.ClientPortalAccountRemove, AuditEntityTypes.Client, "acme", Arg.Any<AuditContext>());
        });
    }

    [Test]
    public async Task SetAsync_WhenOperatorNotSignedInOrAddressInvalid_ShouldRefuseWithoutCallingGraph()
    {
        _Jeton.GraphToken.Returns((string?)null);

        var horsConnexion = await RefusAsync(() => _Comptes.SetAsync("acme", new ClientPortalAccountRequest { Email = "it@acme.example.com" }, _Admin, CancellationToken.None));
        var invalide = await RefusAsync(() => _Comptes.SetAsync("acme", new ClientPortalAccountRequest { Email = "it'@acme.example.com" }, _Admin, CancellationToken.None));

        Assert.That(horsConnexion?.StatusCode, Is.EqualTo(StatusCodes.Status409Conflict));
        Assert.That(invalide?.StatusCode, Is.EqualTo(StatusCodes.Status400BadRequest));
        Assert.That(_Graph.Calls, Is.Zero);
        Assert.That(await RowAsync("acme"), Is.Null);
    }

    [Test]
    public async Task SetAndRemove_WhenCallerDoesNotHoldTheRoleOnTheClient_ShouldRefuseWithoutTouchingTheDirectory()
    {
        await _Comptes.SetAsync("acme", new ClientPortalAccountRequest { Email = "it@acme.example.com", Role = PortalRole.Exploitation }, _Admin, CancellationToken.None);
        var appels = _Graph.Calls;
        // Holds the view of the client only: neither gives nor takes away the operation of its servers.
        _Droits.EnsureCallerHoldsAsync(Arg.Any<AppUser>(), Arg.Is<IEnumerable<AccessGrant>>(g => g.Any(x => x.Capability == Capabilities.ClientsOperate || x.ScopeId == "orval")),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>()).Returns(_ => throw ApiException.Forbidden("plafond"));

        var ailleurs = await RefusAsync(() => _Comptes.SetAsync("orval", new ClientPortalAccountRequest { Email = "it@orval.example.com" }, _Admin, CancellationToken.None));
        var baisse = await RefusAsync(() => _Comptes.SetAsync("acme", new ClientPortalAccountRequest { Email = "it@acme.example.com" }, _Admin, CancellationToken.None));
        var retrait = await RefusAsync(() => _Comptes.RemoveAsync("acme", _Admin, CancellationToken.None));

        Assert.Multiple(async () =>
        {
            Assert.That(new[] { ailleurs?.StatusCode, baisse?.StatusCode, retrait?.StatusCode }, Is.All.EqualTo(StatusCodes.Status403Forbidden));
            Assert.That(_Graph.Calls, Is.EqualTo(appels));
            Assert.That((await RowAsync("acme"))!.Role, Is.EqualTo((int)PortalRole.Exploitation));
        });
    }

    [Test]
    public async Task SetAsync_WhenGraphDoesNotShowTheMembershipYet_ShouldStillRefuseTheAccountOfAnotherClient()
    {
        await _Comptes.SetAsync("acme", new ClientPortalAccountRequest { Email = "it@acme.example.com" }, _Admin, CancellationToken.None);
        _Graph.LateMemberships = true;

        var refus = await RefusAsync(() => _Comptes.SetAsync("orval", new ClientPortalAccountRequest { Email = "it@acme.example.com" }, _Admin, CancellationToken.None));

        Assert.That(refus?.StatusCode, Is.EqualTo(StatusCodes.Status409Conflict));
        Assert.That(await RowAsync("orval"), Is.Null);
    }

    [Test]
    public async Task RemoveAsync_WhenAccountHasADirectoryRole_ShouldTakeItOutWithoutDeletingIt()
    {
        await _Comptes.SetAsync("acme", new ClientPortalAccountRequest { Email = "it@acme.example.com" }, _Admin, CancellationToken.None);
        var compte = (await RowAsync("acme"))!.AccountId!;
        _Graph.WithRole.Add(compte);

        await _Comptes.RemoveAsync("acme", _Admin, CancellationToken.None);

        Assert.That(_Graph.Users.ContainsKey(compte), Is.True);
        Assert.That(_Graph.Groups[(await RowAsync("acme"))!.GroupId].Members, Is.Empty);
    }

    private sealed record FakeGroup(string Name, List<string> Members);

    private sealed record FakeUser(string Email, string Issuer);

    /// <summary>Fake Microsoft Graph: groups, accounts and members in memory, in Graph formats and codes (404, 400 "already exist").</summary>
    private sealed class FakeGraph : HttpMessageHandler
    {
        public Dictionary<string, FakeGroup> Groups { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, FakeUser> Users { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int Calls { get; private set; }

        /// <summary>Accounts that hold a role of the directory itself.</summary>
        public HashSet<string> WithRole { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Graph tells the new members late.</summary>
        public bool LateMemberships { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.That(request.Headers.Authorization?.Parameter, Is.EqualTo("jeton-de-test"));
            var corps = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken));
            var chemin = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath).Replace("/v1.0", "", StringComparison.Ordinal);
            var requete = Uri.UnescapeDataString(request.RequestUri.Query);
            var parties = chemin.Trim('/').Split('/');
            var m = request.Method.Method;
            switch (parties)
            {
                case ["groups"] when m == "POST":
                    var id = Guid.NewGuid().ToString("D");
                    Groups[id] = new FakeGroup(corps!["displayName"]!.GetValue<string>(), []);
                    Assert.That(corps["securityEnabled"]!.GetValue<bool>() && !corps["mailEnabled"]!.GetValue<bool>(), Is.True);
                    return Json(HttpStatusCode.Created, new JsonObject { ["id"] = id });
                case ["groups", var g] when m == "GET":
                    return Groups.TryGetValue(g, out var lu) ? Json(HttpStatusCode.OK, new JsonObject { ["id"] = g, ["displayName"] = lu.Name }) : NotFound();
                case ["groups", var g] when m == "PATCH":
                    if (!Groups.TryGetValue(g, out var renomme))
                        return NotFound();
                    Groups[g] = renomme with { Name = corps!["displayName"]!.GetValue<string>() };
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                case ["groups", var g] when m == "DELETE":
                    return Groups.Remove(g) ? new HttpResponseMessage(HttpStatusCode.NoContent) : NotFound();
                case ["groups", var g, "members", "$ref"] when m == "POST":
                    var membre = corps!["@odata.id"]!.GetValue<string>().Split('/')[^1];
                    if (!Groups.TryGetValue(g, out var cible) || !Users.ContainsKey(membre))
                        return NotFound();
                    if (cible.Members.Contains(membre))
                        return Json(HttpStatusCode.BadRequest, Erreur("Request_BadRequest", "One or more added object references already exist for the following modified properties: 'members'."));
                    cible.Members.Add(membre);
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                case ["groups", var g, "members", var u, "$ref"] when m == "DELETE":
                    return Groups.TryGetValue(g, out var source) && source.Members.Remove(u) ? new HttpResponseMessage(HttpStatusCode.NoContent) : NotFound();
                case ["users"] when m == "GET":
                    var trouves = Users.Where(p => requete.Contains($"issuerAssignedId eq '{p.Value.Email}'", StringComparison.Ordinal)
                                                   && requete.Contains($"issuer eq '{p.Value.Issuer}'", StringComparison.Ordinal));
                    return Json(HttpStatusCode.OK, new JsonObject { ["value"] = new JsonArray([.. trouves.Select(p => (JsonNode)new JsonObject { ["id"] = p.Key })]) });
                case ["users"] when m == "POST":
                    var identite = corps!["identities"]![0]!;
                    Assert.That(identite["signInType"]!.GetValue<string>(), Is.EqualTo("emailAddress"));
                    Assert.That(corps["passwordProfile"]!["password"]!.GetValue<string>(), Has.Length.GreaterThanOrEqualTo(16));
                    var nouveau = Guid.NewGuid().ToString("D");
                    Users[nouveau] = new FakeUser(identite["issuerAssignedId"]!.GetValue<string>(), identite["issuer"]!.GetValue<string>());
                    return Json(HttpStatusCode.Created, new JsonObject { ["id"] = nouveau });
                case ["users", var u, "memberOf"] when m == "GET":
                    if (!Users.ContainsKey(u))
                        return NotFound();
                    return Json(HttpStatusCode.OK, new JsonObject
                    {
                        ["value"] = new JsonArray([.. Groups.Where(p => !LateMemberships && p.Value.Members.Contains(u))
                            .Select(p => (JsonNode)new JsonObject { ["@odata.type"] = "#microsoft.graph.group", ["id"] = p.Key }),
                            .. WithRole.Where(r => string.Equals(r, u, StringComparison.OrdinalIgnoreCase))
                                .Select(_ => (JsonNode)new JsonObject { ["@odata.type"] = "#microsoft.graph.directoryRole", ["id"] = "dddddddd-0000-4000-8000-000000000001" })]),
                    });
                case ["users", var u] when m == "DELETE":
                    return Users.Remove(u) ? new HttpResponseMessage(HttpStatusCode.NoContent) : NotFound();
                default:
                    return Json(HttpStatusCode.BadRequest, Erreur("Unexpected", $"{m} {chemin}"));
            }
        }

        private static JsonObject Erreur(string code, string message) => new() { ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };

        private static HttpResponseMessage NotFound() => Json(HttpStatusCode.NotFound, Erreur("Request_ResourceNotFound", "not found"));

        private static HttpResponseMessage Json(HttpStatusCode statut, JsonObject corps) =>
            new(statut) { Content = new StringContent(corps.ToJsonString(), Encoding.UTF8, "application/json") };
    }
}
