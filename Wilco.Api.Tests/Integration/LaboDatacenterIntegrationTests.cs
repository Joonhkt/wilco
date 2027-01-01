using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using LaboCatalog = Entities.Settings.LaboSettings;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Lab per datacenter: the environment follows the datacenter where it runs. "Use the Lab" given through an object
///     group applies on the member datacenter only: creation, list, actions and quota; the former "lab" scope and the Lab admin
///     pages do not change.
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class LaboDatacenterIntegrationTests
{
    private const string NewPassword = "Bleu-Horizon-2026";
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private readonly List<HttpClient> _Clients = [];
    private ApiFactory _Factory = null!;
    private HttpClient _Admin = null!;
    private DatacenterDto _Labo = null!;
    private DatacenterDto _Other = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local", ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key)
        });
        await _Factory.InitializeFakePveAsync();
        _Admin = Client("local:admin", "admin", [UserRoles.DevOps]);
        _Labo = await ApiFactory.CreateDatacenterAsync(_Admin, DatacenterProtection.Test);
        _Other = await ApiFactory.CreateDatacenterAsync(_Admin, DatacenterProtection.Test);
        await Send<SettingDto>(_Admin, HttpMethod.Put, "/api/settings/" + LaboCatalog.StabilizationSeconds.Key, new SettingUpdateRequest { Value = "0" });
        await Send<LaboSettingsDto>(_Admin, HttpMethod.Put, "/api/labo/admin/settings", new LaboSettingsDto { DatacenterId = _Labo.Id, Pool = "labo", Bridge = "vmbr1" });
        await Send<LaboTemplateDto>(_Admin, HttpMethod.Post, "/api/labo/admin/templates", new LaboTemplateRequest { VmId = 9002 });
        await Send<LaboTemplateAccessDto>(_Admin, HttpMethod.Post, "/api/labo/admin/template-access",
            new LaboTemplateAccessRequest { TemplateVmId = 9002, PrincipalType = LaboPrincipalType.Everyone, PrincipalId = "" });
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        _Clients.ForEach(c => c.Dispose());
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Create_WhenTheLaboDatacenterIsAMember_ShouldCreateAndListTheEnvironmentWithItsQuota()
    {
        var (ana, _) = await UserAsync("ana", ObjectGroupRules.BuiltInId(_Labo.Id));

        var home = await Get<AccueilLaboDto>(ana, "/api/labo/accueil");
        var created = await Send<LaboEnvironmentDto>(ana, HttpMethod.Post, "/api/labo/environments", new LaboCreateRequest { TemplateVmId = 9002, Name = "ana-env", Days = 10 });
        await WaitJobAsync(created.JobId!);
        var after = await Get<AccueilLaboDto>(ana, "/api/labo/accueil");

        Assert.Multiple(() =>
        {
            Assert.That(home.Quota.MaxEnvironments, Is.GreaterThan(0), "le rôle donné par le groupe compte pour le quota");
            Assert.That(home.Templates.Select(t => t.VmId), Does.Contain(9002));
            Assert.That(after.Environments.Select(e => e.Name), Is.EqualTo(new[] { "ana-env" }));
        });
    }

    [Test]
    public async Task Create_WhenOnlyAnotherDatacenterIsAMember_ShouldRefuseAndShowNoLaboToCreateWith()
    {
        var (ben, _) = await UserAsync("ben", ObjectGroupRules.BuiltInId(_Other.Id));

        var home = await Get<AccueilLaboDto>(ben, "/api/labo/accueil");
        var response = await ben.PostAsJsonAsync("/api/labo/environments", new LaboCreateRequest { TemplateVmId = 9002, Name = "ben-env", Days = 10 }, ApiFactory.Json);
        var preview = await Get<IReadOnlyList<string>>(ben, "/api/labo/vm-names?name=ben-env&count=1");
        var pool = await Get<LaboPoolDto>(ben, "/api/labo/pool");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(home.Quota.MaxEnvironments, Is.Zero);
            Assert.That(home.Models, Is.Empty);
            Assert.That(home.Templates, Is.Empty);
            Assert.That(home.Environments, Is.Empty);
            Assert.That(preview, Is.Empty);
            Assert.That(pool.Vms, Is.Empty);
        });
    }

    [Test]
    public async Task Arming_WhenOnlyAnotherDatacenterIsAMember_ShouldBeRefused()
    {
        var (gil, _) = await UserAsync("gil", ObjectGroupRules.BuiltInId(_Other.Id));

        var challenge = await gil.PostAsync("/api/labo/arming/challenge", null);
        var arm = await gil.PostAsJsonAsync("/api/labo/arming", new ArmRequest(), ApiFactory.Json);

        Assert.That((challenge.StatusCode, arm.StatusCode), Is.EqualTo((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)));
    }

    [Test]
    public async Task Create_WhenOnlyAPoolIsAMember_ShouldRefuse()
    {
        var (eve, _) = await UserAsync("eve", await PoolGroupAsync());

        var response = await eve.PostAsJsonAsync("/api/labo/environments", new LaboCreateRequest { TemplateVmId = 9002, Name = "eve-env", Days = 10 }, ApiFactory.Json);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task Environment_WhenTheOwnerLosesTheDatacenter_ShouldBecomeUnknownToHimButStayForTheAdmin()
    {
        var (dan, user) = await UserAsync("dan", ObjectGroupRules.BuiltInId(_Labo.Id));
        var created = await Send<LaboEnvironmentDto>(dan, HttpMethod.Post, "/api/labo/environments", new LaboCreateRequest { TemplateVmId = 9002, Name = "dan-env", Days = 10 });
        await WaitJobAsync(created.JobId!);
        var assignments = await Get<IReadOnlyList<AssignmentDto>>(_Admin, "/api/rights/assignments");
        foreach (var line in assignments.Where(a => a.PrincipalId == user.Id))
            Assert.That((await _Admin.DeleteAsync($"/api/rights/assignments/{line.Id}")).IsSuccessStatusCode, Is.True);
        await GrantAsync(user.Id, ObjectGroupRules.BuiltInId(_Other.Id));

        var seen = await dan.GetAsync($"/api/labo/environments/{created.Id}");
        var power = await dan.PostAsJsonAsync($"/api/labo/environments/{created.Id}/power", new LaboPowerRequest { Action = LaboPowerAction.Stop }, ApiFactory.Json);
        var home = await Get<AccueilLaboDto>(dan, "/api/labo/accueil");
        var all = await Get<IReadOnlyList<LaboEnvironmentDto>>(_Admin, "/api/labo/admin/environments");

        Assert.Multiple(() =>
        {
            Assert.That(seen.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(power.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden).Or.EqualTo(HttpStatusCode.NotFound));
            Assert.That(home.Environments, Is.Empty);
            Assert.That(all.Select(e => e.Name), Does.Contain("dan-env"));
        });
    }

    [Test]
    public async Task Environment_WhenOnlyThatEnvironmentIsAMember_ShouldStayOpenToItsOwnerAndOtherOnesStayUnknown()
    {
        var (eva, user) = await UserAsync("eva", ObjectGroupRules.BuiltInId(_Labo.Id));
        var kept = await Send<LaboEnvironmentDto>(eva, HttpMethod.Post, "/api/labo/environments", new LaboCreateRequest { TemplateVmId = 9002, Name = "eva-1", Days = 10 });
        await WaitJobAsync(kept.JobId!);
        var other = await Send<LaboEnvironmentDto>(eva, HttpMethod.Post, "/api/labo/environments", new LaboCreateRequest { TemplateVmId = 9002, Name = "eva-2", Days = 10 });
        await WaitJobAsync(other.JobId!);
        var assignments = await Get<IReadOnlyList<AssignmentDto>>(_Admin, "/api/rights/assignments");
        foreach (var line in assignments.Where(a => a.PrincipalId == user.Id))
            Assert.That((await _Admin.DeleteAsync($"/api/rights/assignments/{line.Id}")).IsSuccessStatusCode, Is.True);
        var group = await Send<ObjectGroupDto>(_Admin, HttpMethod.Post, "/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = "env-" + Guid.NewGuid().ToString("N")[..6],
            Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.LaboEnvironment, Id = kept.Id, Label = kept.Name }]
        });
        await GrantAsync(user.Id, group.Id);

        var seen = await eva.GetAsync($"/api/labo/environments/{kept.Id}");
        var hidden = await eva.GetAsync($"/api/labo/environments/{other.Id}");
        var home = await Get<AccueilLaboDto>(eva, "/api/labo/accueil");
        var create = await eva.PostAsJsonAsync("/api/labo/environments", new LaboCreateRequest { TemplateVmId = 9002, Name = "eva-3", Days = 10 }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(seen.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(hidden.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(home.Environments.Select(e => e.Name), Is.EqualTo(new[] { "eva-1" }));
            Assert.That(create.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "l'environnement membre ne donne pas le datacenter : pas de création");
        });
    }

    [Test]
    public async Task Create_WhenTheRoleIsGivenOnTheLaboScope_ShouldBehaveAsBefore()
    {
        var created = await Send<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users", new UserUpsertRequest { Login = "u" + Guid.NewGuid().ToString("N")[..8], DisplayName = "Cara" });
        await Send<AssignmentDto>(_Admin, HttpMethod.Post, "/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = created.User.Id, Profile = Profiles.Developpeur, ScopeType = ScopeType.Labo
        });
        var cara = await ActivateAsync(created);

        var env = await Send<LaboEnvironmentDto>(cara, HttpMethod.Post, "/api/labo/environments", new LaboCreateRequest { TemplateVmId = 9002, Name = "cara-env", Days = 10 });
        await WaitJobAsync(env.JobId!);
        var admin = await Get<AccueilLaboDto>(_Admin, "/api/labo/accueil");

        Assert.That(admin.Configured, Is.True, "l'admin garde son labo");
    }

    private async Task<string> PoolGroupAsync() =>
        (await Send<ObjectGroupDto>(_Admin, HttpMethod.Post, "/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = "pool-" + Guid.NewGuid().ToString("N")[..6],
            Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Pool, Id = AccessRules.PoolScopeId(_Labo.Id, "dev"), Label = "dev" }]
        })).Id;

    private async Task<(HttpClient Client, UserDto User)> UserAsync(string name, string groupId)
    {
        var created = await Send<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users",
            new UserUpsertRequest { Login = name + Guid.NewGuid().ToString("N")[..6], DisplayName = name });
        await GrantAsync(created.User.Id, groupId);
        return (await ActivateAsync(created), created.User);
    }

    private Task GrantAsync(string userId, string groupId) =>
        Send<AssignmentDto>(_Admin, HttpMethod.Post, "/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = userId, Profile = Profiles.Developpeur, ScopeType = ScopeType.Group, ScopeId = groupId
        });

    private async Task<HttpClient> ActivateAsync(TemporaryPasswordDto created)
    {
        var client = Client("user:" + created.User.Id, created.User.Login, []);
        await Send<bool>(client, HttpMethod.Post, "/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = NewPassword });
        return client;
    }

    private async Task WaitJobAsync(string id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(45);
        while (DateTime.UtcNow < deadline)
        {
            var job = await Get<JobDto>(_Admin, $"/api/jobs/{id}");
            if (job.IsFinished)
            {
                Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Where(s => s.Message is not null).Select(s => s.Label + " : " + s.Message)));
                return;
            }

            await Task.Delay(100);
        }

        Assert.Fail($"Job {id} non terminé à temps");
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
