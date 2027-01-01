using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Mcp;
using Wilco.Api.Services;
using Wilco.Api.Services.PublicAddress;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Arming requests of a key on a PBS server or a client: same link, decided
///     under the rights of the target's Arm button, the approval being valid for it only; the earlier requests read as "datacenter".
/// </summary>
public sealed partial class McpArmingCodeIntegrationTests
{
    [Test]
    public async Task TokenArmingRequest_WhenTheTargetIsAPbs_ShouldBeGrantedOnlyByAPersonArmedOnThatPbs()
    {
        var pbs = await CreatePbsAsync("PBS prod armement");
        var other = await CreatePbsAsync("PBS prod autre");
        var service = _Factory.Services.GetRequiredService<TokenArmingService>();
        var servers = _Factory.Services.GetRequiredService<IPbsServerRepository>();
        var record = (await servers.GetAsync(pbs.Id, CancellationToken.None))!;
        var user = await TokenUserAsync();
        var request = await service.CreateForToolAsync(pbs.Id, new TokenArmingRequestCreate { Gestures = [TokenArmingRules.HealthFix], Names = ["store1 → prune"] }, user,
            CancellationToken.None, TokenArmingTarget.Pbs);

        var viaDatacenter = await _Client.PostAsync($"/api/datacenters/{pbs.Id}/arming-requests/{request.Id}/grant", null);
        var viaOtherPbs = await _Client.PostAsync($"/api/pbs/{other.Id}/arming-requests/{request.Id}/grant", null);
        var page = await _Client.GetFromJsonAsync<ApiResponse<TokenArmingRequestDto>>($"/api/pbs/{pbs.Id}/arming-requests/{request.Id}", ApiFactory.Json);
        var granted = await DecideAsync($"/api/pbs/{pbs.Id}/arming-requests/{request.Id}/grant");
        var found = await service.FindForToolAsync(record, TokenArmingRules.HealthFix, null, "store1 → prune", null, user, CancellationToken.None, TokenArmingTarget.Pbs);
        var otherObject = await service.FindForToolAsync(record, TokenArmingRules.HealthFix, null, "store2 → prune", null, user, CancellationToken.None, TokenArmingTarget.Pbs);

        Assert.Multiple(() =>
        {
            Assert.That(request.TargetKind, Is.EqualTo(TokenArmingTarget.Pbs));
            Assert.That(request.TargetName, Is.EqualTo("PBS prod armement"), "la page montre le serveur PBS, pas un datacenter");
            Assert.That(viaDatacenter.IsSuccessStatusCode, Is.False, "les routes d'un datacenter ne décident pas d'une demande PBS");
            Assert.That(viaOtherPbs.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "ni celles d'un autre serveur");
            Assert.That(page!.Data!.CanDecide, Is.True, "« Opérer les PBS » sur ce serveur : peut décider");
            Assert.That(granted.State, Is.EqualTo(TokenArmingState.Granted));
            Assert.That(found?.State, Is.EqualTo(TokenArmingState.Granted), "l'accord vaut pour ce geste sur ce serveur");
            Assert.That(otherObject, Is.Null, "pas pour un autre datastore");
        });
    }

    [Test]
    public async Task RunArmedAsync_WhenThePbsIsNotArmed_ShouldReturnTheLinkAndDoNothing()
    {
        var pbs = await CreatePbsAsync("PBS prod porte");
        var record = (await _Factory.Services.GetRequiredService<IPbsServerRepository>().GetAsync(pbs.Id, CancellationToken.None))!;
        var user = await TokenUserAsync();
        var arming = _Factory.Services.GetRequiredService<IArmingService>();
        var users = Substitute.For<ICurrentUserAccessor>();
        users.Current.Returns(user);
        var settings = _Factory.Services.GetRequiredService<ISettingsService>();
        using var limits = new McpRateLimits(settings);
        var gate = new InfraMcpGate(null!, users, arming, _Factory.Services.GetRequiredService<TokenArmingService>(), Substitute.For<IInventoryService>(),
            Substitute.For<IDatacenterService>(), Substitute.For<IHealthService>(), settings, _Factory.Services.GetRequiredService<IAuditService>(),
            Substitute.For<IHttpContextAccessor>(), Substitute.For<IPublicAddress>(), limits, TimeProvider.System);
        McpGesture[] gesture = [new(record, TokenArmingRules.HealthFix, null, "store1 → prune", Kind: TokenArmingTarget.Pbs)];
        var acted = 0;
        var armedInside = false;
        Task<int> Act()
        {
            acted++;
            armedInside = arming.IsArmed(user.ArmingId, record);
            return Task.FromResult(acted);
        }

        string? first = null, again = null;
        try { await gate.RunArmedAsync(gesture, Act, CancellationToken.None); }
        catch (McpArmingNeededException ex) { first = ex.Message; }
        try { await gate.RunArmedAsync(gesture, Act, CancellationToken.None); }
        catch (McpArmingNeededException ex) { again = ex.Message; }
        var actedBefore = acted;
        TokenArmingRequestRow request;
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
            request = await db.TokenArmingRequests.AsNoTracking().SingleAsync(r => r.DatacenterId == pbs.Id);
        await DecideAsync($"/api/pbs/{pbs.Id}/arming-requests/{request.Id}/grant");
        await gate.RunArmedAsync(gesture, Act, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(actedBefore, Is.Zero, "PBS de production pas armé : rien n'est fait");
            Assert.That(first, Does.Contain($"/arming/pbs/{pbs.Id}/{request.Id}").And.Contain("PBS prod porte"), "le lien de la page du serveur PBS");
            Assert.That(again, Does.Contain($"/arming/pbs/{pbs.Id}/{request.Id}"), "rappelé avant le clic : la même demande, pas une seconde");
            Assert.That(request.TargetKind, Is.EqualTo(TokenArmingTarget.Pbs));
            Assert.That(acted, Is.EqualTo(1), "accordée : l'outil agit");
            Assert.That(armedInside, Is.True, "le veto du serveur PBS voit l'accord pendant le geste");
            Assert.That(arming.IsArmed(user.ArmingId, record), Is.False, "et plus après");
        });
    }

    /// <summary>Approval ended while the action was running: part of it may be done, its preview is not given back.</summary>
    [Test]
    public async Task RunArmedAsync_WhenTheArmingEndsDuringTheAction_ShouldNotGiveThePreviewBack()
    {
        var pbs = await CreatePbsAsync("PBS prod coupe");
        var record = (await _Factory.Services.GetRequiredService<IPbsServerRepository>().GetAsync(pbs.Id, CancellationToken.None))!;
        var users = Substitute.For<ICurrentUserAccessor>();
        var user = await TokenUserAsync();
        users.Current.Returns(user);
        var settings = _Factory.Services.GetRequiredService<ISettingsService>();
        using var limits = new McpRateLimits(settings);
        var gate = new InfraMcpGate(null!, users, _Factory.Services.GetRequiredService<IArmingService>(), _Factory.Services.GetRequiredService<TokenArmingService>(),
            Substitute.For<IInventoryService>(), Substitute.For<IDatacenterService>(), Substitute.For<IHealthService>(), settings,
            _Factory.Services.GetRequiredService<IAuditService>(), Substitute.For<IHttpContextAccessor>(), Substitute.For<IPublicAddress>(), limits, TimeProvider.System);
        McpGesture[] gesture = [new(record, TokenArmingRules.HealthFix, null, "store1 → prune", Kind: TokenArmingTarget.Pbs)];
        await Assert.ThrowsAsync<McpArmingNeededException>(() => gate.RunArmedAsync(gesture, () => Task.FromResult(0), CancellationToken.None));
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
            await DecideAsync($"/api/pbs/{pbs.Id}/arming-requests/{(await db.TokenArmingRequests.AsNoTracking().SingleAsync(r => r.DatacenterId == pbs.Id)).Id}/grant");
        var preview = McpPreviewRules.Id("purge", pbs.Id, ["store1"], null, false);
        var call = McpPreviewRules.BeginCall();
        McpPreviewRules.Check(preview, preview);

        await Assert.CatchAsync<ModelContextProtocol.McpException>(() => gate.RunArmedAsync(gesture,
            Task<int> () => throw Wilco.Api.Exceptions.ApiException.Locked("Accord terminé", pbs.Name), CancellationToken.None));
        // What the tool filter does with any error of a tool.
        call.Release();

        McpPreviewRules.BeginCall();
        Assert.Throws<McpPreviewReplayException>(() => McpPreviewRules.Check(preview, preview));
    }

    [Test]
    public async Task ClientArming_WhenAToolGrantIsActive_ShouldAllowOnlyThatClient()
    {
        var put = await _Client.PutAsJsonAsync($"/api/settings/{ClientsSettings.Datacenters.Key}",
            new SettingUpdateRequest { Value = _Production.Name });
        Assert.That(put.IsSuccessStatusCode, Is.True, "datacenter de production porteur de clients");
        await CreateClientAsync("arma");
        await CreateClientAsync("armb");
        var service = _Factory.Services.GetRequiredService<TokenArmingService>();
        var record = (await _Factory.Services.GetRequiredService<IDatacenterRepository>().GetAsync(_Production.Id, CancellationToken.None))!;
        var user = await TokenUserAsync();
        var request = await service.CreateForToolAsync(_Production.Id, new TokenArmingRequestCreate { Gestures = [TokenArmingRules.HealthFix], Names = ["maj → appliquer"] }, user,
            CancellationToken.None, TokenArmingTarget.Client, "arma");

        var viaOther = await _Client.PostAsync($"/api/clients/armb/arming-requests/{request.Id}/grant", null);
        var granted = await DecideAsync($"/api/clients/arma/arming-requests/{request.Id}/grant");
        var forA = await service.FindForToolAsync(record, TokenArmingRules.HealthFix, null, "maj → appliquer", null, user, CancellationToken.None, TokenArmingTarget.Client, "arma");
        var forB = await service.FindForToolAsync(record, TokenArmingRules.HealthFix, null, "maj → appliquer", null, user, CancellationToken.None, TokenArmingTarget.Client, "armb");
        var forDatacenter = await service.FindForToolAsync(record, TokenArmingRules.HealthFix, null, "maj → appliquer", null, user, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(request.TargetName, Is.EqualTo("Client arma"));
            Assert.That(viaOther.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "la demande d'un client n'existe pas sous un autre");
            Assert.That(granted.State, Is.EqualTo(TokenArmingState.Granted));
            Assert.That(forA?.State, Is.EqualTo(TokenArmingState.Granted));
            Assert.That(forB, Is.Null, "l'accord ne vaut pas pour un autre client");
            Assert.That(forDatacenter, Is.Null, "ni pour le datacenter du client");
        });
    }

    [Test]
    public async Task TokenArmingRequest_WhenOldRowsHaveNoKind_ShouldReadThemAsDatacenter()
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        // Row written as before the column (no value for the target): the database sets "Datacenter".
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO token_arming_requests (token_id, token_name, owner_id, owner_login, datacenter_id, datacenter_name, gestures, vm_ids, vm_names, minutes, state, created_at, expires_at) " +
            "VALUES (999, 'ancienne', 'dev', 'dev', {0}, 'Prod', 'start', '', '', 15, 'Expired', now(), now())", _Production.Id);
        var row = await db.TokenArmingRequests.AsNoTracking().SingleAsync(r => r.TokenName == "ancienne");

        Assert.Multiple(() =>
        {
            Assert.That(row.TargetKind, Is.EqualTo(TokenArmingTarget.Datacenter));
            Assert.That(row.TargetId, Is.Null);
        });
    }

    private async Task<DatacenterDto> CreatePbsAsync(string name)
    {
        var response = await _Client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer(name, DatacenterProtection.Production));
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private async Task CreateClientAsync(string code)
    {
        using var pve = _Factory.CreateFakePveClient();
        (await pve.PostAsync("api2/json/pools", new FormUrlEncodedContent(new Dictionary<string, string> { ["poolid"] = code }))).Dispose();
        var response = await _Client.PostAsJsonAsync("/api/clients-registry",
            new ClientUpsertRequest { Code = code, Name = "Client " + code, DatacenterId = _Production.Id, Pool = code });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<ClientDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
    }

    private Task<TokenArmingRequestDto> DecideAsync(string url) => ArmingApproval.GrantAsync(_Client, url);

    /// <summary>The person of the "claude-code" key, seen as the API sees them on a call with this key.</summary>
    private async Task<AppUser> TokenUserAsync()
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var token = await db.ApiTokens.AsNoTracking().SingleAsync(t => t.Name == "claude-code");
        return new AppUser(token.OwnerId, token.OwnerLogin, TokenArmingRules.SplitText(token.Roles), "127.0.0.1", null) { TokenId = token.Id };
    }
}
