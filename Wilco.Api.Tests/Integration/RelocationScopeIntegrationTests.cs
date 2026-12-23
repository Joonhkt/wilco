using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Moving, scope of rights: "Back" stops the destination copy; a person who has "VM migration" at the source only
///     cannot stop it (the copy is outside their "migration" scope).
/// </summary>
[TestFixture]
public sealed class RelocationScopeIntegrationTests
{
    private const string NewPassword = "Bleu-Horizon-2026";
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private readonly List<HttpClient> _Clients = [];
    private ApiFactory _Factory = null!;
    private HttpClient _Admin = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local",
            ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key),
            ["Authentication:ReservedLogins"] = "admin",
            ["Wilco:SimulatedNodeShell"] = "true"
        });
        await _Factory.InitializeTwoFakePvesAsync();
        _Admin = Client("local:admin", "admin", [UserRoles.DevOps]);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        foreach (var client in _Clients.Where(c => c != _Admin))
            client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Return_WhenNoMigrationRightOnArrivalCopy_ShouldRefuse()
    {
        await RelocationIntegrationTests.PrepareAsync(_Factory, start: false);
        var paris = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("Paris", DatacenterProtection.Test));
        var lyon = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter2());
        var vmId = RelocationIntegrationTests.VmId;
        var job = await SendAsync<JobDto>(_Admin, HttpMethod.Post, "/api/relocations", new RelocateRequest
        {
            Targets = [new GuestTarget { DatacenterId = paris.Id, VmId = vmId }], DestinationId = lyon.Id, Storage = "ceph-vm",
            Nics = [new RelocationNicChoice { VmId = vmId, Key = "net0", Network = "vnet40", Ip = "172.22.40.21" }]
        });
        var moved = await _Admin.PollJobAsync(job.Id, 60, j => j.IsFinished || j.IsWaiting);
        var row = (await SendAsync<IReadOnlyList<RelocationDto>>(_Admin, HttpMethod.Get, $"/api/relocations/job/{job.Id}", null)).Single();
        // VM migration at the source, nothing of the kind at the destination (infrastructure only).
        var person = await PersonAsync("depart-seul", (paris, [Capabilities.Infrastructure, Capabilities.VmMigrate]), (lyon, [Capabilities.Infrastructure]));

        var back = await person.PostAsJsonAsync("/api/relocations/return", new RelocationIdsRequest { Ids = [row.Id] }, ApiFactory.Json);
        var copy = await RelocationIntegrationTests.GuestAsync(_Factory.CreateFakePve2Client(), vmId);
        var original = await RelocationIntegrationTests.GuestAsync(_Factory.CreateFakePveClient(), vmId);

        Assert.Multiple(() =>
        {
            Assert.That(moved.State, Is.EqualTo(JobState.Ok), string.Join(" | ", moved.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(back.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "la copie est hors de sa portée « migration »");
            Assert.That(copy.Status, Is.EqualTo("stopped"));
            Assert.That(original.Lock, Is.EqualTo("migrate"), "l'originale n'est ni déverrouillée ni démarrée");
        });
    }

    private async Task<HttpClient> PersonAsync(string login, params (DatacenterDto Datacenter, string[] Functions)[] grants)
    {
        var created = await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users", new UserUpsertRequest { Login = login, DisplayName = login });
        var client = Client("user:" + created.User.Id, login, []);
        await SendAsync<bool>(client, HttpMethod.Post, "/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = NewPassword });
        foreach (var (datacenter, functions) in grants)
        {
            var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles", new RoleUpsertRequest
            {
                Name = $"{login}-{Guid.NewGuid().ToString("N")[..8]}", Description = "Test de périmètre", Functions = functions
            });
            await _Factory.GrantAsync(_Admin, new AssignmentRequest
            {
                PrincipalType = PrincipalType.User, PrincipalId = created.User.Id, Profile = role.Id, ScopeType = ScopeType.Datacenter, ScopeId = datacenter.Id,
                ScopeLabel = datacenter.Name
            });
        }

        return client;
    }

    private HttpClient Client(string subject, string name, string[] roles)
    {
        var client = _Factory.CreateClient();
        var now = DateTime.UtcNow;
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = LocalAuth.Issuer, Audience = LocalAuth.Audience,
            Claims = new Dictionary<string, object> { ["sub"] = subject, ["preferred_username"] = name, ["roles"] = roles },
            NotBefore = now, IssuedAt = now, Expires = now + LocalAuth.TokenLifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(_Key), SecurityAlgorithms.HmacSha256)
        });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        _Clients.Add(client);
        return client;
    }

    private static async Task<T> SendAsync<T>(HttpClient client, HttpMethod method, string url, object? payload)
    {
        using var request = new HttpRequestMessage(method, url);
        if (payload is not null)
            request.Content = JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json);
        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, $"{method} {url} : {(int)response.StatusCode} {body?.Error?.Message}");
        return body!.Data!;
    }
}
