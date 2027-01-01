using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     PBS per datacenter: a role granted through an object group opens, in a PBS server, only the namespaces where the "pbs"
///     storages of its whole datacenters write, and the member servers or datastores. Server settings, jobs, reboot and
///     actions on the whole datastore: "all" or member server only. The fake cluster writes to "backups/pve-test"; "pve-lyon" is
///     someone else's space.
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class PbsDatacenterIntegrationTests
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
    public async Task Content_WhenTheDatacenterIsAMember_ShouldShowItsNamespaceOnly()
    {
        var all = await Get<PbsDatastoreContentDto>(_Admin, Url("content"));
        var ana = await UserAsync("ana", ObjectGroupRules.BuiltInId(_Datacenter.Id));

        var servers = await Get<IReadOnlyList<DatacenterDto>>(ana, "/api/pbs");
        var overview = await Get<PbsOverviewDto>(ana, $"/api/pbs/{_Server.Id}/overview");
        var content = await Get<PbsDatastoreContentDto>(ana, Url("content"));
        var lyon = await ana.GetAsync(Url("groups") + "?ns=pve-lyon");

        Assert.Multiple(() =>
        {
            Assert.That(all.Groups.Select(g => g.Namespace), Does.Contain("pve-lyon"), "le faux PBS a bien un autre namespace");
            Assert.That(servers.Select(s => s.Id), Is.EqualTo(new[] { _Server.Id }));
            Assert.That(overview.Datastores.Select(d => d.Name), Is.EqualTo(new[] { Store }));
            Assert.That(overview.Jobs, Is.Empty, "jobs du serveur : serveur entier seulement");
            Assert.That(content.Groups, Is.Not.Empty);
            Assert.That(content.Groups.Select(g => g.Namespace).Distinct(), Is.EqualTo(new[] { "pve-test" }));
            Assert.That(content.Namespaces, Does.Not.Contain("pve-lyon"));
            Assert.That(lyon.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        });
    }

    [Test]
    public async Task ServerGestures_WhenOnlyTheDatacenterIsAMember_ShouldBeRefused()
    {
        var ben = await UserAsync("ben", ObjectGroupRules.BuiltInId(_Datacenter.Id));

        var config = await ben.GetAsync($"/api/pbs/{_Server.Id}/config");
        var tasks = await ben.GetAsync($"/api/pbs/{_Server.Id}/tasks");
        var gc = await ben.PostAsync(Url("gc"), null);
        var prune = await ben.PostAsync(Url("prune"), null);
        var power = await ben.PostAsJsonAsync($"/api/pbs/{_Server.Id}/power", new PbsPowerRequest { Command = PbsPowerCommand.Reboot }, ApiFactory.Json);
        var remove = await ben.DeleteAsync($"/api/pbs/{_Server.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(config.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(tasks.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(gc.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "GC : le datastore entier");
            Assert.That(prune.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(power.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(remove.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task RunGroups_WhenTheGroupIsInAnotherNamespace_ShouldBeUnknownAndInsideShouldRun()
    {
        var all = await Get<PbsDatastoreContentDto>(_Admin, Url("content"));
        var mine = all.Groups.First(g => g.Namespace == "pve-test");
        var other = all.Groups.First(g => g.Namespace == "pve-lyon");
        var cid = await UserAsync("cid", ObjectGroupRules.BuiltInId(_Datacenter.Id));

        var outside = await cid.PostAsJsonAsync(Url("groups/run"), Verify(other), ApiFactory.Json);
        var inside = await cid.PostAsJsonAsync(Url("groups/run"), Verify(mine), ApiFactory.Json);
        var insideBody = await inside.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(outside.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(inside.StatusCode, Is.EqualTo(HttpStatusCode.OK), insideBody?.Error?.Message);
        });
    }

    [Test]
    public async Task RunGroups_WhenAnotherDatacenterWritesThere_ShouldOnlyLoseTheBackupsProvenToBeOfItsVms()
    {
        const string Kept = "/vzdump/extractconfig";
        var all = await Get<PbsDatastoreContentDto>(_Admin, Url("content") + "?refresh=true");
        var mine = all.Groups.First(g => g is { Namespace: "pve-test", BackupType: "vm", ProtectedCount: 0, Match.Kind: PbsMatchKind.Matched });
        await Send<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("Second", DatacenterProtection.Test));
        var gil = await UserAsync("gil", ObjectGroupRules.BuiltInId(_Datacenter.Id));
        var deletion = new PbsGroupsRequest
        {
            Action = PbsGroupAction.Delete, Confirm = $"vm/{mine.BackupId}",
            Groups = [new PbsGroupRef { Namespace = mine.Namespace, BackupType = mine.BackupType, BackupId = mine.BackupId }]
        };
        var config = $"/qemu/{mine.BackupId}/config";
        _Factory.Network.Tamper(config, """{"data":{"name":"web","smbios1":"uuid=0f7c2f5e-1111-4a4a-8b8b-000000000001"}}""");

        _Factory.Network.Tamper(Kept, """{"data":"name: web\nsmbios1: uuid=0f7c2f5e-1111-4a4a-8b8b-000000000002\n"}""");
        var ofAnother = await gil.PostAsJsonAsync(Url("groups/run"), deletion, ApiFactory.Json);
        _Factory.Network.Tamper(Kept, """{"data":"name: old\nsmbios1: uuid=0f7c2f5e-1111-4a4a-8b8b-000000000001\n"}""");
        var job = await Send<JobDto>(gil, HttpMethod.Post, Url("groups/run"), deletion);
        var done = await _Admin.WaitJobAsync(job.Id, 120);
        _Factory.Network.Untamper(Kept);
        _Factory.Network.Untamper(config);

        Assert.Multiple(() =>
        {
            Assert.That(ofAnother.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "that of the other datacenter");
            Assert.That(done.State, Is.EqualTo(JobState.Ok), "its own");
        });
    }

    [Test]
    public async Task Pbs_WhenNothingOfItIsInTheGroups_ShouldBeUnknown()
    {
        var pool = (await Send<ObjectGroupDto>(_Admin, HttpMethod.Post, "/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = "pool-" + Guid.NewGuid().ToString("N")[..6],
            Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Pool, Id = AccessRules.PoolScopeId(_Datacenter.Id, "dev"), Label = "dev" }]
        })).Id;
        var dan = await UserAsync("dan", pool);

        var servers = await dan.GetAsync("/api/pbs");
        var overview = await dan.GetAsync($"/api/pbs/{_Server.Id}/overview");
        var content = await dan.GetAsync(Url("content"));

        Assert.Multiple(() =>
        {
            Assert.That(servers.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "aucun droit PBS : pas de rôle de lecture des PBS");
            Assert.That(overview.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(content.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task Server_WhenItIsAMember_ShouldOpenItsSettingsAndAllNamespaces()
    {
        var group = (await Send<ObjectGroupDto>(_Admin, HttpMethod.Post, "/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = "pbs-" + Guid.NewGuid().ToString("N")[..6],
            Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.PbsServer, Id = _Server.Id, Label = _Server.Name }]
        })).Id;
        var eve = await UserAsync("eve", group);

        var config = await eve.GetAsync($"/api/pbs/{_Server.Id}/config");
        var content = await Get<PbsDatastoreContentDto>(eve, Url("content"));

        Assert.Multiple(() =>
        {
            Assert.That(config.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(content.Groups.Select(g => g.Namespace), Does.Contain("pve-lyon"));
        });
    }

    [Test]
    public async Task Datastore_WhenItIsAMember_ShouldShowAllItsNamespacesButNotOpenTheServer()
    {
        var group = (await Send<ObjectGroupDto>(_Admin, HttpMethod.Post, "/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = "ds-" + Guid.NewGuid().ToString("N")[..6],
            Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Datastore, Id = AccessRules.DatastoreScopeId(_Server.Id, Store), Label = Store }]
        })).Id;
        var fay = await UserAsync("fay", group);

        var content = await Get<PbsDatastoreContentDto>(fay, Url("content"));
        var config = await fay.GetAsync($"/api/pbs/{_Server.Id}/config");

        Assert.Multiple(() =>
        {
            Assert.That(content.Groups.Select(g => g.Namespace), Does.Contain("pve-lyon"));
            Assert.That(config.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    private static PbsGroupsRequest Verify(PbsGroupDto group) => new()
    {
        Action = PbsGroupAction.Verify,
        Groups = [new PbsGroupRef { Namespace = group.Namespace, BackupType = group.BackupType, BackupId = group.BackupId }]
    };

    private string Url(string tail) => $"/api/pbs/{_Server.Id}/datastores/{Store}/{tail}";

    private async Task<HttpClient> UserAsync(string name, string groupId)
    {
        var created = await Send<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users",
            new UserUpsertRequest { Login = name + Guid.NewGuid().ToString("N")[..6], DisplayName = name });
        await Send<AssignmentDto>(_Admin, HttpMethod.Post, "/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = created.User.Id, Profile = Profiles.AdminInfra, ScopeType = ScopeType.Group, ScopeId = groupId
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
