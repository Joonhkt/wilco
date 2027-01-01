using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Rights of an API token end to end: read by default, write refused, beyond the person, lost right, earlier tokens.</summary>
[TestFixture]
public sealed class ApiTokenRightsIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Create_WhenNoRightsAreGiven_ShouldReadEverythingOnly()
    {
        var created = await CreateAsync("defaut", null);
        Assert.That(created.Info.Scope, Is.EqualTo(ApiTokenScopes.ReadAll));
    }

    [Test]
    public async Task Call_WhenTokenReadsOnly_ShouldReadAndRefuseWrites()
    {
        var created = await CreateAsync("lecture", ApiTokenScopes.ReadAll);
        using var client = TokenClient(created.Token);

        var read = await client.GetAsync("/api/datacenters");
        var write = await client.PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter("Refus", DatacenterProtection.Test));
        var body = await write.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(read.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(write.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            // Token roles limited to its functions (S1): the refusal comes from the missing role, before the domain filter.
            Assert.That(body!.Error!.Message, Is.Not.Empty);
        });
    }

    [Test]
    public async Task Call_WhenTokenIsFromBefore_ShouldKeepAllTheRightsOfItsOwner()
    {
        var created = await CreateAsync("avant", ApiTokenScopes.ReadAll);
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
            await db.ApiTokens.Where(t => t.Id == created.Info.Id).ExecuteUpdateAsync(set => set.SetProperty(t => t.Scope, (string?)null));
        using var client = TokenClient(created.Token);

        var write = await client.PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter("Avant", DatacenterProtection.Test));
        var body = await write.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json);
        var listed = await GetAsync<ApiTokenListDto>(_Client, "/api/me/tokens");

        Assert.Multiple(() =>
        {
            Assert.That(body!.Error?.Message, Is.Not.EqualTo(Messages.Error_ApiToken_Scope));
            Assert.That(listed.Tokens.Single(t => t.Id == created.Info.Id).Scope, Is.Null, "« Tous mes droits »");
        });
    }

    [Test]
    public async Task Call_WhenTheKeyLacksTheDomain_ShouldBeRefusedBeforeItsBodyIsRead()
    {
        var created = await CreateAsync("corps", ApiTokenScopes.WriteAll);
        using var client = TokenClient(created.Token);
        using var broken = new StringContent("{ not json", System.Text.Encoding.UTF8, "application/json");

        var answer = await client.PostAsync($"/api/datacenters/{Guid.NewGuid()}/guests/100/command", broken);

        Assert.That(answer.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "400 would mean that the body was read first");
    }

    [Test]
    public async Task Commands_WhenSessionOrToken_ShouldJudgeSessionByRolesAndTokenByTheCommandsRight()
    {
        // The "Run a command" window was refused to every session ("This token does not have this right").
        var url = $"/api/datacenters/{Guid.NewGuid()}/guests/100/command/limits";
        var without = await CreateAsync("sans-commandes", ApiTokenScopes.WriteAll);
        var with = await CreateAsync("avec-commandes", $"{ApiTokenScopes.WriteAll},{ApiTokenScopes.CommandsGrant}");
        using var withoutClient = TokenClient(without.Token);
        using var withClient = TokenClient(with.Token);

        var session = await _Client.GetAsync(url);
        var refused = await withoutClient.GetAsync(url);
        var refusedBody = await refused.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json);
        var allowed = await withClient.GetAsync(url);

        Assert.Multiple(() =>
        {
            Assert.That(session.StatusCode, Is.EqualTo(HttpStatusCode.OK), "session : ses rôles seulement");
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(refusedBody!.Error!.Message, Is.EqualTo(Messages.Error_ApiToken_Scope));
            Assert.That(allowed.StatusCode, Is.EqualTo(HttpStatusCode.OK), "jeton avec le droit commands");
        });
    }

    [Test]
    public async Task Create_WhenRightsGoBeyondThePerson_ShouldRefuse()
    {
        var tokens = _Factory.Services.GetRequiredService<IApiTokenService>();
        var owner = new AccessInputs("dev-borne@example.com", "borne@example.com", [UserRoles.WilcoLabo], []);
        HashSet<string> functions = [Capabilities.Infrastructure];

        var refused = await Assert.ThrowsAsync<ApiException>(() =>
            tokens.CreateAsync(owner, "Borne", new ApiTokenCreateRequest { Name = "borne", Scope = "vms:w" }, functions, AppUser.System, CancellationToken.None));
        var http = await _Client.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = "inconnu", Scope = "vms:x" });

        Assert.Multiple(() =>
        {
            Assert.That(refused!.Message, Is.EqualTo(Messages.Error_ApiToken_ScopeBeyond));
            Assert.That(http.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        });
    }

    [Test]
    public async Task List_WhenPersonLostARight_ShouldMarkItLostAndTheTokenLoseIt()
    {
        var tokens = _Factory.Services.GetRequiredService<IApiTokenService>();
        var owner = new AccessInputs("dev-perdu@example.com", "perdu@example.com", [UserRoles.WilcoLabo], []);
        var user = AppUser.System with { Id = owner.PrincipalId };
        HashSet<string> before = [Capabilities.ClientsView, Capabilities.LaboUse];
        var created = await tokens.CreateAsync(owner, "Perdu", new ApiTokenCreateRequest { Name = "perdu", Scope = "clients:r,labo:w" }, before, user,
            CancellationToken.None);
        using var client = TokenClient(created.Token);

        var list = await tokens.ListAsync(user, new HashSet<string> { Capabilities.LaboUse }, CancellationToken.None);
        var clients = await client.GetAsync("/api/clients");

        Assert.Multiple(() =>
        {
            Assert.That(list.Tokens.Single(t => t.Id == created.Info.Id).Lost, Is.EquivalentTo(new[] { "clients:r" }));
            Assert.That(clients.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "la personne n'a pas ce droit : le jeton non plus");
        });
    }

    [Test]
    public async Task UpdateScope_WhenWidenedWithinThePerson_ShouldApplyAndAudit()
    {
        var created = await CreateAsync("elargi", ApiTokenScopes.ReadAll);

        var response = await _Client.PutAsJsonAsync($"/api/me/tokens/{created.Info.Id}/scope", new ApiTokenScopeRequest { Scope = ApiTokenScopes.WriteAll });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<ApiTokenDto>>(ApiFactory.Json);
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        var audited = await db.AuditLog.AnyAsync(a => a.Action == AuditActions.ApiTokenScope && a.EntityName == "elargi");

        Assert.Multiple(() =>
        {
            Assert.That(body!.Data!.Scope, Is.EqualTo(ApiTokenScopes.WriteAll), body.Error?.Message);
            Assert.That(audited, Is.True);
        });
    }

    private HttpClient TokenClient(string token)
    {
        var client = _Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private async Task<ApiTokenCreatedDto> CreateAsync(string name, string? scope)
    {
        var response = await _Client.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = name, Days = 7, Scope = scope });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<ApiTokenCreatedDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);
}
