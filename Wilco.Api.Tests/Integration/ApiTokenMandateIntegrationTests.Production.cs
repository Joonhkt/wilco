using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Mandate on a production: given with the code, read back without it, and never for an action that gives root.</summary>
public sealed partial class ApiTokenMandateIntegrationTests
{
    [Test]
    public async Task Challenge_WhenAnActionGivesRoot_ShouldRefuseAndNeverOfferIt()
    {
        var created = await PostAsync<ApiTokenCreatedDto>("/api/me/tokens",
            new ApiTokenCreateRequest { Name = "mdt-root", Days = 7, Scope = ApiTokenScopes.WriteAll + "," + ApiTokenScopes.CommandsGrant });
        Assert.That(created.Success, Is.True, created.Error?.Message);
        var id = created.Data!.Info.Id;

        var offered = (await ListAsync(id)).Gestures.Select(g => g.Id).ToList();
        var response = await _Client.PostAsJsonAsync($"/api/me/tokens/{id}/mandates/challenge", Request([TokenArmingRules.Command]));

        Assert.Multiple(() =>
        {
            Assert.That(offered, Does.Contain(TokenArmingRules.Start).And.Not.Contain(TokenArmingRules.Command));
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        });
    }

    [Test]
    public async Task Covers_WhenAnOldMandateHoldsAFreeCommand_ShouldIgnoreItForTheCommandOnly()
    {
        var created = await PostAsync<ApiTokenCreatedDto>("/api/me/tokens",
            new ApiTokenCreateRequest { Name = "mdt-ancien", Days = 7, Scope = ApiTokenScopes.WriteAll + "," + ApiTokenScopes.CommandsGrant });
        var id = created.Data!.Info.Id;
        var owner = await OwnerAsync(id);
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.ApiTokenMandates.Add(new ApiTokenMandateRow
            {
                TokenId = id, Gestures = $"{TokenArmingRules.Command},{TokenArmingRules.Start}", GroupId = _Group.Id, GroupName = _Group.Name, GiverId = owner,
                GiverLogin = "tester@example.com", StartsAt = DateTimeOffset.UtcNow.AddDays(-1), EndsAt = DateTimeOffset.UtcNow.AddDays(30)
            });
            await db.SaveChangesAsync();
        }

        await using var scope = _Factory.Services.CreateAsyncScope();
        var mandates = scope.ServiceProvider.GetRequiredService<IApiTokenMandates>();
        var key = new AppUser(owner, "tester@example.com", [], null, null) { TokenId = id };
        var start = await mandates.CoversAsync(key, _Record, TokenArmingRules.Start, 107, CancellationToken.None);
        var command = await mandates.CoversAsync(key, _Record, TokenArmingRules.Command, 107, CancellationToken.None);

        Assert.That((start, command), Is.EqualTo((true, false)));
    }

    /// <summary>A mandate given with a code by an earlier version still holds; the one given now says that it touches a production.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task Covers_WhenTheMandateWasGivenWithACode_ShouldHold(bool before)
    {
        var (key, id) = await KeyAsync("mdt-code-" + before);
        key.Dispose();
        await GiveAsync(id, [TokenArmingRules.Start]);
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var given = await db.ApiTokenMandates.Where(m => m.TokenId == id).Select(m => m.Signed).SingleAsync();
        if (before)
            await db.ApiTokenMandates.Where(m => m.TokenId == id).ExecuteUpdateAsync(set => set.SetProperty(m => m.Signed, false));

        await using var scope = _Factory.Services.CreateAsyncScope();
        var user = new AppUser(await OwnerAsync(id), "tester@example.com", [], null, null) { TokenId = id };
        var covers = await scope.ServiceProvider.GetRequiredService<IApiTokenMandates>().CoversAsync(user, _Record, TokenArmingRules.Start, 107, CancellationToken.None);

        Assert.That((given, covers), Is.EqualTo((true, true)));
    }
}
