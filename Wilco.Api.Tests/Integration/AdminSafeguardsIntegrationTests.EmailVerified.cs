using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Tests.Integration;

/// <summary>Disabled admin with a new address: the action awaits another admin, the current address keeps its verification.</summary>
public sealed partial class AdminSafeguardsIntegrationTests
{
    [Test]
    public async Task UpdateUser_WhenConfirmationPending_ShouldKeepEmailVerified()
    {
        await ActiveAdminAsync("verif.autre", "verif.autre@example.com");
        var target = await AdminAsync("verif.cible", "verif.cible@example.com");
        await VerifyAddressAsync(target.Id);

        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/rights/users/{target.Id}")
        {
            Content = JsonContent.Create(new UserUpsertRequest { Login = target.Login, DisplayName = target.DisplayName, Email = "nouvelle@example.com", Enabled = false },
                options: ApiFactory.Json)
        };
        using var response = await _Admin.SendAsync(request);
        await using var db = await Db();
        var row = await db.Users.AsNoTracking().SingleAsync(u => u.Id == target.Id);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Accepted));
            Assert.That(row.Email, Is.EqualTo("verif.cible@example.com"), "rien n'est changé avant la confirmation");
            Assert.That(row.EmailVerifiedAt, Is.Not.Null, "l'adresse en place reste vérifiée");
        });
    }
}
