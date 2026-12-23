using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Rights: matrix scope × domain × key, in one table. Each row: an admin's key narrowed to an
///     object group (VM, parent group, node, storage alone, default datacenter, read-only, everywhere) and what it gets on each
///     domain. Invariants: never more than its groups, 404 for what it does not see, 403 for what it sees without the action, PBS, audit
///     and rights closed to a narrowed key, a nested group is worth its subgroups.
/// </summary>
[TestFixture]
public sealed class RightsMatrixIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Admin = null!;
    private DatacenterDto _Dc = null!;
    private GuestSummary _Inside = null!;
    private GuestSummary _Outside = null!;
    private string _Node = "";

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Admin = _Factory.CreateClient();
        _Dc = await ApiFactory.CreateDatacenterAsync(_Admin, DatacenterProtection.Test);
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        var guests = (await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(_Dc.Id, CancellationToken.None), CancellationToken.None))
            .OrderBy(g => g.VmId).ToList();
        _Inside = guests[0];
        _Outside = guests.First(g => g.VmId != _Inside.VmId);
        _Node = _Inside.Node;
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Matrix_WhenAKeyIsNarrowedToEachKindOfGroup_ShouldGetExactlyWhatItsGroupsGive()
    {
        var vm = await GroupAsync("vm", Member(ObjectMemberType.Vm, AccessRules.VmScopeId(_Dc.Id, _Inside.VmId)));
        var parent = await GroupAsync("parent", Member(ObjectMemberType.Group, vm.Id));
        var node = await GroupAsync("noeud", Member(ObjectMemberType.Node, AccessRules.NodeScopeId(_Dc.Id, _Node)));
        var storage = await GroupAsync("stockage", Member(ObjectMemberType.Storage, AccessRules.StorageScopeId(_Dc.Id, "ceph-vm")));
        var guestIn = $"/api/datacenters/{_Dc.Id}/guests/{_Inside.VmId}";
        var guestOut = $"/api/datacenters/{_Dc.Id}/guests/{_Outside.VmId}";
        var nodePage = $"/api/datacenters/{_Dc.Id}/nodes/{_Node}";
        // Key × request × expected status. Page of a node without any member node: 403 "whole datacenter", the old answer (never widened);
        // 404 only for whoever has another member node (NodeMemberRules.Decide).
        (string Key, string[] Perimeter, string Scope, (string Url, HttpStatusCode? Status)[] Cells)[] rows =
        [
            ("vm", [vm.Id], ApiTokenScopes.WriteAll,
                [(guestIn, HttpStatusCode.OK), (guestOut, HttpStatusCode.NotFound), (nodePage, HttpStatusCode.Forbidden), ("/api/pbs", HttpStatusCode.Forbidden),
                 ("/api/audit", HttpStatusCode.Forbidden), ("/api/rights/objects/groups", HttpStatusCode.Forbidden)]),
            ("parent", [parent.Id], ApiTokenScopes.WriteAll,
                [(guestIn, HttpStatusCode.OK), (guestOut, HttpStatusCode.NotFound), (nodePage, HttpStatusCode.Forbidden)]),
            ("noeud", [node.Id], ApiTokenScopes.WriteAll,
                [(guestIn, HttpStatusCode.NotFound), (guestOut, HttpStatusCode.NotFound), (nodePage, HttpStatusCode.OK), ("/api/pbs", HttpStatusCode.Forbidden),
                 ($"/api/datacenters/{_Dc.Id}/maintenance", HttpStatusCode.OK)]),
            ("stockage", [storage.Id], ApiTokenScopes.WriteAll,
                [(guestIn, HttpStatusCode.NotFound), (guestOut, HttpStatusCode.NotFound), (nodePage, HttpStatusCode.Forbidden), ("/api/audit", HttpStatusCode.Forbidden)]),
            ("datacenter", [ObjectGroupRules.BuiltInId(_Dc.Id)], ApiTokenScopes.WriteAll,
                [(guestIn, HttpStatusCode.OK), (guestOut, HttpStatusCode.OK), (nodePage, HttpStatusCode.OK), ("/api/pbs", HttpStatusCode.Forbidden),
                 ("/api/audit", HttpStatusCode.Forbidden), ("/api/settings", HttpStatusCode.Forbidden)]),
            ("partout", [], ApiTokenScopes.WriteAll,
                [(guestOut, HttpStatusCode.OK), ("/api/pbs", HttpStatusCode.OK), ("/api/audit", HttpStatusCode.OK)])
        ];

        var wrong = new List<string>();
        foreach (var (name, perimeter, scope, cells) in rows)
        {
            using var key = await KeyAsync(name, perimeter, scope);
            foreach (var (url, status) in cells)
                if ((await key.GetAsync(url)).StatusCode is var got && got != status)
                    wrong.Add($"{name} GET {url} : {(int)got} au lieu de {(int?)status}");
        }

        // Visible without the action: 403 (read-only on its VM); invisible: 404, never a 403 that would say it exists.
        using var reader = await KeyAsync("lecture", [vm.Id], ApiTokenScopes.ReadAll);
        using var writer = await KeyAsync("ecriture", [parent.Id], ApiTokenScopes.WriteAll);
        var stop = new PowerRequest { Action = PowerAction.Stop };
        var visible = await reader.PostAsJsonAsync(guestIn + "/power", stop);
        var hidden = await writer.PostAsJsonAsync(guestOut + "/power", stop);
        if (visible.StatusCode != HttpStatusCode.Forbidden)
            wrong.Add($"lecture POST power de sa VM : {(int)visible.StatusCode} au lieu de 403");
        if (hidden.StatusCode != HttpStatusCode.NotFound)
            wrong.Add($"parent POST power d'une VM hors groupe : {(int)hidden.StatusCode} au lieu de 404");

        Assert.That(wrong, Is.Empty, string.Join(Environment.NewLine, wrong));
    }

    private static ObjectGroupMemberDto Member(ObjectMemberType type, string id) => new() { Type = type, Id = id, Label = id };

    private async Task<ObjectGroupDto> GroupAsync(string name, ObjectGroupMemberDto member)
    {
        var response = await _Admin.PostAsJsonAsync("/api/rights/objects/groups",
            new ObjectGroupUpsertRequest { Name = $"{name}-{Guid.NewGuid().ToString("N")[..6]}", Members = [member] });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<ObjectGroupDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private async Task<HttpClient> KeyAsync(string name, string[] perimeter, string scope)
    {
        var response = await _Admin.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest
        {
            Name = $"{name}-{Guid.NewGuid().ToString("N")[..6]}", Days = 1, Scope = scope, Perimeter = perimeter.Length == 0 ? null : perimeter
        });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<ApiTokenCreatedDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        var client = _Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.Data!.Token);
        return client;
    }
}
