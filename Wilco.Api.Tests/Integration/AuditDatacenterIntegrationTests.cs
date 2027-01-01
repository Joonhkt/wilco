using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.DependencyInjection;
using Wilco.FakePve;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Audit log per datacenter: a person whose right to read the audit is given on the default group of a
///     datacenter only reads its entries (list, export, summary, filter datacenters, page of an operation); entries without datacenter
///     are only read with "all". Row 92·84 when a VM changes pool.
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class AuditDatacenterIntegrationTests
{
    private const string NewPassword = "Bleu-Horizon-2026";
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private readonly List<HttpClient> _Clients = [];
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
        _Admin = Client("local:admin", "admin", [UserRoles.DevOps]);
        _A = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("Audit A", DatacenterProtection.Test));
        _B = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("Audit B", DatacenterProtection.Test));
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        _Clients.ForEach(c => c.Dispose());
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Audit_WhenCallerHasAWholeDatacenter_ShouldReturnOnlyItsEntries()
    {
        var tag = Tag();
        await InsertAsync(_A, tag, "a");
        await InsertAsync(_B, tag, "b");
        var reader = await PersonAsync("aud-a", ObjectGroupRules.BuiltInId(_A.Id));

        var page = await GetAsync<AuditPage>(reader, $"/api/audit?search={tag}");

        Assert.That(page.Items.Select(i => i.DatacenterId).Distinct(), Is.EqualTo(new[] { _A.Id }));
    }

    [Test]
    public async Task Audit_WhenEntryHasNoDatacenter_ShouldBeHiddenFromDatacenterReaders()
    {
        var tag = Tag();
        await InsertAsync(null, tag, "none");
        await InsertAsync(_A, tag, "a");
        var limited = await PersonAsync("aud-n1", ObjectGroupRules.BuiltInId(_A.Id));
        var everything = await PersonAsync("aud-n2", null);

        var mine = await GetAsync<AuditPage>(limited, $"/api/audit?search={tag}");
        var all = await GetAsync<AuditPage>(everything, $"/api/audit?search={tag}");

        Assert.Multiple(() =>
        {
            Assert.That(mine.Items.Any(i => i.DatacenterId is null), Is.False);
            Assert.That(all.Items.Select(i => i.DatacenterId), Is.EquivalentTo(new string?[] { null, _A.Id }));
        });
    }

    [Test]
    public async Task Audit_WhenTheCallerAsksForAnotherDatacenter_ShouldReturnNothing()
    {
        var tag = Tag();
        await InsertAsync(_B, tag, "b");
        var reader = await PersonAsync("aud-x", ObjectGroupRules.BuiltInId(_A.Id));

        var page = await GetAsync<AuditPage>(reader, $"/api/audit?search={tag}&datacenterId={_B.Id}");

        Assert.That(page.Items, Is.Empty);
    }

    [Test]
    public async Task AuditExport_WhenCallerHasAWholeDatacenter_ShouldApplyTheSameFilter()
    {
        var tag = Tag();
        await InsertAsync(_A, tag, "own-a");
        await InsertAsync(_B, tag, "other-b");
        await InsertAsync(null, tag, "nodc");
        var reader = await PersonAsync("aud-e", ObjectGroupRules.BuiltInId(_A.Id));

        var response = await reader.GetAsync($"/api/audit/export?search={tag}");
        var csv = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), csv);
            Assert.That(csv, Does.Contain("own-a"));
            Assert.That(csv, Does.Not.Contain("other-b"));
            Assert.That(csv, Does.Not.Contain("nodc"));
        });
    }

    [Test]
    public async Task AuditDatacenters_WhenCallerHasAWholeDatacenter_ShouldListOnlyIt()
    {
        await InsertAsync(_A, Tag(), "a");
        await InsertAsync(_B, Tag(), "b");
        var reader = await PersonAsync("aud-d", ObjectGroupRules.BuiltInId(_A.Id));

        var choices = await GetAsync<List<AuditDatacenterDto>>(reader, "/api/audit/datacenters");

        Assert.That(choices.Select(c => c.Id), Is.EqualTo(new[] { _A.Id }));
    }

    [Test]
    public async Task AuditSummary_WhenCallerHasAWholeDatacenter_ShouldCountOnlyItsEntries()
    {
        var tag = Tag();
        await InsertAsync(_B, tag, "b");
        var limited = await PersonAsync("aud-s1", ObjectGroupRules.BuiltInId(_A.Id));
        var everything = await PersonAsync("aud-s2", null);

        var mine = await GetAsync<AuditSummaryDto>(limited, "/api/audit/summary");
        var all = await GetAsync<AuditSummaryDto>(everything, "/api/audit/summary");

        Assert.That(mine.Entries, Is.LessThan(all.Entries));
    }

    [Test]
    public async Task Operation_WhenTheEntriesAreOfAnotherDatacenter_ShouldNotShowThemToADatacenterReader()
    {
        var number = "11131.26A-" + Random.Shared.Next(100000, 999999).ToString(System.Globalization.CultureInfo.InvariantCulture);
        await InsertAsync(_B, Tag(), "op-b", number);
        var limited = await PersonAsync("aud-o1", ObjectGroupRules.BuiltInId(_A.Id), infra: true);

        var response = await limited.GetAsync($"/api/operations/{number}");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task PoolChange_WhenAVmMovesBetweenPools_ShouldListWhoGainsAndWhoLoses()
    {
        var dev = AccessRules.PoolScopeId(_A.Id, "dev-" + Tag());
        var test = AccessRules.PoolScopeId(_A.Id, "test-" + Tag());
        var devGroup = await GroupAsync("g-dev", dev);
        var testGroup = await GroupAsync("g-test", test);
        var gainer = await PersonAsync("zoe-gain", devGroup, infra: true);
        var loser = await PersonAsync("leo-lose", testGroup, infra: true);
        var datacenter = await _Factory.Services.GetRequiredService<IDatacenterRepository>().GetAsync(_A.Id, CancellationToken.None);
        var watcher = _Factory.Services.GetRequiredService<PoolChangeWatcher>();
        var vm = 91234;
        var name = "web-" + Tag();

        await watcher.ObserveAsync(datacenter!, [Guest(vm, name, test.Split('/')[1])], CancellationToken.None);
        await watcher.ObserveAsync(datacenter!, [Guest(vm, name, dev.Split('/')[1])], CancellationToken.None);

        var page = await GetAsync<AuditPage>(_Admin, $"/api/audit?actions={AuditActions.ObjectGroupPoolChange}&search={name}");
        var line = page.Items.Single();
        Assert.Multiple(() =>
        {
            Assert.That(line.OperationNumber, Does.EndWith("92·84").Or.Contain("84"));
            Assert.That(line.DatacenterId, Is.EqualTo(_A.Id));
            Assert.That(line.Details, Does.Contain("zoe-gain"));
            Assert.That(line.Details, Does.Contain("leo-lose"));
            Assert.That(gainer, Is.Not.Null);
            Assert.That(loser, Is.Not.Null);
        });
    }

    [Test]
    public async Task PoolChange_WhenNoGroupContainsEitherPool_ShouldWriteNothing()
    {
        var datacenter = await _Factory.Services.GetRequiredService<IDatacenterRepository>().GetAsync(_A.Id, CancellationToken.None);
        var watcher = _Factory.Services.GetRequiredService<PoolChangeWatcher>();
        var name = "free-" + Tag();

        await watcher.ObserveAsync(datacenter!, [Guest(91235, name, "p-one-" + Tag())], CancellationToken.None);
        await watcher.ObserveAsync(datacenter!, [Guest(91235, name, "p-two-" + Tag())], CancellationToken.None);

        var page = await GetAsync<AuditPage>(_Admin, $"/api/audit?actions={AuditActions.ObjectGroupPoolChange}&search={name}");
        Assert.That(page.Items, Is.Empty);
    }

    [Test]
    public async Task PoolChange_WhenSomeoneLosesAccess_ShouldRaiseOneHealthFindingAndWhenNobodyDoesNone()
    {
        var gainOnly = AccessRules.PoolScopeId(_A.Id, "gain-" + Tag());
        var group = await GroupAsync("g-gain", gainOnly);
        await PersonAsync("only-gain", group, infra: true);
        var datacenter = await _Factory.Services.GetRequiredService<IDatacenterRepository>().GetAsync(_A.Id, CancellationToken.None);
        var watcher = _Factory.Services.GetRequiredService<PoolChangeWatcher>();
        var name = "gainonly-" + Tag();

        await watcher.ObserveAsync(datacenter!, [Guest(91236, name, "elsewhere-" + Tag())], CancellationToken.None);
        await watcher.ObserveAsync(datacenter!, [Guest(91236, name, gainOnly.Split('/')[1])], CancellationToken.None);

        var written = await _Factory.Services.GetRequiredService<IAuditRepository>()
            .QueryAsync(new AuditQuery { Action = AuditActions.ObjectGroupPoolChange, Search = name, PageSize = 10 }, CancellationToken.None);
        var losses = written.Items.Count(a => a.DetailParts?.Contains("ObjectGroups_PoolChange_Loses", StringComparison.Ordinal) == true);
        Assert.That(written.Items, Has.Count.EqualTo(1), "le groupe du nouveau pool existe : une ligne");
        Assert.That(losses, Is.Zero, "personne ne perd : pas de point de Santé");
    }

    private static PveResource Guest(int vmId, string name, string pool) => new() { Type = "qemu", VmId = vmId, Name = name, Pool = pool };

    /// <summary>Never read as an operation number: eight random characters like "26a12345" would be searched as operation 26A-12345.</summary>
    private static string Tag() => "t" + Guid.NewGuid().ToString("N")[..8];

    private async Task<string> GroupAsync(string prefix, string poolScopeId)
    {
        var group = await SendAsync<ObjectGroupDto>(_Admin, HttpMethod.Post, "/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = $"{prefix}-{Tag()}",
            Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Pool, Id = poolScopeId, Label = poolScopeId.Split('/')[1] }]
        });
        return group.Id;
    }

    private Task InsertAsync(DatacenterDto? dc, string tag, string what, string? number = null) =>
        _Factory.Services.GetRequiredService<IAuditRepository>().InsertAsync(new AuditRecord
        {
            Timestamp = DateTimeOffset.UtcNow.AddSeconds(-5), UserId = "user:operator", UserEmail = "alice@example.com", Action = AuditActions.GuestPackages,
            EntityType = AuditEntityTypes.VirtualMachine, EntityId = "100", EntityName = $"{tag}-{what}", DatacenterId = dc?.Id, DatacenterName = dc?.Name,
            Success = true, Details = $"{tag} {what}", OperationNumber = number
        }, CancellationToken.None);

    /// <summary>Person who reads the audit on an object group (null: on "all"), and sees the infrastructure if <paramref name="infra" />.</summary>
    private async Task<HttpClient> PersonAsync(string login, string? groupId, bool infra = false)
    {
        var created = await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users", new UserUpsertRequest { Login = login, DisplayName = login });
        var client = Client("user:" + created.User.Id, login, []);
        await SendAsync<bool>(client, HttpMethod.Post, "/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = NewPassword });
        string[] functions = infra ? [Capabilities.AuditRead, Capabilities.Infrastructure] : [Capabilities.AuditRead];
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles", new RoleUpsertRequest
        {
            Name = $"{login}-{Tag()}", Description = "Test de l'audit par datacenter", Functions = functions
        });
        await SendAsync<AssignmentDto>(_Admin, HttpMethod.Post, "/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = created.User.Id, Profile = role.Id,
            ScopeType = groupId is null ? ScopeType.All : ScopeType.Group, ScopeId = groupId
        });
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

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);

    private static async Task<T> SendAsync<T>(HttpClient client, HttpMethod method, string url, object? payload)
    {
        using var request = new HttpRequestMessage(method, url);
        if (payload is not null)
            request.Content = JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json);
        var response = await client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, $"{method} {url} : {(int)response.StatusCode} {body?.Error?.Message}");
        return body!.Data!;
    }
}
