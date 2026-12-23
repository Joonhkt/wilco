using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Wilco.Api.Tests.Integration;
/// <summary>
///     PBS reads through MCP: the same scope as the screen (PbsController). A person member of the built-in group of a datacenter only sees
///     the namespaces where this datacenter writes ("pve-test"), neither the jobs nor the datastores of others, even with a "write everything"
///     key.
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class McpPbsPerimeterIntegrationTests
{
    private const string NewPassword = "Bleu-Horizon-2026";
    private const string Store = "backups";
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private readonly List<HttpClient> _Clients = [];
    private ApiFactory _Factory = null!;
    private HttpClient _Admin = null!;
    private DatacenterDto _Datacenter = null!;
    private DatacenterDto _Server = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local", ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key)
        });
        await _Factory.InitializeFakePveAsync(pve => pve with { PbsServer = "fake-pbs.test" }, pbs => pbs with { PbsNamespaces = ["pve-test", "pve-lyon"] });
        _Admin = Client("local:admin", "admin", [UserRoles.DevOps]);
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Admin, DatacenterProtection.Test);
        _Server = await Send<DatacenterDto>(_Admin, HttpMethod.Post, "/api/pbs", ApiFactory.FakePbsServer());
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        _Clients.ForEach(c => c.Dispose());
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task PbsReads_WhenTheKeyOwnerIsADatacenterMember_ShouldStayInThePerimeterLikeTheApi()
    {
        var all = await Get<PbsDatastoreContentDto>(_Admin, Url("content"));
        var adminOverview = await Get<PbsOverviewDto>(_Admin, $"/api/pbs/{_Server.Id}/overview");
        var other = all.Groups.First(g => g.Namespace == "pve-lyon");
        var ana = await UserAsync("ana", ObjectGroupRules.BuiltInId(_Datacenter.Id));
        var created = await Send<ApiTokenCreatedDto>(ana, HttpMethod.Post, "/api/me/tokens", new ApiTokenCreateRequest { Name = "cle-" + Guid.NewGuid().ToString("N")[..6], Days = 7, Scope = ApiTokenScopes.WriteAll });
        var apiContent = await Get<PbsDatastoreContentDto>(ana, Url("content"));
        var type = other.BackupType.ToString().ToLowerInvariant();
        var apiSnap = await ana.GetAsync(Url("snapshots") + $"?type={type}&backupId={other.BackupId}&ns=pve-lyon");
        var apiOverview = await Get<PbsOverviewDto>(ana, $"/api/pbs/{_Server.Id}/overview");

        await using var mcp = await ConnectAsync(created.Token);
        var content = await mcp.CallToolAsync("get_pbs_content", new Dictionary<string, object?> { ["id"] = _Server.Id, ["store"] = Store });
        var snaps = await mcp.CallToolAsync("get_pbs_snapshots", new Dictionary<string, object?>
            { ["id"] = _Server.Id, ["store"] = Store, ["type"] = type, ["backupId"] = other.BackupId, ["ns"] = "pve-lyon" });
        var overview = await mcp.CallToolAsync("get_pbs_overview", new Dictionary<string, object?> { ["id"] = _Server.Id });

        Assert.Multiple(() =>
        {
            Assert.That(apiContent.Groups.Select(g => g.Namespace), Does.Not.Contain("pve-lyon"), "l'API réduit le contenu");
            Assert.That(apiSnap.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "l'API refuse le namespace hors périmètre");
            Assert.That(content.IsError, Is.Not.True, Text(content));
            Assert.That(Text(content), Does.Not.Contain("pve-lyon"), "get_pbs_content : namespace hors périmètre");
            Assert.That(Text(content), Does.Contain("pve-test"), "get_pbs_content : namespace du datacenter");
            Assert.That(snaps.IsError, Is.True, "get_pbs_snapshots : namespace hors périmètre");
            Assert.That(overview.IsError, Is.Not.True, Text(overview));
            Assert.That(adminOverview.Jobs, Is.Not.Empty, "le faux PBS a des jobs");
            // A job outside the scope may carry the name of a visible datastore: its name comes back as many times as in the API page.
            var shown = InfraMcpRules.Describe(apiOverview, InfraMcpRules.Limit(null));
            Assert.That(adminOverview.Jobs.Count(j => apiOverview.Jobs.All(a => a.Id != j.Id)), Is.Positive, "un job hors périmètre");
            foreach (var job in adminOverview.Jobs.Where(j => apiOverview.Jobs.All(a => a.Id != j.Id)))
                Assert.That(Count(Text(overview), job.Id), Is.EqualTo(Count(shown, job.Id)), "get_pbs_overview : job hors périmètre " + job.Id);
        });
    }

    [Test]
    public async Task PbsReads_WhenTheKeyOwnerSeesEverything_ShouldKeepEveryNamespace()
    {
        var bea = await UserAsync("bea", null);
        var created = await Send<ApiTokenCreatedDto>(bea, HttpMethod.Post, "/api/me/tokens", new ApiTokenCreateRequest { Name = "cle-" + Guid.NewGuid().ToString("N")[..6], Days = 7, Scope = ApiTokenScopes.WriteAll });
        await using var mcp = await ConnectAsync(created.Token);
        var content = await mcp.CallToolAsync("get_pbs_content", new Dictionary<string, object?> { ["id"] = _Server.Id, ["store"] = Store });

        Assert.That(Text(content), Does.Contain("pve-lyon").And.Contain("pve-test"));
    }



    private async Task<McpClient> ConnectAsync(string token)
    {
        var http = _Factory.CreateClient();
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token }
        }, http, NullLoggerFactory.Instance, ownsHttpClient: true);
        return await McpClient.CreateAsync(transport);
    }

    private static int Count(string text, string part) => (text.Length - text.Replace(part, "", StringComparison.Ordinal).Length) / part.Length;

    private static string Text(CallToolResult result) => string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));

    private string Url(string tail) => $"/api/pbs/{_Server.Id}/datastores/{Store}/{tail}";

    private async Task<HttpClient> UserAsync(string name, string? groupId)
    {
        var created = await Send<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users",
            new UserUpsertRequest { Login = name + Guid.NewGuid().ToString("N")[..6], DisplayName = name });
        await Send<AssignmentDto>(_Admin, HttpMethod.Post, "/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = created.User.Id, Profile = Profiles.AdminInfra, ScopeType = groupId is null ? ScopeType.All : ScopeType.Group, ScopeId = groupId
        });
        var client = Client("user:" + created.User.Id, created.User.Login, []);
        await Send<bool>(client, HttpMethod.Post, "/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = NewPassword });
        return client;
    }

    private static Task<T> Get<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);

    private static async Task<T> Send<T>(HttpClient client, HttpMethod method, string url, object? payload)
    {
        using var request = new HttpRequestMessage(method, url) { Content = payload is null ? null : JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json) };
        var response = await client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, $"{method} {url} : {body.Error?.Message}");
        return body.Data!;
    }

    private HttpClient Client(string subject, string name, string[] roles)
    {
        var client = _Factory.CreateClient();
        var now = DateTime.UtcNow;
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = LocalAuth.Issuer,
            Audience = LocalAuth.Audience,
            Claims = new Dictionary<string, object> { ["sub"] = subject, ["preferred_username"] = name, ["roles"] = roles },
            NotBefore = now,
            IssuedAt = now,
            Expires = now + LocalAuth.TokenLifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(_Key), SecurityAlgorithms.HmacSha256)
        });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        _Clients.Add(client);
        return client;
    }
}
