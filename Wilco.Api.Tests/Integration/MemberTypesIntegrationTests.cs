using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Miscellaneous members of an object group end to end, through a key narrowed to the group: a member firewall profile
///     applies to the group's VMs only; a member Docker host opens its host and no other; a profile cannot be modified through a group.
/// </summary>
[TestFixture]
public sealed class MemberTypesIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Admin = null!;
    private DatacenterDto _Dc = null!;
    private GuestSummary _Mine = null!;
    private GuestSummary _Other = null!;
    private FirewallProfileDto _Web = null!;
    private FirewallProfileDto _Db = null!;
    private ObjectGroupDto _Group = null!;
    private ObjectGroupDto _DockerGroup = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Admin = _Factory.CreateClient();
        _Dc = await ApiFactory.CreateDatacenterAsync(_Admin, DatacenterProtection.Test);
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        var guests = (await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(_Dc.Id, CancellationToken.None), CancellationToken.None)).Where(g => !g.IsTemplate).ToList();
        _Mine = guests[0];
        _Other = guests.First(g => g.VmId != _Mine.VmId);
        _Web = await SendAsync<FirewallProfileDto>(_Admin, HttpMethod.Post, "/api/firewall-profiles", Profile(Unique("web")));
        _Db = await SendAsync<FirewallProfileDto>(_Admin, HttpMethod.Post, "/api/firewall-profiles", Profile(Unique("db")));
        _Group = await SendAsync<ObjectGroupDto>(_Admin, HttpMethod.Post, "/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = Unique("fw"),
            Members =
            [
                new ObjectGroupMemberDto { Type = ObjectMemberType.FirewallProfile, Id = _Web.Key, Label = _Web.Name },
                new ObjectGroupMemberDto { Type = ObjectMemberType.Vm, Id = AccessRules.VmScopeId(_Dc.Id, _Mine.VmId), Label = _Mine.Name }
            ]
        });
        _DockerGroup = await SendAsync<ObjectGroupDto>(_Admin, HttpMethod.Post, "/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = Unique("docker"),
            Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.DockerHost, Id = AccessRules.VmScopeId(_Dc.Id, _Mine.VmId), Label = _Mine.Name }]
        });
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Preview_WhenTheKeyHasTheProfileAndTheVm_ShouldAnswerOk()
    {
        using var key = await KeyAsync(_Group.Id);

        var response = await key.PostAsJsonAsync("/api/firewall-profiles/preview", Apply(_Web.Key, _Mine.VmId));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
    }

    [Test]
    public async Task Preview_WhenTheProfileOrTheVmIsOutsideTheGroup_ShouldRefuse()
    {
        using var key = await KeyAsync(_Group.Id);

        var otherProfile = await key.PostAsJsonAsync("/api/firewall-profiles/preview", Apply(_Db.Key, _Mine.VmId));
        var otherVm = await key.PostAsJsonAsync("/api/firewall-profiles/preview", Apply(_Web.Key, _Other.VmId));
        var node = await key.PostAsJsonAsync("/api/firewall-profiles/preview", new FirewallProfileApplyRequest
        {
            Profiles = [new FirewallProfileChoice { Key = _Web.Key }],
            Targets = [new FirewallProfileTarget { Kind = FirewallTargetKind.Datacenter, DatacenterId = _Dc.Id }]
        });

        Assert.Multiple(() =>
        {
            Assert.That(otherProfile.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(otherVm.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(node.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "un profil membre ne s'applique pas à un datacenter");
        });
    }

    [Test]
    public async Task ProfileEdits_WhenTheKeyHasTheProfile_ShouldStayRefused()
    {
        using var key = await KeyAsync(_Group.Id);

        var update = await key.PutAsJsonAsync($"/api/firewall-profiles/{_Web.Key}", Profile(_Web.Name));
        var delete = await key.DeleteAsync($"/api/firewall-profiles/{_Web.Key}");
        var create = await key.PostAsJsonAsync("/api/firewall-profiles", Profile(Unique("neuf")));

        Assert.Multiple(() =>
        {
            Assert.That(update.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(delete.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(create.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task Preview_WhenTheKeyHasOnlyTheVm_ShouldAnswerAsBefore()
    {
        var vmOnly = await SendAsync<ObjectGroupDto>(_Admin, HttpMethod.Post, "/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = Unique("vm"), Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Vm, Id = AccessRules.VmScopeId(_Dc.Id, _Mine.VmId), Label = _Mine.Name }]
        });
        using var key = await KeyAsync(vmOnly.Id);

        var response = await key.PostAsJsonAsync("/api/firewall-profiles/preview", Apply(_Web.Key, _Mine.VmId));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "comme avant : sans profil membre, « Maintenance des nœuds » sur tout");
    }

    [Test]
    public async Task GuestReads_WhenTheKeyHasOnlyTheVm_ShouldNeverNameNorNumberTheOtherVms()
    {
        // Security: startup order of the node, I/O load of another node: the VMs outside the group are counted, never named.
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        var all = (await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(_Dc.Id, CancellationToken.None), CancellationToken.None)).ToList();
        var neighbours = all.Count(g => g.Node == _Mine.Node && !g.IsTemplate && g.VmId != _Mine.VmId);
        var foreignNode = all.First(g => g.Node != _Mine.Node && g.IsRunning).Node;
        using var key = await KeyAsync(_Group.Id);

        var startup = await SendAsync<GuestStartupDto>(key, HttpMethod.Get, $"/api/datacenters/{_Dc.Id}/guests/{_Mine.VmId}/startup", null);
        using var io = await key.GetAsync($"/api/guests/io-load?datacenterId={_Dc.Id}&node={foreignNode}");
        var ioText = await io.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(neighbours, Is.GreaterThan(0), "jeu d'essai : d'autres VM sur le nœud");
            Assert.That(startup.Sequence.Select(i => i.VmId), Is.EqualTo(new[] { _Mine.VmId }));
            Assert.That(startup.HiddenGuests, Is.EqualTo(neighbours));
            Assert.That(io.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), ioText);
            Assert.That(all.Where(g => g.VmId != _Mine.VmId).Any(g => ioText.Contains($" {g.VmId}", StringComparison.Ordinal)), Is.False, ioText);
        });
    }

    [Test]
    public async Task DockerHost_WhenTheKeyHasTheDockerGroup_ShouldOpenThatHostAndHideTheOther()
    {
        using var key = await KeyAsync(_DockerGroup.Id);

        var mine = await key.GetAsync($"/api/datacenters/{_Dc.Id}/guests/{_Mine.VmId}/docker");
        var other = await key.GetAsync($"/api/datacenters/{_Dc.Id}/guests/{_Other.VmId}/docker");

        Assert.Multiple(async () =>
        {
            // Host of the group: the guard lets it through, it is the service that answers "not connected to Docker"; another host is unknown to the guard.
            Assert.That(await mine.Content.ReadAsStringAsync(), Does.Contain("Docker"));
            Assert.That(await other.Content.ReadAsStringAsync(), Does.Not.Contain("Docker"));
            Assert.That(other.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        });
    }

    [Test]
    public async Task DeletePlan_WhenTheKeyHasOnlyTheTemplate_ShouldRefuse()
    {
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        var template = (await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(_Dc.Id, CancellationToken.None), CancellationToken.None)).First(g => g.IsTemplate);
        var group = await SendAsync<ObjectGroupDto>(_Admin, HttpMethod.Post, "/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = Unique("tpl"),
            Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Template, Id = AccessRules.VmScopeId(_Dc.Id, template.VmId), Label = template.Name }]
        });
        using var key = await KeyAsync(group.Id);

        using var plan = await key.PostAsJsonAsync("/api/guests/delete-plan",
            new GuestDeleteRequest { Targets = [new GuestTarget { DatacenterId = _Dc.Id, VmId = template.VmId }] });

        Assert.That(plan.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "un modèle du groupe se clone, jamais ne se supprime");
    }

    private static string Unique(string name) => $"{name}-{Guid.NewGuid().ToString("N")[..6]}";

    private static FirewallProfileRequest Profile(string name) => new()
    {
        Name = name, PolicyIn = "DROP", Rules = [new FirewallProfileRuleDto { Type = "in", Action = "ACCEPT", Proto = "tcp", Dport = "443", Comment = "https" }]
    };

    private FirewallProfileApplyRequest Apply(string profileKey, int vmId) => new()
    {
        Profiles = [new FirewallProfileChoice { Key = profileKey }],
        Targets = [new FirewallProfileTarget { Kind = FirewallTargetKind.Guest, DatacenterId = _Dc.Id, VmId = vmId }]
    };

    private async Task<HttpClient> KeyAsync(string groupId)
    {
        var created = await SendAsync<ApiTokenCreatedDto>(_Admin, HttpMethod.Post, "/api/me/tokens",
            new ApiTokenCreateRequest { Name = Unique("cle"), Days = 7, Scope = ApiTokenScopes.WriteAll, Perimeter = [groupId] });
        var client = _Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", created.Token);
        return client;
    }

    private static async Task<T> SendAsync<T>(HttpClient client, HttpMethod method, string url, object? payload)
    {
        using var request = new HttpRequestMessage(method, url) { Content = payload is null ? null : JsonContent.Create(payload) };
        var response = await client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }
}
