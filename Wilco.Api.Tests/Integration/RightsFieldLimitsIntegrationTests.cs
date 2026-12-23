using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Rights and accounts: a field that is too long is refused with a 400 before the database, an unknown identifier has its own message, a value that is too
/// long and gets through is a 400, not a 500.</summary>
[TestFixture]
public sealed class RightsFieldLimitsIntegrationTests
{
    private ApiFactory _Factory = null!;
    private WebApplicationFactory<Program> _Api = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        var labo = Substitute.For<ILaboService>();
        labo.AddKeyAsync(Arg.Any<LaboSshKeyRequest>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns<Task<LaboSshKeyDto>>(_ =>
            throw new DbUpdateException("save failed",
                new PostgresException("value too long for type character varying(128)", "ERROR", "ERROR", PostgresErrorCodes.StringDataRightTruncation)));
        _Api = _Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton(labo)));
        _Client = _Api.CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Api.DisposeAsync();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task LinkGroup_WhenTheSourceIsTooLong_ShouldAnswer400WithTheMax()
    {
        var response = await _Client.PostAsJsonAsync("/api/rights/linked-groups",
            new LinkGroupRequest { Key = "g-long", Name = "Source longue", Source = new string('s', 300), Profile = "Lecteur" }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<LinkedGroupDto>>(ApiFactory.Json))!;

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body.Error!.Message, Does.Contain("40"));
        });
    }

    [Test]
    public async Task PbsIdentities_WhenTheServerIsUnknown_ShouldNameAPbsServer()
    {
        var response = await _Client.GetAsync("/api/pbs/serveur-inconnu/identities");
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<IdentitiesDto>>(ApiFactory.Json))!;

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(body.Error!.Message, Does.StartWith("Serveur PBS").And.Contain("introuvable"));
        });
    }

    [Test]
    public async Task AnyEndpoint_WhenTheDatabaseRefusesAValueAsTooLong_ShouldAnswer400WithoutSqlDetail()
    {
        var response = await _Client.PostAsJsonAsync("/api/me/ssh-keys", new LaboSshKeyRequest { Line = "x" }, ApiFactory.Json);
        var text = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), text);
            Assert.That(text, Does.Contain("trop longue").And.Not.Contain("varying").And.Not.Contain("character"));
        });
    }
}
