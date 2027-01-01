using System.Net;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Object groups (Permissions › Objects): loops refused within the transaction, deletion (refused if granted, otherwise removed
///     from parents), "Where is it used?", object search, built-in groups, rights recomputed right away.
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class ObjectGroupsIntegrationTests
{
    private const string Base = "/api/rights/objects";
    private ApiFactory _Factory = null!;
    private HttpClient _Admin = null!;
    private DatacenterDto _Dc = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Admin = _Factory.CreateClient();
        _Dc = await ApiFactory.CreateDatacenterAsync(_Admin, DatacenterProtection.Test);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Grant_WhenRoleIsGivenOnAnObjectGroup_ShouldGrantItsObjectsOnly()
    {
        var pool = AccessRules.PoolScopeId(_Dc.Id, "g-acme");
        var group = await CreateAsync(Unique("dev"), Member(ObjectMemberType.Pool, pool));
        var user = await CreateUserAsync(Unique("zoe"));
        await GrantAsync(user.Id, Profiles.OperateurInfra, group.Id);

        var access = await AccessAsync(user.Id);

        Assert.Multiple(() =>
        {
            Assert.That(access.Grants.Where(g => g.ScopeType == ScopeType.Pool).Select(g => g.ScopeId).Distinct(), Is.EqualTo(new[] { pool }));
            Assert.That(access.Grants.Any(g => g.ScopeType is ScopeType.All or ScopeType.Datacenter), Is.False);
            Assert.That(AccessRules.Allows(access.Grants, Capabilities.VmPower, ScopeType.Vm, AccessRules.VmScopeId(_Dc.Id, 9999), _Dc.Id, "g-acme"), Is.True);
            Assert.That(AccessRules.Allows(access.Grants, Capabilities.VmPower, ScopeType.Vm, AccessRules.VmScopeId(_Dc.Id, 9999), _Dc.Id, "other"), Is.False);
        });
    }

    [Test]
    public async Task Grant_WhenTheObjectGroupIsUnknown_ShouldAnswerValidationError()
    {
        var user = await CreateUserAsync(Unique("ghost"));

        var response = await _Admin.PostAsJsonAsync("/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = user.Id, Profile = Profiles.LectureInfra, ScopeType = ScopeType.Group, ScopeId = "nope"
        });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task Grant_WhenGivenOnTheBuiltInGroupOfADatacenter_ShouldEqualTheFormerDatacenterScope()
    {
        var user = await CreateUserAsync(Unique("dc"));
        await GrantAsync(user.Id, Profiles.LectureInfra, ObjectGroupRules.BuiltInId(_Dc.Id));

        var access = await AccessAsync(user.Id);

        Assert.That(access.Grants.Where(g => g.ScopeType == ScopeType.Datacenter).Select(g => g.ScopeId).Distinct(), Is.EqualTo(new[] { _Dc.Id }));
    }

    [Test]
    public async Task ObjectGroup_WhenEdited_ShouldChangeTheRightsOfItsHoldersAtOnce()
    {
        var name = Unique("edit");
        var group = await CreateAsync(name, Member(ObjectMemberType.Pool, AccessRules.PoolScopeId(_Dc.Id, "e-one")));
        var user = await CreateUserAsync(Unique("eve"));
        await GrantAsync(user.Id, Profiles.LectureInfra, group.Id);
        await AccessAsync(user.Id);

        await SendAsync<ObjectGroupDto>(HttpMethod.Put, $"{Base}/groups/{group.Id}", Request(name, Member(ObjectMemberType.Pool, AccessRules.PoolScopeId(_Dc.Id, "e-two"))));
        var access = await AccessAsync(user.Id);

        Assert.That(access.Grants.Where(g => g.ScopeType == ScopeType.Pool).Select(g => g.ScopeId).Distinct(), Is.EqualTo(new[] { AccessRules.PoolScopeId(_Dc.Id, "e-two") }));
    }

    [Test]
    public async Task ObjectGroup_WhenASubgroupIsEdited_ShouldChangeTheRightsOfParentHoldersAtOnce()
    {
        var childName = Unique("child");
        var child = await CreateAsync(childName, Member(ObjectMemberType.Pool, AccessRules.PoolScopeId(_Dc.Id, "s-one")));
        var parent = await CreateAsync(Unique("parent"), Member(ObjectMemberType.Group, child.Id));
        var user = await CreateUserAsync(Unique("sub"));
        await GrantAsync(user.Id, Profiles.LectureInfra, parent.Id);
        await AccessAsync(user.Id);

        await SendAsync<ObjectGroupDto>(HttpMethod.Put, $"{Base}/groups/{child.Id}", Request(childName, Member(ObjectMemberType.Pool, AccessRules.PoolScopeId(_Dc.Id, "s-two"))));
        var access = await AccessAsync(user.Id);

        Assert.That(access.Grants.Where(g => g.ScopeType == ScopeType.Pool).Select(g => g.ScopeId).Distinct(), Is.EqualTo(new[] { AccessRules.PoolScopeId(_Dc.Id, "s-two") }));
    }

    [Test]
    public async Task Rights_WhenTheVmEnds_ShouldNotGoToTheNextVmOfItsNumber()
    {
        // First reading of the inventory done: nothing in the background judges the number of the test.
        await GetAsync<DashboardDto>($"/api/dashboard?datacenterId={_Dc.Id}&refresh=true");
        await _Factory.Services.GetRequiredService<GuestLives>().EndedAsync(_Dc.Id, -1);
        var vm = AccessRules.VmScopeId(_Dc.Id, 987_654);
        var name = Unique("ended");
        var group = await CreateAsync(name, Member(ObjectMemberType.Vm, vm));
        var user = await CreateUserAsync(Unique("vera"));
        await GrantAsync(user.Id, Profiles.LectureInfra, group.Id);
        await AddVmRightAsync(user.Id, vm);
        var before = await AccessAsync(user.Id);

        await _Factory.Services.GetRequiredService<GuestLives>().EndedAsync(_Dc.Id, 987_654);
        var after = await AccessAsync(user.Id);
        var left = await GetAsync<ObjectGroupDto>($"{Base}/groups/{group.Id}");
        // The group is still saved with its suspended member, and the permission given again counts.
        await SendAsync<ObjectGroupDto>(HttpMethod.Put, $"{Base}/groups/{group.Id}", Request(name, [.. left.Members]));
        var added = await _Admin.PutAsJsonAsync($"{Base}/groups/{group.Id}", Request(name, [.. left.Members, Member(ObjectMemberType.Vm, "~" + _Dc.Id + "/1")]));
        await AddVmRightAsync(user.Id, vm);
        var again = await AccessAsync(user.Id);
        await using var db = await DbAsync();
        var labels = await db.RoleAssignments.Where(a => a.PrincipalId == user.Id && a.ScopeType == ScopeType.Vm).OrderBy(a => a.Id).Select(a => a.ScopeLabel).ToListAsync();

        Assert.Multiple(() =>
        {
            Assert.That(CanRead(before), Is.True);
            Assert.That(CanRead(after), Is.False, "neither by the role nor by the group");
            Assert.That(left.Members.Single().Label, Does.StartWith("987654 (").And.EndWith(")"), "still there, said suspended");
            Assert.That(added.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "nobody adds a suspended member");
            Assert.That(CanRead(again), Is.True);
            Assert.That(labels, Has.Count.EqualTo(2));
            Assert.That(labels[0], Does.StartWith("web ("));
        });

        bool CanRead(EffectiveAccessDto access) => AccessRules.Allows(access.Grants, Capabilities.Infrastructure, ScopeType.Vm, vm, _Dc.Id);
    }

    [Test]
    public async Task Rights_WhenThePoolIsDeleted_ShouldNotGoToTheNextPoolOfItsName()
    {
        var pool = Unique("p");
        var scope = AccessRules.PoolScopeId(_Dc.Id, pool);
        var url = $"/api/datacenters/{_Dc.Id}/pools";
        await SendAsync<ResourcePoolsDto>(HttpMethod.Post, url, new PoolRequest { Id = pool });
        var group = await CreateAsync(Unique("pooled"), Member(ObjectMemberType.Pool, scope));
        var user = await CreateUserAsync(Unique("paul"));
        await GrantAsync(user.Id, Profiles.LectureInfra, group.Id);
        var before = await AccessAsync(user.Id);

        await SendAsync<ResourcePoolsDto>(HttpMethod.Delete, $"{url}/{pool}?confirm={pool}", null);
        await SendAsync<ResourcePoolsDto>(HttpMethod.Post, url, new PoolRequest { Id = pool });
        var after = await AccessAsync(user.Id);

        Assert.Multiple(() =>
        {
            Assert.That(before.Grants.Any(g => g.ScopeId == scope), Is.True);
            Assert.That(after.Grants.Any(g => g.ScopeId == scope), Is.False);
        });
    }

    [Test]
    public async Task ObjectGroup_WhenSavedWithADirectCycle_ShouldRefuseAndNameThePath()
    {
        var name = Unique("self");
        var group = await CreateAsync(name);

        var response = await _Admin.PutAsJsonAsync($"{Base}/groups/{group.Id}", Request(name, Member(ObjectMemberType.Group, group.Id)));
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<ObjectGroupDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body!.Error!.Message, Does.Contain(name));
        });
    }

    [Test]
    public async Task ObjectGroup_WhenSavedWithAnIndirectCycle_ShouldRefuseAndNameThePath()
    {
        var a = await CreateAsync(Unique("a"));
        var b = await CreateAsync(Unique("b"), Member(ObjectMemberType.Group, a.Id));
        var c = await CreateAsync(Unique("c"), Member(ObjectMemberType.Group, b.Id));

        var response = await _Admin.PutAsJsonAsync($"{Base}/groups/{a.Id}", Request(a.Name, Member(ObjectMemberType.Group, c.Id)));
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<ObjectGroupDto>>(ApiFactory.Json);
        var kept = await GetAsync<ObjectGroupDto>($"{Base}/groups/{a.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body!.Error!.Message, Does.Contain(a.Name).And.Contain(b.Name).And.Contain(c.Name));
            Assert.That(kept.Members, Is.Empty, "refusé : rien n'est enregistré");
        });
    }

    [Test]
    public async Task ObjectGroup_WhenTwoEditsWouldTogetherCloseALoop_ShouldRefuseTheSecond()
    {
        var a = await CreateAsync(Unique("ra"));
        var b = await CreateAsync(Unique("rb"));

        // Each one alone is allowed; together they would close a → b → a. The transaction lock runs them one after the other.
        var results = await Task.WhenAll(
            _Admin.PutAsJsonAsync($"{Base}/groups/{a.Id}", Request(a.Name, Member(ObjectMemberType.Group, b.Id))),
            _Admin.PutAsJsonAsync($"{Base}/groups/{b.Id}", Request(b.Name, Member(ObjectMemberType.Group, a.Id))));
        var groups = await GetAsync<IReadOnlyList<ObjectGroupDto>>($"{Base}/groups");

        Assert.Multiple(() =>
        {
            Assert.That(results.Count(r => r.StatusCode == HttpStatusCode.OK), Is.EqualTo(1));
            Assert.That(results.Count(r => r.StatusCode == HttpStatusCode.Conflict), Is.EqualTo(1));
            Assert.That(ObjectGroupRules.FindCycle(groups.ToDictionary(g => g.Id), a.Id, a.Id) is { Count: 2 }, Is.True);
            Assert.That(groups.Where(g => g.Id == a.Id || g.Id == b.Id).Sum(g => g.Members.Count), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task ObjectGroup_WhenBuiltInForADatacenter_ShouldRefuseEditAndDelete()
    {
        var builtIn = ObjectGroupRules.BuiltInId(_Dc.Id);

        var edit = await _Admin.PutAsJsonAsync($"{Base}/groups/{builtIn}", Request("Autre nom"));
        var delete = await _Admin.DeleteAsync($"{Base}/groups/{builtIn}");
        var listed = (await GetAsync<IReadOnlyList<ObjectGroupDto>>($"{Base}/groups")).Single(g => g.Id == builtIn);

        Assert.Multiple(() =>
        {
            Assert.That(edit.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(delete.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(listed.BuiltIn, Is.True);
            Assert.That(listed.Members.Single().Type, Is.EqualTo(ObjectMemberType.Datacenter));
        });
    }

    [Test]
    public async Task ObjectGroup_WhenBuiltInForADatacenter_ShouldRefuseToContainAGroup()
    {
        var other = await CreateAsync(Unique("inner"));

        var response = await _Admin.PutAsJsonAsync($"{Base}/groups/{ObjectGroupRules.BuiltInId(_Dc.Id)}",
            Request("Datacenter x", Member(ObjectMemberType.Group, other.Id)));
        var contained = await _Admin.PostAsJsonAsync($"{Base}/groups", Request(Unique("holds-dc"), Member(ObjectMemberType.Group, ObjectGroupRules.BuiltInId(_Dc.Id))));

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(contained.StatusCode, Is.EqualTo(HttpStatusCode.OK), "un groupe d'office peut être membre d'un groupe");
        });
    }

    [Test]
    public async Task ObjectGroup_WhenDeletedWhileOnlyMemberOfOtherGroups_ShouldBeRemovedFromThemInOneTransaction()
    {
        var child = await CreateAsync(Unique("tests"), Member(ObjectMemberType.Pool, AccessRules.PoolScopeId(_Dc.Id, "t")));
        var first = await CreateAsync(Unique("p1"), Member(ObjectMemberType.Group, child.Id), Member(ObjectMemberType.Pool, AccessRules.PoolScopeId(_Dc.Id, "kept")));
        var second = await CreateAsync(Unique("p2"), Member(ObjectMemberType.Group, child.Id));

        var result = await SendAsync<ObjectGroupDeletePreviewDto>(HttpMethod.Delete, $"{Base}/groups/{child.Id}", null);
        await using var db = await DbAsync();
        var rows = await db.ObjectGroupMembers.AsNoTracking().Where(m => m.MemberId == child.Id || m.GroupId == child.Id).CountAsync();
        var firstAfter = await GetAsync<ObjectGroupDto>($"{Base}/groups/{first.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(result.Parents.Select(p => p.Id), Is.EquivalentTo(new[] { first.Id, second.Id }));
            Assert.That(rows, Is.Zero);
            Assert.That(firstAfter.Members.Select(m => m.Id), Is.EqualTo(new[] { AccessRules.PoolScopeId(_Dc.Id, "kept") }));
        });
    }

    [Test]
    public async Task ObjectGroup_WhenDeletedWhileOnlyMemberOfOtherGroups_ShouldAuditEachParent()
    {
        var child = await CreateAsync(Unique("au-child"));
        var first = await CreateAsync(Unique("au-p1"), Member(ObjectMemberType.Group, child.Id));
        var second = await CreateAsync(Unique("au-p2"), Member(ObjectMemberType.Group, child.Id));

        await SendAsync<ObjectGroupDeletePreviewDto>(HttpMethod.Delete, $"{Base}/groups/{child.Id}", null);
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        var deleted = await db.AuditLog.AsNoTracking().SingleAsync(a => a.Action == AuditActions.ObjectGroupDelete && a.EntityId == child.Id);
        var parents = await db.AuditLog.AsNoTracking().Where(a => a.Action == AuditActions.ObjectGroupUpdate && (a.EntityId == first.Id || a.EntityId == second.Id)).ToListAsync();

        Assert.Multiple(() =>
        {
            Assert.That(OperationCodes.ForAudit(deleted.Action, deleted.EntityType, EndpointKind.Pve), Is.EqualTo(new OperationCode(OperationObjects.Group, 83)));
            Assert.That(parents.Select(p => p.EntityId), Is.EquivalentTo(new[] { first.Id, second.Id }));
            Assert.That(parents.Select(p => p.OperationNumber).Distinct(), Is.EqualTo(new[] { deleted.OperationNumber }), "même n° que la suppression");
            Assert.That(parents.Select(p => OperationCodes.ForAudit(p.Action, p.EntityType, EndpointKind.Pve)).Distinct(), Is.EqualTo(new[] { new OperationCode(OperationObjects.Group, 82) }));
        });
    }

    [Test]
    public async Task ObjectGroup_WhenDeletedWhileGivenToAPerson_ShouldRefuseAndNameThePersonAndTheRole()
    {
        var group = await CreateAsync(Unique("given"));
        var person = Unique("Zoé Imbert");
        var user = await CreateUserAsync(person);
        await GrantAsync(user.Id, Profiles.OperateurInfra, group.Id);

        var response = await _Admin.DeleteAsync($"{Base}/groups/{group.Id}");
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<ObjectGroupDeletePreviewDto>>(ApiFactory.Json);
        var still = await _Admin.GetAsync($"{Base}/groups/{group.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body!.Error!.Message, Does.Contain(person).And.Contain("Opérateur infra"));
            Assert.That(still.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task ObjectGroup_WhenDeletedWhileUsedByAKey_ShouldRefuseAndNameTheKey()
    {
        var group = await CreateAsync(Unique("keyed"));
        var key = await AddKeyAsync(Unique("ci-runner"), group.Id);

        var response = await _Admin.DeleteAsync($"{Base}/groups/{group.Id}");
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<ObjectGroupDeletePreviewDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body!.Error!.Message, Does.Contain(key));
        });
    }

    [Test]
    public async Task ObjectGroup_WhenDeletedWhileBothGivenAndNested_ShouldRefuse()
    {
        var group = await CreateAsync(Unique("both"));
        await CreateAsync(Unique("both-parent"), Member(ObjectMemberType.Group, group.Id));
        var user = await CreateUserAsync(Unique("both-user"));
        await GrantAsync(user.Id, Profiles.LectureInfra, group.Id);

        var response = await _Admin.DeleteAsync($"{Base}/groups/{group.Id}");
        await using var db = await DbAsync();

        Assert.Multiple(async () =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(await db.ObjectGroupMembers.CountAsync(m => m.MemberId == group.Id), Is.EqualTo(1), "le parent le garde");
        });
    }

    [Test]
    public async Task DeletePreview_WhenParentsAreGivenToPeople_ShouldSayWhoLosesWhat()
    {
        var pool = AccessRules.PoolScopeId(_Dc.Id, "lost");
        var child = await CreateAsync(Unique("dp-child"), Member(ObjectMemberType.Pool, pool));
        var parent = await CreateAsync(Unique("dp-parent"), Member(ObjectMemberType.Group, child.Id));
        var person = Unique("Lou");
        var user = await CreateUserAsync(person);
        await GrantAsync(user.Id, Profiles.LectureInfra, parent.Id);

        var preview = await GetAsync<ObjectGroupDeletePreviewDto>($"{Base}/groups/{child.Id}/delete-preview");

        Assert.Multiple(() =>
        {
            Assert.That(preview.Allowed, Is.True);
            Assert.That(preview.Parents.Select(p => p.Name), Is.EqualTo(new[] { parent.Name }));
            Assert.That(preview.Losers.Select(l => (l.Name, l.ViaGroupName)), Is.EqualTo(new[] { (person, parent.Name) }));
            Assert.That(preview.Objects.Select(o => o.Id), Is.EqualTo(new[] { pool }));
        });
    }

    [Test]
    public async Task Usage_WhenAnObjectIsInANestedGroup_ShouldShowTheChain()
    {
        var vm = AccessRules.VmScopeId(_Dc.Id, 4242);
        var dev = await CreateAsync(Unique("dev"), Member(ObjectMemberType.Vm, vm));
        var lyon = await CreateAsync(Unique("equipe-lyon"), Member(ObjectMemberType.Group, dev.Id));
        var user = await CreateUserAsync(Unique("Ugo"));
        await GrantAsync(user.Id, Profiles.LectureInfra, lyon.Id);

        var usage = await GetAsync<ObjectUsageDto>($"{Base}/usage?type={ObjectMemberType.Vm}&id={Uri.EscapeDataString(vm)}");
        var given = await GetAsync<Dictionary<string, List<ObjectHolderDto>>>($"{Base}/given");

        Assert.Multiple(() =>
        {
            Assert.That(given[lyon.Id].Select(h => (h.Kind, h.Id)), Is.EqualTo(new[] { (ObjectHolderKind.Person, user.Id) }), "« Donné à » de tous les groupes en une lecture");
            Assert.That(given[dev.Id], Is.Empty, "tenu par un parent seulement : pas « donné à »");
            Assert.That(usage.Groups.Select(g => g.Name), Is.EqualTo(new[] { dev.Name, lyon.Name }));
            Assert.That(usage.Groups.Single(g => g.Id == lyon.Id).Chain, Is.EqualTo(new[] { lyon.Name, dev.Name }));
            Assert.That(usage.Holders.Single().ViaGroupName, Is.EqualTo(lyon.Name));
            Assert.That(usage.Holders.Single().Role, Is.EqualTo("Lecture infra"));
        });
    }

    [Test]
    public async Task Usage_WhenAnObjectIsNotFoundInProxmox_ShouldStillListItsGroups()
    {
        var gone = AccessRules.VmScopeId(_Dc.Id, 987654);
        var group = await CreateAsync(Unique("gone"), Member(ObjectMemberType.Vm, gone));

        var usage = await GetAsync<ObjectUsageDto>($"{Base}/usage?type={ObjectMemberType.Vm}&id={Uri.EscapeDataString(gone)}");

        Assert.That(usage.Groups.Select(g => g.Id), Is.EqualTo(new[] { group.Id }));
    }

    [Test]
    public async Task Usage_WhenAKeyIsNarrowedToAParentGroup_ShouldListTheKey()
    {
        var storage = AccessRules.StorageScopeId(_Dc.Id, "ceph-vm");
        var child = await CreateAsync(Unique("k-child"), Member(ObjectMemberType.Storage, storage));
        var parent = await CreateAsync(Unique("k-parent"), Member(ObjectMemberType.Group, child.Id));
        var key = await AddKeyAsync(Unique("ci-deploy"), parent.Id);

        var usage = await GetAsync<ObjectUsageDto>($"{Base}/usage?type={ObjectMemberType.Storage}&id={Uri.EscapeDataString(storage)}");

        Assert.That(usage.Holders.Where(h => h.Kind == ObjectHolderKind.Key).Select(h => (h.Name, h.ViaGroupId)), Is.EqualTo(new[] { (key, parent.Id) }));
    }

    [Test]
    public async Task Usage_WhenCallerCannotManageRights_ShouldAnswerForbidden()
    {
        await using var factory = new ApiFactory(roles: "Support");
        using var client = factory.CreateClient();

        var usage = await client.GetAsync($"{Base}/usage?type={ObjectMemberType.Vm}&id=dc%2F100");
        var search = await client.GetAsync($"{Base}/search?q=a");
        var create = await client.PostAsJsonAsync($"{Base}/groups", Request("interdit"));

        Assert.Multiple(() =>
        {
            Assert.That(usage.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(search.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "ObjectSearch_WhenCallerCannotManageRights_ShouldAnswerForbidden");
            Assert.That(create.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task Object_WhenDeletionIsAsked_ShouldNotExistAsAnAction()
    {
        var vm = Uri.EscapeDataString(AccessRules.VmScopeId(_Dc.Id, 100));

        var usage = await _Admin.DeleteAsync($"{Base}/usage?type={ObjectMemberType.Vm}&id={vm}");
        var objects = await _Admin.DeleteAsync($"{Base}/search?type={ObjectMemberType.Vm}&q={vm}");

        Assert.Multiple(() =>
        {
            Assert.That(usage.StatusCode, Is.EqualTo(HttpStatusCode.MethodNotAllowed));
            Assert.That(objects.StatusCode, Is.EqualTo(HttpStatusCode.MethodNotAllowed));
            Assert.That(typeof(Controllers.ObjectGroupsController).GetMethods().Where(m => m.Name.StartsWith("Delete", StringComparison.Ordinal)).Select(m => m.Name),
                Is.EqualTo(new[] { "DeleteAsync" }), "seuls les groupes se suppriment");
        });
    }

    [Test]
    public async Task ObjectSearch_WhenTheTypeIsANodeOrAFirewallProfileOrNone_ShouldListThem()
    {
        // The picker offers everything a group can contain: datacenter nodes, firewall profiles (read from the database).
        var key = Unique("pf");
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.FirewallProfiles.Add(new FirewallProfileRow { Key = key, Name = "Profil " + key, UpdatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        var nodes = await GetAsync<IReadOnlyList<ObjectSearchResultDto>>($"{Base}/search?type={ObjectMemberType.Node}&datacenterId={_Dc.Id}");
        var profiles = await GetAsync<IReadOnlyList<ObjectSearchResultDto>>($"{Base}/search?type={ObjectMemberType.FirewallProfile}&q={key}");
        // Without a chosen type, the search also finds ISOs and networks.
        var iso = await GetAsync<IReadOnlyList<ObjectSearchResultDto>>($"{Base}/search?q=debian-13&datacenterId={_Dc.Id}");
        var network = await GetAsync<IReadOnlyList<ObjectSearchResultDto>>($"{Base}/search?q=vnet20&datacenterId={_Dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(iso.Select(o => o.Type), Does.Contain(ObjectMemberType.Iso));
            Assert.That(network.Select(o => o.Type), Does.Contain(ObjectMemberType.Network));
            Assert.That(nodes, Is.Not.Empty);
            Assert.That(nodes, Has.All.Property(nameof(ObjectSearchResultDto.Type)).EqualTo(ObjectMemberType.Node));
            Assert.That(profiles.Select(p => (p.Type, p.Id)), Is.EqualTo(new[] { (ObjectMemberType.FirewallProfile, key) }));
        });
    }

    [Test]
    public async Task ObjectSearch_WhenTheTypeIsADockerHostOrAPbsDatastore_ShouldListThemByTheirVmAndServerName()
    {
        // The Docker host shows through its VM (guest name), the PBS datastore through its server (read like the other PBS reads, cached).
        var vm = (await GetAsync<IReadOnlyList<ObjectSearchResultDto>>($"{Base}/search?type={ObjectMemberType.Vm}&datacenterId={_Dc.Id}"))[0];
        var vmId = int.Parse(vm.Id[(vm.Id.IndexOf('/', StringComparison.Ordinal) + 1)..], System.Globalization.CultureInfo.InvariantCulture);
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.DockerHosts.Add(new DockerHostRow { DatacenterId = _Dc.Id, VmId = vmId, Address = "10.0.0.9", User = "wilco", StacksDir = "/opt/stacks", CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        var pbsResponse = await _Admin.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer());
        var pbs = (await pbsResponse.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!;
        var hosts = await GetAsync<IReadOnlyList<ObjectSearchResultDto>>($"{Base}/search?type={ObjectMemberType.DockerHost}");
        var stores = await GetAsync<IReadOnlyList<ObjectSearchResultDto>>($"{Base}/search?type={ObjectMemberType.Datastore}");
        var everything = await GetAsync<IReadOnlyList<ObjectSearchResultDto>>($"{Base}/search");

        Assert.Multiple(() =>
        {
            Assert.That(hosts.Select(h => (h.Type, h.Id, h.Label, h.Detail)), Is.EqualTo(new[] { (ObjectMemberType.DockerHost, vm.Id, vm.Label, _Dc.Name) }));
            Assert.That(stores, Is.Not.Empty);
            Assert.That(stores.All(d => d.Type == ObjectMemberType.Datastore && d.Id.StartsWith(pbs.Id + "/", StringComparison.Ordinal) && d.Detail == pbs.Name), Is.True);
            Assert.That(stores.Select(d => d.Label), Does.Contain("backups"));
            Assert.That(everything.Select(o => o.Type), Does.Contain(ObjectMemberType.DockerHost).And.Contain(ObjectMemberType.Datastore));
        });
    }

    [Test]
    public async Task ObjectSearch_WhenALaboEnvironmentOrAClientIsListed_ShouldNameItsDatacenterNotItsId()
    {
        var name = Unique("lab");
        var code = Unique("cl");
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.LaboEnvironments.Add(new LaboEnvironmentRow
            {
                Id = Guid.NewGuid().ToString("N"), Name = name, OwnerId = "user:x", DatacenterId = _Dc.Id, CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddDays(1)
            });
            db.Clients.Add(new ClientRow { Code = code, Name = "Client " + code, DatacenterId = _Dc.Id, Pool = "p-" + code });
            await db.SaveChangesAsync();
        }

        var labs = await GetAsync<IReadOnlyList<ObjectSearchResultDto>>($"{Base}/search?type={ObjectMemberType.LaboEnvironment}&q={name}");
        var clients = await GetAsync<IReadOnlyList<ObjectSearchResultDto>>($"{Base}/search?type={ObjectMemberType.Client}&q={code}");

        Assert.Multiple(() =>
        {
            Assert.That(labs.Select(l => l.Detail), Is.EqualTo(new[] { _Dc.Name }));
            Assert.That(clients.Select(c => c.Detail), Is.EqualTo(new[] { _Dc.Name }));
            Assert.That(_Dc.Name, Is.Not.EqualTo(_Dc.Id), "le test doit distinguer le nom de l'identifiant");
        });
    }

    [Test]
    public async Task ObjectSearch_WhenFilteredByType_ShouldReturnOnlyThatType()
    {
        var vms = await GetAsync<IReadOnlyList<ObjectSearchResultDto>>($"{Base}/search?type={ObjectMemberType.Vm}&datacenterId={_Dc.Id}");
        var storages = await GetAsync<IReadOnlyList<ObjectSearchResultDto>>($"{Base}/search?type={ObjectMemberType.Storage}&datacenterId={_Dc.Id}");
        var named = await GetAsync<IReadOnlyList<ObjectSearchResultDto>>($"{Base}/search?q={Uri.EscapeDataString(vms[0].Label)}&datacenterId={_Dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(vms, Is.Not.Empty);
            Assert.That(vms.Select(v => v.Type).Distinct(), Is.EqualTo(new[] { ObjectMemberType.Vm }));
            Assert.That(vms.All(v => v.Id.StartsWith(_Dc.Id + "/", StringComparison.Ordinal)), Is.True);
            Assert.That(storages.Select(v => v.Type).Distinct(), Is.EqualTo(new[] { ObjectMemberType.Storage }));
            Assert.That(named.Select(n => n.Id), Does.Contain(vms[0].Id));
        });
    }

    [Test]
    public async Task ObjectGroup_WhenAMemberVanishesInProxmox_ShouldMarkItNotFound()
    {
        var vm = (await GetAsync<IReadOnlyList<ObjectSearchResultDto>>($"{Base}/search?type={ObjectMemberType.Vm}&datacenterId={_Dc.Id}"))[0];
        var gone = AccessRules.VmScopeId(_Dc.Id, 987655);
        var group = await CreateAsync(Unique("nf"), Member(ObjectMemberType.Vm, vm.Id), Member(ObjectMemberType.Vm, gone));

        var read = await GetAsync<ObjectGroupDto>($"{Base}/groups/{group.Id}");
        // "What they have access to" also says "not found" (it read the groups without the flag).
        var user = await CreateUserAsync(Unique("Nora"));
        await GrantAsync(user.Id, Profiles.LectureInfra, group.Id);
        var explained = await GetAsync<AccessExplanationDto>($"/api/rights/explain/user:{user.Id}");
        var texts = explained.Sections.SelectMany(s => s.Lines).Select(l => l.Text).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(read.Members.Single(m => m.Id == gone).NotFound, Is.True);
            Assert.That(read.Members.Single(m => m.Id == vm.Id).NotFound, Is.False);
            Assert.That(texts.Count(t => t.Contains(string.Format(System.Globalization.CultureInfo.CurrentCulture, global::Entities.Resources.Messages.Explain_Object_NotFound, ""), StringComparison.Ordinal)),
                Is.EqualTo(1), "une seule VM introuvable");
        });
    }

    [Test]
    public async Task ObjectGroup_WhenAMemberIsInAnUnknownDatacenter_ShouldAnswerValidationError()
    {
        var response = await _Admin.PostAsJsonAsync($"{Base}/groups", Request(Unique("bad"), Member(ObjectMemberType.Vm, "nowhere/100")));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task ObjectGroup_WhenRenamed_ShouldRelabelItsAssignmentsAndAuditTheChange()
    {
        var group = await CreateAsync(Unique("old"));
        var user = await CreateUserAsync(Unique("ren"));
        await GrantAsync(user.Id, Profiles.LectureInfra, group.Id);
        var renamed = Unique("new");

        await SendAsync<ObjectGroupDto>(HttpMethod.Put, $"{Base}/groups/{group.Id}", Request(renamed, Member(ObjectMemberType.Pool, AccessRules.PoolScopeId(_Dc.Id, "r"))));
        var labels = (await GetAsync<IReadOnlyList<AssignmentDto>>("/api/rights/assignments")).Where(a => a.ScopeId == group.Id).Select(a => a.ScopeLabel);
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        var audit = await db.AuditLog.AsNoTracking().SingleAsync(a => a.Action == AuditActions.ObjectGroupUpdate && a.EntityId == group.Id);

        Assert.Multiple(() =>
        {
            Assert.That(labels, Is.EqualTo(new[] { renamed }));
            Assert.That(audit.Details, Does.Contain(group.Name).And.Contain(renamed).And.Contain("pool r"));
        });
    }

    [Test]
    public async Task Explain_WhenARoleIsGivenOnAnObjectGroup_ShouldNameTheGroupAndItsObjects()
    {
        var pool = AccessRules.PoolScopeId(_Dc.Id, "x-web");
        var child = await CreateAsync(Unique("x-child"), Member(ObjectMemberType.Pool, pool));
        var parent = await CreateAsync(Unique("x-parent"), Member(ObjectMemberType.Group, child.Id));
        var user = await CreateUserAsync(Unique("Xena"));
        await GrantAsync(user.Id, Profiles.LectureInfra, parent.Id);

        var explained = await GetAsync<AccessExplanationDto>($"/api/rights/explain/user:{user.Id}");
        var lines = explained.Sections.SelectMany(s => s.Lines).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(explained.SeesNothing, Is.False);
            Assert.That(lines.Select(l => l.Reason.ObjectGroupName), Does.Contain(parent.Name));
            Assert.That(lines.Where(l => l.Reason.ObjectGroupName == parent.Name).SelectMany(l => l.Reason.Chain), Does.Contain(child.Name),
                "la chaîne nomme le groupe imbriqué");
        });
    }

    private static string Unique(string name) => $"{name}-{Guid.NewGuid().ToString("N")[..6]}";

    private static ObjectGroupMemberDto Member(ObjectMemberType type, string id) => new() { Type = type, Id = id, Label = id[(id.IndexOf('/', StringComparison.Ordinal) + 1)..] };

    private static ObjectGroupUpsertRequest Request(string name, params ObjectGroupMemberDto[] members) => new() { Name = name, Members = members };

    private Task<ObjectGroupDto> CreateAsync(string name, params ObjectGroupMemberDto[] members) =>
        SendAsync<ObjectGroupDto>(HttpMethod.Post, $"{Base}/groups", Request(name, members));

    private async Task<UserDto> CreateUserAsync(string name) =>
        (await SendAsync<TemporaryPasswordDto>(HttpMethod.Post, "/api/rights/users", new UserUpsertRequest
        {
            Login = "u" + Guid.NewGuid().ToString("N")[..10], DisplayName = name
        })).User;

    private Task GrantAsync(string userId, string profile, string groupId) =>
        SendAsync<AssignmentDto>(HttpMethod.Post, "/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = userId, Profile = profile, ScopeType = ScopeType.Group, ScopeId = groupId
        });

    /// <summary>Role given directly on a VM (row written directly: the API only gives on groups).</summary>
    private async Task AddVmRightAsync(string userId, string vm)
    {
        await using var db = await DbAsync();
        db.RoleAssignments.Add(new RoleAssignmentRow
        {
            PrincipalType = PrincipalType.User, PrincipalId = userId, Profile = Profiles.LectureInfra, ScopeType = ScopeType.Vm, ScopeId = vm, ScopeLabel = "web",
            CreatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        _Factory.Services.GetRequiredService<IAccessResolver>().Invalidate();
    }

    private Task<EffectiveAccessDto> AccessAsync(string userId) => GetAsync<EffectiveAccessDto>($"/api/rights/access/user:{userId}");

    /// <summary>Active key narrowed to this group (column written directly, without the keys screen).</summary>
    private async Task<string> AddKeyAsync(string name, string groupId)
    {
        await using var db = await DbAsync();
        db.ApiTokens.Add(new ApiTokenRow
        {
            OwnerId = "user:x", OwnerLogin = "x", OwnerName = "Xavier", Name = name, Hash = Guid.NewGuid().ToString("N"), Hint = "wk_x",
            CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddDays(30), Perimeter = groupId
        });
        await db.SaveChangesAsync();
        return name;
    }

    private Task<WilcoDbContext> DbAsync() => _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();

    private Task<T> GetAsync<T>(string url) => _Admin.GetDataAsync<T>(url);

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object? payload)
    {
        using var request = new HttpRequestMessage(method, url) { Content = payload is null ? null : JsonContent.Create(payload) };
        var response = await _Admin.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }
}
