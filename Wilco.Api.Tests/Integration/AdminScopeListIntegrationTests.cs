using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Infra admin checklist (Permissions page): saving applies the difference through the existing API, one assignment per
///     checked datacenter, a single "all" one for the global scope. Separate class: granting "all" adds an admin, which would skew neighboring tests.
/// </summary>
[TestFixture]
public sealed class AdminScopeListIntegrationTests
{
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private ApiFactory _Factory = null!;
    private HttpClient _Admin = null!;
    private DatacenterDto _A = null!;
    private DatacenterDto _B = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local",
            ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key),
            ["Authentication:ReservedLogins"] = "admin"
        });
        await _Factory.InitializeFakePveAsync(o => o with { Seed = FakePveState.MetzSeed });
        _Admin = _Factory.CreateClient();
        var now = DateTime.UtcNow;
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = LocalAuth.Issuer, Audience = LocalAuth.Audience,
            Claims = new Dictionary<string, object> { ["sub"] = "local:admin", ["preferred_username"] = "admin", ["roles"] = new[] { UserRoles.DevOps } },
            NotBefore = now, IssuedAt = now, Expires = now + LocalAuth.TokenLifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(_Key), SecurityAlgorithms.HmacSha256)
        });
        _Admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        _A = await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("DC A", DatacenterProtection.Test));
        _B = await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("DC B", DatacenterProtection.Test));
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Save_WhenTwoDatacentersThenGlobalAreChecked_ShouldGiveOneAssignmentPerDatacenterThenOneGlobal()
    {
        var created = await SendAsync<TemporaryPasswordDto>(HttpMethod.Post, "/api/rights/users", new UserUpsertRequest { Login = "adm-list", DisplayName = "adm-list" });
        var id = created.User.Id;

        // "Check all": both datacenters, one assignment each (through their default group), never the global one.
        await ApplyAsync(id, SelectionRules.CheckAllChoice<string>(new HashSet<string>(),
            [new(AdminScopeRules.Global, "Global") { Apart = true }, new(_A.Id, _A.Name), new(_B.Id, _B.Name)]));
        var two = await OwnAssignmentsAsync(id);

        // The global one instead: a single "all" assignment, both datacenters removed.
        await ApplyAsync(id, new HashSet<string> { AdminScopeRules.Global });
        var one = await OwnAssignmentsAsync(id);

        Assert.Multiple(() =>
        {
            Assert.That(two.Select(a => (a.ScopeType, a.ScopeId)), Is.EquivalentTo(new[]
            {
                (ScopeType.Group, (string?)ObjectGroupRules.BuiltInId(_A.Id)), (ScopeType.Group, ObjectGroupRules.BuiltInId(_B.Id)),
            }));
            Assert.That(one.Select(a => a.ScopeType), Is.EqualTo(new[] { ScopeType.All }));
        });
    }

    private async Task ApplyAsync(string principalId, IReadOnlySet<string> wanted)
    {
        var change = AdminScopeRules.Diff(await OwnAssignmentsAsync(principalId), wanted);
        foreach (var key in change.Add)
            await SendAsync<AssignmentDto>(HttpMethod.Post, "/api/rights/assignments",
                AdminScopeRules.Request(PrincipalType.User, principalId, key, key == _A.Id ? _A.Name : _B.Name));
        foreach (var assignment in change.Remove)
            await SendAsync<RevokeResultDto>(HttpMethod.Delete, $"/api/rights/assignments/{assignment.Id}", new { });
    }

    private async Task<IReadOnlyList<AssignmentDto>> OwnAssignmentsAsync(string principalId) =>
        [.. (await SendAsync<IReadOnlyList<AssignmentDto>>(HttpMethod.Get, "/api/rights/assignments", null))
            .Where(a => a.PrincipalId == principalId && a.Profile == Profiles.AdminInfra)];

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object? payload)
    {
        using var request = new HttpRequestMessage(method, url);
        if (payload is not null)
            request.Content = JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json);
        var response = await _Admin.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, $"{method} {url} : {(int)response.StatusCode} {body?.Error?.Message}");
        return body!.Data!;
    }
}
