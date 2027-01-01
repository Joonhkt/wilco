using System.Net;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Npgsql;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Audit that can no longer be written (its table refuses every row, the rest of the database works): sensitive actions are refused before
///     acting, by the API, by an MCP tool and by a background writer; disarming, revoking and signing out remain possible.
/// </summary>
[TestFixture]
public sealed class AuditOutageIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Production = null!;
    private DatacenterDto _Test = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        _Production = await ApiFactory.CreateDatacenterAsync(_Client);
        _Test = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [TearDown]
    public Task RestoreAuditAsync() => ExecuteAsync("ALTER TABLE audit_log DROP CONSTRAINT IF EXISTS outage");

    [Test]
    public async Task SensitiveAction_WhenTheAuditCannotBeWritten_ShouldBeRefusedBeforeActing()
    {
        var group = await DataAsync<GroupDto>(await _Client.PostAsJsonAsync("/api/rights/groups", new GroupUpsertRequest { Name = "Audit kept" }));
        var challenge = await _Client.GetChallengeAsync(ArmingHttp.DatacenterArming(_Production.Id));
        await BreakAuditAsync();

        var right = await _Client.PostAsJsonAsync("/api/rights/groups", new GroupUpsertRequest { Name = "Audit down" });
        var deletion = await _Client.DeleteAsync($"/api/rights/groups/{group.Id}");
        var secret = await _Client.PutAsJsonAsync("/api/ai/key", new { key = "sk-ant-" + new string('a', 40) });
        var (arming, _) = await _Client.PostArmAsync(ArmingHttp.DatacenterArming(_Production.Id), new ArmRequest { ChallengeId = challenge.ChallengeId, Code = challenge.Code });
        var body = await right.Content.ReadFromJsonAsync<ApiResponse<GroupDto>>(ApiFactory.Json);
        var groups = (await _Client.GetDataAsync<IReadOnlyList<GroupDto>>("/api/rights/groups")).Select(g => g.Name).ToList();
        var datacenter = await _Client.GetDataAsync<DatacenterDto>($"/api/datacenters/{_Production.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(new[] { right.StatusCode, deletion.StatusCode, secret.StatusCode, arming.StatusCode }, Is.All.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(body!.Error!.Code, Is.EqualTo("AUDIT_UNAVAILABLE"));
            Assert.That(groups, Does.Contain("Audit kept").And.Not.Contain("Audit down"), "nothing created nor deleted");
            Assert.That(datacenter.Arming.IsArmed, Is.False);
        });
    }

    // An export carries every secret under a password chosen by the caller; the others open an access or a way out.
    [Test]
    public async Task ExportOrNewAccess_WhenTheAuditCannotBeWritten_ShouldBeRefused()
    {
        await _Client.ArmAsync(_Production.Id);
        await BreakAuditAsync();

        var responses = new[]
        {
            await _Client.PostAsJsonAsync("/api/configuration/export", new { parts = ConfigurationParts.All, secrets = 1, password = "Export-Password-1" }),
            await _Client.PostAsJsonAsync("/api/walls/principal/links", new WallLinkCreateRequest("Screen")),
            await _Client.PostAsJsonAsync("/api/labo/admin/template-access", new { templateVmId = 9000, principalType = 0, principalId = "someone" }),
            await _Client.PutAsJsonAsync("/api/bell/destinations/webhook", new { format = 0, url = "https://hooks.example.test/out" }),
            await _Client.PutAsync("/api/bell/destinations/teams", null)
        };
        var codes = new List<string?>();
        foreach (var response in responses)
            codes.Add((await response.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json))?.Error?.Code);
        await _Client.DeleteAsync(ArmingHttp.DatacenterArming(_Production.Id));

        Assert.That(codes, Is.All.EqualTo("AUDIT_UNAVAILABLE"));
    }

    // Taking a role away is a withdrawal, except this one: it gives back all it was holding.
    [Test]
    public async Task RemoveBlockedRole_WhenTheAuditCannotBeWritten_ShouldBeRefused()
    {
        var person = await DataAsync<TemporaryPasswordDto>(await _Client.PostAsJsonAsync("/api/rights/users", new UserUpsertRequest { Login = "outage.blocked", DisplayName = "Blocked" }));
        var blocked = await GrantAsync(person.User.Id, Profiles.Bloque);
        var reader = await GrantAsync(person.User.Id, Profiles.LectureInfra);
        await BreakAuditAsync();

        var unblock = await _Client.DeleteAsync($"/api/rights/assignments/{blocked}");
        var withdraw = await _Client.DeleteAsync($"/api/rights/assignments/{reader}");
        var left = (await _Client.GetDataAsync<IReadOnlyList<AssignmentDto>>("/api/rights/assignments")).Where(a => a.PrincipalId == person.User.Id).Select(a => a.Id);

        Assert.Multiple(() =>
        {
            Assert.That((unblock.StatusCode, withdraw.StatusCode), Is.EqualTo((HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK)));
            Assert.That(left, Is.EqualTo(new[] { blocked }));
        });
    }

    [Test]
    public async Task DisarmAndRevoke_WhenTheAuditCannotBeWritten_ShouldStillAct()
    {
        await _Client.ArmAsync(_Production.Id);
        var token = await CreateTokenAsync("outage-revoked");
        await BreakAuditAsync();

        var disarm = await _Client.DeleteAsync(ArmingHttp.DatacenterArming(_Production.Id));
        var revoke = await _Client.DeleteAsync($"/api/me/tokens/{token.Info.Id}");
        var datacenter = await _Client.GetDataAsync<DatacenterDto>($"/api/datacenters/{_Production.Id}");
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var row = await db.ApiTokens.AsNoTracking().SingleAsync(t => t.Id == token.Info.Id);

        Assert.Multiple(() =>
        {
            Assert.That((disarm.StatusCode, revoke.StatusCode), Is.EqualTo((HttpStatusCode.OK, HttpStatusCode.OK)));
            Assert.That(datacenter.Arming.IsArmed, Is.False);
            Assert.That(row.RevokedAt, Is.Not.Null);
        });
    }

    [Test]
    public async Task ProxmoxWrite_WhenTheAuditCannotBeWritten_ShouldNeverReachProxmoxEvenOutsideARequest()
    {
        var datacenter = (await _Factory.Services.GetRequiredService<IDatacenterRepository>().GetAsync(_Test.Id, CancellationToken.None))!;
        var factory = _Factory.Services.GetRequiredService<IProxmoxClientFactory>();
        await BreakAuditAsync();

        var refusal = await Assert.CatchAsync<ApiException>(() => factory.CreateWriter(datacenter, AppUser.System)
            .PostAsync("pools", [new KeyValuePair<string, string?>("poolid", "outage")]));
        var pools = await factory.CreateReader(datacenter).GetEnvelopeAsync("pools");

        Assert.Multiple(() =>
        {
            Assert.That(refusal?.Code, Is.EqualTo("AUDIT_UNAVAILABLE"));
            Assert.That(pools.GetRawText(), Does.Not.Contain("outage"));
        });
    }

    [Test]
    public async Task McpTool_WhenTheAuditCannotBeWritten_ShouldRefuseAnActionAndStillRead()
    {
        var token = await CreateTokenAsync("outage-mcp");
        var http = _Factory.CreateClient();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "/mcp"), TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token.Token }
        }, http, NullLoggerFactory.Instance, ownsHttpClient: true));
        await BreakAuditAsync();

        var write = await mcp.CallToolAsync("set_setting", new Dictionary<string, object?> { ["key"] = "jobs.recents.max", ["value"] = "53" });
        var read = await mcp.CallToolAsync("list_datacenters", new Dictionary<string, object?>());
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var saved = await db.AppSettings.AsNoTracking().AnyAsync(s => s.Key == "jobs.recents.max");

        Assert.Multiple(() =>
        {
            Assert.That(write.IsError, Is.True, string.Concat(write.Content.OfType<TextContentBlock>().Select(c => c.Text)));
            Assert.That(saved, Is.False);
            Assert.That(read.IsError, Is.Not.True);
        });
    }

    /// <summary>Every new row of the audit is refused by the database; the rows already there are not checked.</summary>
    private Task BreakAuditAsync() => ExecuteAsync("ALTER TABLE audit_log ADD CONSTRAINT outage CHECK (false) NOT VALID");

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(_Factory.ConnectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private async Task<ApiTokenCreatedDto> CreateTokenAsync(string name) =>
        await DataAsync<ApiTokenCreatedDto>(await _Client.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = name, Days = 7, Scope = ApiTokenScopes.WriteAll }));

    private async Task<long> GrantAsync(string userId, string profile)
    {
        var response = await _Client.PostAsJsonAsync("/api/rights/assignments",
            new AssignmentRequest { PrincipalType = PrincipalType.User, PrincipalId = userId, Profile = profile });
        Assert.That(response.IsSuccessStatusCode, Is.True, await response.Content.ReadAsStringAsync());
        return (await _Client.GetDataAsync<IReadOnlyList<AssignmentDto>>("/api/rights/assignments")).Single(a => a.PrincipalId == userId && a.Profile == profile).Id;
    }

    private static async Task<T> DataAsync<T>(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }
}
