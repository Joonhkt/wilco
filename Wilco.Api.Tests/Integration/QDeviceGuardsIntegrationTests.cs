using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "Add a QDevice" on a two-node cluster: third host outside the cluster, right on the PBS used, and a rollback that reads what the cluster
///     still declares; second factor of root reserved for the infra administrator, whatever the door.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class QDeviceGuardsIntegrationTests
{
    private const string QnetdAddress = "10.0.100.50";
    private const string NewPassword = "Bleu-Horizon-2026";
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private ApiFactory _Factory = null!;
    private HttpClient _Admin = null!;
    private DatacenterDto _Dc = null!;
    private DatacenterDto _Pbs = null!;

    [SetUp]
    public async Task SetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local", ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key), ["Authentication:ReservedLogins"] = "admin",
            ["Wilco:SimulatedNodeShell"] = "true"
        });
        await _Factory.InitializeFakePveAsync(o => o with { NodeCount = 2 });
        _Admin = Client("local:admin", "admin", [UserRoles.DevOps]);
        _Dc = await ApiFactory.CreateDatacenterAsync(_Admin, DatacenterProtection.Test);
        _Pbs = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/pbs", ApiFactory.FakePbsServer("PBS QDevice"));
        Assert.That((await _Admin.PostAsync("/api/node-ssh/key", null)).IsSuccessStatusCode, Is.True);
        foreach (var (id, node) in new[] { (_Dc.Id, "pve-node-01"), (_Dc.Id, "pve-node-02"), (_Pbs.Id, NodeSshRules.PbsNode) })
            await _Admin.PostAsync($"/api/node-ssh/test/{id}/{node}", null);
        await AddressAsync(QnetdAddress);
        Assert.That((await _Admin.PostAsync("/api/health/refresh", null)).IsSuccessStatusCode, Is.True);
    }

    [TearDown]
    public async Task TearDown()
    {
        _Admin.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Add_WhenTheSetupFailsAfterWritingTheDevice_ShouldSayThatTheClusterStillDeclaresIt()
    {
        _Factory.FakePveState.QDeviceSetupFailsOnceWritten = true;
        var fix = await SendAsync<HealthFixDto>(_Admin, HttpMethod.Get, Url, null);

        var started = await SendAsync<OperationResult>(_Admin, HttpMethod.Post, Url, new { fix.Shown });
        var job = await _Admin.PollJobAsync(started.Job!.Id, 60, j => j.IsFinished);

        var message = string.Join('\n', job.Steps.Select(s => s.Message));
        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok));
            Assert.That(message, Does.Contain("pvecm qdevice remove"), "appareil encore déclaré : dit, avec la commande qui le retire");
            Assert.That(_Factory.FakePveState.HealthCommands, Has.None.EqualTo("qdevice-uninstall").And.None.EqualTo("qnetd-remove purge"),
                "le vote attendu et la commande qui le retire ont besoin des paquets");
            Assert.That(_Factory.FakePveState.QnetdKeys, Is.Zero, "clés des nœuds retirées quand même");
        });
    }

    /// <summary>The rollback of the first cluster would take away qnetd and the keys of the second one.</summary>
    [Test]
    public async Task Add_WhenAnotherClusterIsBeingSetUpOnTheSameHost_ShouldRefuseUntilItsJobIsFinished()
    {
        var other = await ApiFactory.CreateDatacenterAsync(_Admin, DatacenterProtection.Test);
        foreach (var node in new[] { "pve-node-01", "pve-node-02" })
            await _Admin.PostAsync($"/api/node-ssh/test/{other.Id}/{node}", null);
        Assert.That((await _Admin.PostAsync("/api/health/refresh", null)).IsSuccessStatusCode, Is.True);
        var url = Url.Replace(_Dc.Id, other.Id, StringComparison.Ordinal);
        var fix = await SendAsync<HealthFixDto>(_Admin, HttpMethod.Get, Url, null);
        using var held = new ManualResetEventSlim();
        _Factory.FakePveState.QDeviceSetupHold = held;
        var first = await SendAsync<OperationResult>(_Admin, HttpMethod.Post, Url, new { fix.Shown });

        using var during = await _Admin.PostAsJsonAsync(url, new { Shown = _Pbs.Id }, ApiFactory.Json);
        var reason = await during.Content.ReadAsStringAsync();
        held.Set();
        await _Admin.PollJobAsync(first.Job!.Id, 60, j => j.IsFinished);
        using var after = await _Admin.PostAsJsonAsync(url, new { Shown = _Pbs.Id }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(during.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), reason);
            Assert.That(reason, Does.Contain("PBS QDevice"));
            Assert.That(after.StatusCode, Is.Not.EqualTo(HttpStatusCode.Conflict));
        });
    }

    [Test]
    public async Task Add_WhenTheHostIsAVmOfTheCluster_ShouldRefuseItAndNameTheVm()
    {
        var facts = await _Factory.Services.GetRequiredService<INetworkService>()
            .GetSureFactsAsync(await _Factory.Services.GetRequiredService<IInventoryService>().GetDatacenterAsync(_Dc.Id, CancellationToken.None), CancellationToken.None);
        var vm = facts.Guests.First(g => g.Running && g.Ips.Any(ip => NodeSshRules.QDeviceSetupArgument(ip) is not null));
        await AddressAsync(vm.Ips.First(ip => NodeSshRules.QDeviceSetupArgument(ip) is not null));

        var fix = await SendAsync<HealthFixDto>(_Admin, HttpMethod.Get, Url, null);
        using var refused = await _Admin.PostAsJsonAsync(Url, new { Shown = _Pbs.Id }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(fix.QDevice?.Hosts.Single(h => h.Id == _Pbs.Id).Blocker, Does.Contain(vm.Name), "hôte grisé, VM nommée");
            Assert.That(fix.Shown, Is.Null, "jamais choisi d'office");
            Assert.That(refused.IsSuccessStatusCode, Is.False);
            Assert.That(_Factory.FakePveState.HealthCommands, Has.None.StartsWith("qnetd-install"));
        });
    }

    [Test]
    public async Task Add_WhenThePersonHasNoRightOnThePbs_ShouldNeitherShowItNorUseIt()
    {
        using var person = await PersonAsync("noeuds-seuls", Capabilities.Infrastructure, Capabilities.NodesMaintenance);

        var fix = await SendAsync<HealthFixDto>(person, HttpMethod.Get, Url, null);
        using var refused = await person.PostAsJsonAsync(Url, new { Shown = _Pbs.Id }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(fix.QDevice?.Hosts ?? [], Is.Empty, "ni nom ni adresse d'un PBS hors de ses droits");
            Assert.That(refused.IsSuccessStatusCode, Is.False);
            Assert.That(_Factory.FakePveState.HealthCommands, Has.None.StartsWith("qnetd-install"));
        });
    }

    [Test]
    public async Task RootTotp_WhenThePersonIsNotInfraAdmin_ShouldBeRefusedFromTheNewHostWizardToo()
    {
        using var person = await PersonAsync("noeuds-totp", Capabilities.Infrastructure, Capabilities.NodesMaintenance);
        var secret = TotpRules.NewSecret();
        var step = new NodeTotpRequest
        {
            Name = "pve-node-01", Address = "10.0.100.11", Uri = TotpRules.Uri("wilco test", "root@pam", secret), Code = TotpRules.Code(secret, DateTimeOffset.UtcNow)!
        };
        var url = $"/api/datacenters/{_Dc.Id}/node-onboarding/cluster";

        using var refused = await person.PostAsJsonAsync($"{url}/totp", step, ApiFactory.Json);
        var untouched = await SendAsync<NodeClusterStateDto>(_Admin, HttpMethod.Post, url, new NodeStepRequest { Name = step.Name, Address = step.Address });
        var set = await SendAsync<NodeTotpResultDto>(_Admin, HttpMethod.Post, $"{url}/totp", step with { Code = TotpRules.Code(secret, DateTimeOffset.UtcNow)! });
        using var undo = await person.PostAsJsonAsync($"{url}/totp/undo", new NodeTotpUndoRequest { Name = step.Name, Address = step.Address, Id = set.Id }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(untouched.RootTotp, Is.Not.True, "rien de posé");
            Assert.That(undo.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    private string Url => $"/api/health/fix/{HealthCheckIds.TwoNodes}/-?target={_Dc.Id}";

    /// <summary>Address under which the key reached the PBS: an IPv4, like a PBS reached by its IP.</summary>
    private async Task AddressAsync(string address)
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        await db.NodeSshHosts.Where(h => h.DatacenterId == _Pbs.Id).ExecuteUpdateAsync(s => s.SetProperty(h => h.Address, address));
    }

    private async Task<HttpClient> PersonAsync(string login, params string[] functions)
    {
        var created = await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users", new UserUpsertRequest { Login = login, DisplayName = login });
        var client = Client("user:" + created.User.Id, login, []);
        await SendAsync<bool>(client, HttpMethod.Post, "/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = NewPassword });
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles", new RoleUpsertRequest
        {
            Name = $"{login}-{Guid.NewGuid().ToString("N")[..8]}", Description = "Test de périmètre", Functions = functions
        });
        await _Factory.GrantAsync(_Admin, new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = created.User.Id, Profile = role.Id, ScopeType = ScopeType.Datacenter, ScopeId = _Dc.Id, ScopeLabel = _Dc.Name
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
