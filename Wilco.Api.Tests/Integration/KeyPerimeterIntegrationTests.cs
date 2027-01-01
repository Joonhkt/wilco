using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     API/MCP key narrowed to object groups end to end: creation, refusal outside its groups (API and MCP), PBS,
///     clients, audit and settings closed, renewal, narrowing by an administrator, audit.
/// </summary>
[TestFixture]
public sealed class KeyPerimeterIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Admin = null!;
    private DatacenterDto _Dc = null!;
    private GuestSummary _Inside = null!;
    private GuestSummary _Outside = null!;
    private ObjectGroupDto _Dev = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Admin = _Factory.CreateClient();
        _Dc = await ApiFactory.CreateDatacenterAsync(_Admin, DatacenterProtection.Test);
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        var guests = await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(_Dc.Id, CancellationToken.None), CancellationToken.None);
        _Inside = guests.OrderBy(g => g.VmId).First();
        _Outside = guests.OrderBy(g => g.VmId).First(g => g.VmId != _Inside.VmId);
        _Dev = await SendAsync<ObjectGroupDto>(HttpMethod.Post, "/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = Unique("dev"),
            Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Vm, Id = AccessRules.VmScopeId(_Dc.Id, _Inside.VmId), Label = _Inside.Name }]
        });
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        await _Factory.DisposeAsync();
    }

    // The tasks of a template in its group named the clone made by another person (outside its rights) and its author.
    [Test]
    public async Task GuestTasks_WhenAnotherPersonClonedHerVm_ShouldNameNeitherTheCloneNorThePerson()
    {
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        var record = await inventory.GetDatacenterAsync(_Dc.Id, CancellationToken.None);
        var upid = _Factory.FakePveState.StartBackup(_Inside.VmId);
        _Factory.FakePveState.EndBackup(upid);
        await _Factory.Services.GetRequiredService<ITaskTracker>().TrackAsync(record, upid, $"Cloner {_Inside.Name} en {_Outside.Name}",
            new AppUser("autre-personne", "autre@example.com", [UserRoles.DevOps], null, null));
        using var key = KeyClient((await CreateAsync(Unique("clone"), [_Dev.Id])).Token);
        var url = $"/api/tasks/guests/{_Dc.Id}/{_Inside.VmId}";

        var admin = await _Admin.GetStringAsync(url);
        var seen = await key.GetStringAsync(url);

        Assert.Multiple(() =>
        {
            Assert.That(admin, Does.Contain($"en {_Outside.Name}").And.Contain("autre@example.com"), "garde du test : le datacenter entier lit tout");
            Assert.That(seen, Does.Contain($"Cloner {_Inside.Name} en ").And.Not.Contain(_Outside.Name).And.Not.Contain("autre@example.com"));
        });
    }

    [Test]
    public async Task Get_WhenTheKeyHasAGroup_ShouldSeeItsVmOnly()
    {
        using var key = KeyClient((await CreateAsync(Unique("vm"), [_Dev.Id])).Token);

        var inside = await key.GetAsync($"/api/datacenters/{_Dc.Id}/guests/{_Inside.VmId}");
        var outside = await key.GetAsync($"/api/datacenters/{_Dc.Id}/guests/{_Outside.VmId}");

        Assert.Multiple(() =>
        {
            Assert.That(inside.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(outside.StatusCode, Is.AnyOf(HttpStatusCode.NotFound, HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task Power_WhenTheVmIsOutsideTheKeyGroups_ShouldBeRefusedAndAudited()
    {
        var created = await CreateAsync(Unique("power"), [_Dev.Id]);
        using var key = KeyClient(created.Token);
        var since = DateTimeOffset.UtcNow;

        var response = await key.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/guests/{_Outside.VmId}/power", new PowerRequest { Action = PowerAction.Start });

        await using var db = await AuditAsync();
        var refused = await db.AuditLog.AsNoTracking().Where(a => a.Action == AuditActions.AccessDenied && a.Timestamp >= since).ToListAsync();
        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.AnyOf(HttpStatusCode.NotFound, HttpStatusCode.Forbidden));
            Assert.That(refused, Is.Not.Empty, "refus tracé");
        });
    }

    [TestCase("/api/pbs")]
    [TestCase("/api/clients")]
    [TestCase("/api/audit")]
    [TestCase("/api/settings")]
    [TestCase("/api/rights/objects/groups")]
    public async Task Get_WhenTheKeyHasGroups_ShouldAnswerForbiddenOnPbsClientsAuditSettingsAndRights(string url)
    {
        using var key = KeyClient((await CreateAsync(Unique("closed"), [ObjectGroupRules.BuiltInId(_Dc.Id)])).Token);
        using var everywhere = KeyClient((await CreateAsync(Unique("open"), null)).Token);

        var narrowed = await key.GetAsync(url);
        var open = await everywhere.GetAsync(url);

        Assert.Multiple(() =>
        {
            Assert.That(narrowed.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), url);
            Assert.That(open.StatusCode, Is.EqualTo(HttpStatusCode.OK), "même clé sans groupe : " + url);
        });
    }

    [Test]
    public async Task CreateKey_WhenPerimeterIsAbsent_ShouldBehaveAsBefore()
    {
        var created = await CreateAsync(Unique("before"), null);
        using var key = KeyClient(created.Token);

        var outside = await key.GetAsync($"/api/datacenters/{_Dc.Id}/guests/{_Outside.VmId}");
        var row = await RowAsync(created.Info.Id);

        Assert.Multiple(() =>
        {
            Assert.That(row.Perimeter, Is.Null);
            Assert.That(created.Info.Perimeter, Is.Null);
            Assert.That(outside.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task CreateKey_WhenAGroupIsNotThePersons_ShouldRefuse()
    {
        var prod = await SendAsync<ObjectGroupDto>(HttpMethod.Post, "/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = Unique("prod"),
            Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Vm, Id = AccessRules.VmScopeId(_Dc.Id, _Outside.VmId), Label = _Outside.Name }]
        });
        var user = (await SendAsync<TemporaryPasswordDto>(HttpMethod.Post, "/api/rights/users",
            new UserUpsertRequest { Login = "u" + Guid.NewGuid().ToString("N")[..10], DisplayName = Unique("zoe") })).User;
        await SendAsync<AssignmentDto>(HttpMethod.Post, "/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = user.Id, Profile = Profiles.OperateurInfra, ScopeType = ScopeType.Group, ScopeId = _Dev.Id
        });
        await using (var db = await DbAsync())
            await db.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(set => set.SetProperty(u => u.MustChangePassword, false));
        _Factory.Services.GetRequiredService<IAccessResolver>().Invalidate();
        var tokens = _Factory.Services.GetRequiredService<IApiTokenService>();
        var owner = new AccessInputs(RightsService.UserPrincipalPrefix + user.Id, user.DisplayName, [], []);

        string? refusal = null;
        try
        {
            await tokens.CreateAsync(owner, user.DisplayName, new ApiTokenCreateRequest { Name = Unique("prod"), Perimeter = [prod.Id] },
                new HashSet<string>(StringComparer.Ordinal) { Capabilities.Infrastructure }, AppUser.System, CancellationToken.None);
        }
        catch (ApiException ex)
        {
            refusal = ex.Message;
        }

        var allowed = await tokens.CreateAsync(owner, user.DisplayName, new ApiTokenCreateRequest { Name = Unique("dev"), Perimeter = [_Dev.Id] },
            new HashSet<string>(StringComparer.Ordinal) { Capabilities.Infrastructure }, AppUser.System, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(refusal, Does.Contain(prod.Id), "groupe nommé par ce qui a été demandé");
            Assert.That(allowed.Info.Perimeter, Is.EqualTo(new[] { _Dev.Id }));
        });
    }

    /// <summary>An action queued behind the lock of a VM may start long after: what was allowed when it was asked no longer counts.</summary>
    [TestCase("moved", false)]
    [TestCase("withdrawn", false)]
    [TestCase("revoked", false)]
    [TestCase("kept", true)]
    public async Task Power_WhenItWaitedForTheVm_ShouldBeJudgedAgainWhenItsTurnComes(string meanwhile, bool done)
    {
        var poll = await _Admin.PutAsJsonAsync($"/api/settings/{OperationsSettings.LockWaitPollSeconds.Key}", new SettingUpdateRequest { Value = "1" });
        Assert.That(poll.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        ObjectGroupUpsertRequest Holding(string name, GuestSummary guest) => new()
        {
            Name = name, Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Vm, Id = AccessRules.VmScopeId(_Dc.Id, guest.VmId), Label = guest.Name }]
        };
        var name = Unique("turn");
        var group = await SendAsync<ObjectGroupDto>(HttpMethod.Post, "/api/rights/objects/groups", Holding(name, _Inside));
        var user = (await SendAsync<TemporaryPasswordDto>(HttpMethod.Post, "/api/rights/users",
            new UserUpsertRequest { Login = "u" + Guid.NewGuid().ToString("N")[..10], DisplayName = Unique("ida") })).User;
        var right = await SendAsync<AssignmentDto>(HttpMethod.Post, "/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = user.Id, Profile = Profiles.OperateurInfra, ScopeType = ScopeType.Group, ScopeId = group.Id
        });
        await using (var db = await DbAsync())
            await db.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(set => set.SetProperty(u => u.MustChangePassword, false));
        _Factory.Services.GetRequiredService<IAccessResolver>().Invalidate();
        var tokens = _Factory.Services.GetRequiredService<IApiTokenService>();
        var created = await tokens.CreateAsync(new AccessInputs(RightsService.UserPrincipalPrefix + user.Id, user.DisplayName, [], []), user.DisplayName,
            new ApiTokenCreateRequest { Name = Unique("turn") }, new HashSet<string>(StringComparer.Ordinal) { Capabilities.VmPower },
            AppUser.System, CancellationToken.None);
        await using (var db = await DbAsync())
            await db.ApiTokens.Where(t => t.Id == created.Info.Id).ExecuteUpdateAsync(set => set.SetProperty(t => t.Scope, "vms:w"));
        using var key = KeyClient(created.Token);
        var running = (await _Admin.GetDataAsync<GuestDetailDto>($"/api/datacenters/{_Dc.Id}/guests/{_Inside.VmId}")).Summary.IsRunning;
        _Factory.FakePveState.SetLock(_Inside.VmId, "backup");
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/datacenters/{_Dc.Id}/guests/{_Inside.VmId}/power")
            {
                Content = JsonContent.Create(new PowerRequest { Action = running ? PowerAction.Reset : PowerAction.Start }, options: ApiFactory.Json)
            };
            request.Headers.Add(ApiHeaders.QueueIfBusy, "1");
            using var answer = await key.SendAsync(request);
            var queued = (await answer.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!;
            Assert.That(queued.Data?.Job, Is.Not.Null, $"{(int)answer.StatusCode} {queued.Error?.Message}");

            if (meanwhile == "moved")
                await SendAsync<ObjectGroupDto>(HttpMethod.Put, $"/api/rights/objects/groups/{group.Id}", Holding(name, _Outside));
            else if (meanwhile == "withdrawn")
                Assert.That((await _Admin.DeleteAsync($"/api/rights/assignments/{right.Id}")).IsSuccessStatusCode, Is.True);
            else if (meanwhile == "revoked")
                await tokens.RevokeAsync(created.Info.Id, new AppUser(RightsService.UserPrincipalPrefix + user.Id, user.DisplayName, [], null, null), CancellationToken.None);
            _Factory.FakePveState.SetLock(_Inside.VmId, null);

            JobDto job;
            var left = 100;
            while (!(job = await _Admin.GetDataAsync<JobDto>($"/api/jobs/{queued.Data!.Job!.Id}")).IsFinished && left-- > 0)
                await Task.Delay(200);
            var said = string.Join(" | ", job.Steps.Select(s => $"{s.Label} {s.State} {s.Message}"));
            Assert.That(job.State == JobState.Ok, Is.EqualTo(done), said);
            Assert.That(job.Steps[0].State, Is.EqualTo(JobState.Ok), said);
        }
        finally
        {
            _Factory.FakePveState.SetLock(_Inside.VmId, null);
        }
    }

    [Test]
    public async Task CreateKey_WhenItHasGroups_ShouldAuditTheirNames()
    {
        var name = Unique("audit");
        await CreateAsync(name, [_Dev.Id]);

        await using var db = await AuditAsync();
        var entry = await db.AuditLog.AsNoTracking().Where(a => a.Action == AuditActions.ApiTokenCreate && a.EntityName == name).SingleAsync();

        Assert.That(entry.Details + entry.DetailParts, Does.Contain(_Dev.Name));
    }

    [Test]
    public async Task RenewKey_WhenTheKeyHasGroups_ShouldKeepThem()
    {
        var created = await CreateAsync(Unique("renew"), [_Dev.Id]);

        var renewed = await SendAsync<ApiTokenCreatedDto>(HttpMethod.Post, $"/api/me/tokens/{created.Info.Id}/renew", null);
        using var key = KeyClient(renewed.Token);
        var outside = await key.GetAsync($"/api/datacenters/{_Dc.Id}/guests/{_Outside.VmId}");
        var row = await RowAsync(renewed.Info.Id);

        Assert.Multiple(() =>
        {
            Assert.That(row.Perimeter, Is.EqualTo(_Dev.Id));
            Assert.That(outside.StatusCode, Is.AnyOf(HttpStatusCode.NotFound, HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task UpdateAnyScope_WhenAnAdministratorWidensAKey_ShouldRefuseAndNarrowingShouldBeAudited()
    {
        var created = await CreateAsync(Unique("admin"), null);
        var scope = (await RowAsync(created.Info.Id)).Scope!;

        var narrowed = await _Admin.PutAsJsonAsync($"/api/admin/tokens/{created.Info.Id}/scope", new ApiTokenScopeRequest { Scope = scope, Perimeter = [_Dev.Id] });
        var widened = await _Admin.PutAsJsonAsync($"/api/admin/tokens/{created.Info.Id}/scope", new ApiTokenScopeRequest { Scope = scope, Perimeter = [] });

        await using var db = await AuditAsync();
        var audit = await db.AuditLog.AsNoTracking().Where(a => a.Action == AuditActions.ApiTokenScope && a.EntityName == created.Info.Name).ToListAsync();
        var narrowedBody = await narrowed.Content.ReadAsStringAsync();
        var row = await RowAsync(created.Info.Id);
        Assert.Multiple(() =>
        {
            Assert.That(narrowed.StatusCode, Is.EqualTo(HttpStatusCode.OK), narrowedBody);
            Assert.That(widened.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(row.Perimeter, Is.EqualTo(_Dev.Id));
            Assert.That(audit.Select(a => a.Details + a.DetailParts), Has.Some.Contains(_Dev.Name));
        });
    }

    [Test]
    public async Task UpdateAnyScope_WhenTheScopeIsUnchangedAndNoPerimeterIsSent_ShouldWriteNothing()
    {
        var created = await CreateAsync(Unique("same"), null);
        var scope = (await RowAsync(created.Info.Id)).Scope!;

        var same = await _Admin.PutAsJsonAsync($"/api/admin/tokens/{created.Info.Id}/scope", new ApiTokenScopeRequest { Scope = scope });

        await using var db = await AuditAsync();
        var audit = await db.AuditLog.AsNoTracking().CountAsync(a => a.Action == AuditActions.ApiTokenScope && a.EntityName == created.Info.Name);
        Assert.Multiple(() =>
        {
            Assert.That(same.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(audit, Is.Zero, "rien de changé : rien d'audité");
        });
    }

    [Test]
    public async Task UpdateMyScope_WhenTheKeyIsEditedToAGroup_ShouldRefuseOutsideItAndAuditTheChange()
    {
        var created = await CreateAsync(Unique("edit"), null);
        using var key = KeyClient(created.Token);
        var before = await key.GetAsync($"/api/datacenters/{_Dc.Id}/guests/{_Outside.VmId}");
        var since = DateTimeOffset.UtcNow;

        var updated = await SendAsync<ApiTokenDto>(HttpMethod.Put, $"/api/me/tokens/{created.Info.Id}/scope",
            new ApiTokenScopeRequest { Scope = ApiTokenScopes.WriteAll, Perimeter = [_Dev.Id] });
        var inside = await key.GetAsync($"/api/datacenters/{_Dc.Id}/guests/{_Inside.VmId}");
        var outside = await key.GetAsync($"/api/datacenters/{_Dc.Id}/guests/{_Outside.VmId}");

        await using var db = await AuditAsync();
        var audit = await db.AuditLog.AsNoTracking().Where(a => a.Action == AuditActions.ApiTokenScope && a.EntityName == created.Info.Name && a.Timestamp >= since).ToListAsync();
        Assert.Multiple(() =>
        {
            Assert.That(before.StatusCode, Is.EqualTo(HttpStatusCode.OK), "avant : partout");
            Assert.That(updated.PerimeterGroups, Is.EqualTo(new[] { new ApiTokenPerimeterGroupDto(_Dev.Id, _Dev.Name, false) }));
            Assert.That(inside.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(outside.StatusCode, Is.AnyOf(HttpStatusCode.NotFound, HttpStatusCode.Forbidden), "hors de son groupe");
            Assert.That(audit.Select(a => a.Details + a.DetailParts), Has.Some.Contains(_Dev.Name), "changement tracé");
        });
    }

    // Allowed addresses and a refused group in the same request: nothing is written, nothing is traced.
    [Test]
    public async Task UpdateMyScope_WhenThePerimeterIsRefused_ShouldNotWriteTheAllowedIps()
    {
        var created = await CreateAsync(Unique("ips"), null);
        var since = DateTimeOffset.UtcNow;

        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/me/tokens/{created.Info.Id}/scope")
        {
            Content = JsonContent.Create(new ApiTokenScopeRequest { Scope = ApiTokenScopes.WriteAll, AllowedIps = "192.0.2.10", Perimeter = ["groupe-inconnu"] })
        };
        var response = await _Admin.SendAsync(request);

        var row = await RowAsync(created.Info.Id);
        await using var db = await AuditAsync();
        var audit = await db.AuditLog.AsNoTracking().CountAsync(a => a.Action == AuditActions.ApiTokenScope && a.EntityName == created.Info.Name && a.Timestamp >= since);
        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(row.AllowedIps, Is.Null, "demande refusée en entier");
            Assert.That(audit, Is.Zero);
        });
    }

    [Test]
    public async Task UpdateMyScope_WhenTheKeyIsEditedBackToEverywhere_ShouldSeeOutsideAgain()
    {
        var created = await CreateAsync(Unique("back"), [_Dev.Id]);
        using var key = KeyClient(created.Token);

        var updated = await SendAsync<ApiTokenDto>(HttpMethod.Put, $"/api/me/tokens/{created.Info.Id}/scope",
            new ApiTokenScopeRequest { Scope = ApiTokenScopes.WriteAll, Perimeter = [] });
        var outside = await key.GetAsync($"/api/datacenters/{_Dc.Id}/guests/{_Outside.VmId}");

        Assert.Multiple(() =>
        {
            Assert.That(updated.Perimeter, Is.Null);
            Assert.That(updated.PerimeterGroups, Is.Empty);
            Assert.That(outside.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task ListMyTokens_WhenTheKeyHasGroups_ShouldNameThemAndProposeTheGroupsOfThePerson()
    {
        var created = await CreateAsync(Unique("list"), [_Dev.Id]);

        var list = await SendAsync<ApiTokenListDto>(HttpMethod.Get, "/api/me/tokens", null);
        var token = list.Tokens.Single(t => t.Id == created.Info.Id);
        var admin = (await SendAsync<List<ApiTokenAdminDto>>(HttpMethod.Get, "/api/admin/tokens", null)).Single(t => t.Token.Id == created.Info.Id);

        Assert.Multiple(() =>
        {
            Assert.That(token.PerimeterGroups.Select(g => g.Name), Is.EqualTo(new[] { _Dev.Name }));
            Assert.That(list.Groups.Select(g => g.Id), Does.Contain(_Dev.Id).And.Contain(ObjectGroupRules.BuiltInId(_Dc.Id)));
            Assert.That(admin.Groups.Select(g => g.Id), Does.Contain(_Dev.Id), "resserrer : garder son groupe");
            Assert.That(admin.Groups.Select(g => g.Id), Does.Not.Contain(ObjectGroupRules.BuiltInId(_Dc.Id)), "resserrer : pas le datacenter entier, qui élargit");
        });
    }

    [Test]
    public async Task McpListGuests_WhenTheKeyHasOneGroup_ShouldListOnlyItsVmsAndDescribeTheKey()
    {
        await using var mcp = await ConnectAsync((await CreateAsync(Unique("mcp"), [_Dev.Id])).Token);

        var guests = Text(await mcp.CallToolAsync("list_guests", new Dictionary<string, object?>()));
        var outside = await mcp.CallToolAsync("get_guest", new Dictionary<string, object?> { ["datacenter"] = _Dc.Id, ["vmId"] = _Outside.VmId });
        var described = Text(await mcp.CallToolAsync("describe_key", new Dictionary<string, object?>()));

        Assert.Multiple(() =>
        {
            Assert.That(guests, Does.Contain(_Inside.Name));
            Assert.That(guests, Does.Not.Contain(_Outside.Name));
            Assert.That(outside.IsError, Is.True, "hors de ses groupes : refusé comme par l'API");
            Assert.That(described, Does.Contain(_Dev.Name));
        });
    }

    /// <summary>
    ///     MCP: role with VM creation on an object group and also the Lab and clients, key narrowed to that
    ///     group; why_hidden of create_vm, delete_guest, clone_guest said "the person does not have the function" (computed rights: a group
    ///     is expanded per object, never <see cref="ScopeType.Group" />), instead of the whole datacenter requested.
    /// </summary>
    [Test]
    public async Task McpWhyHidden_WhenTheKeyIsNarrowedToAGroupAndThePersonAlsoHoldsLaboAndClients_ShouldBlameTheWholeDatacenter()
    {
        var role = await SendAsync<RoleDto>(HttpMethod.Post, "/api/rights/roles", new RoleUpsertRequest
        {
            Name = Unique("t16-mcp-role"), Description = "why_hidden",
            Functions = [Capabilities.Infrastructure, Capabilities.VmPower, Capabilities.VmCreate, Capabilities.VmSnapshots, Capabilities.LaboUse, Capabilities.ClientsView]
        });
        var user = (await SendAsync<TemporaryPasswordDto>(HttpMethod.Post, "/api/rights/users",
            new UserUpsertRequest { Login = "u" + Guid.NewGuid().ToString("N")[..10], DisplayName = Unique("lim") })).User;
        foreach (var (scope, id) in new[] { (ScopeType.Group, _Dev.Id), (ScopeType.Labo, (string?)null), (ScopeType.All, null) })
        {
            await SendAsync<AssignmentDto>(HttpMethod.Post, "/api/rights/assignments", new AssignmentRequest
            {
                PrincipalType = PrincipalType.User, PrincipalId = user.Id, Profile = scope == ScopeType.All ? Profiles.SupportClient : role.Id, ScopeType = scope, ScopeId = id
            });
        }

        await using (var db = await DbAsync())
            await db.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(set => set.SetProperty(u => u.MustChangePassword, false));
        _Factory.Services.GetRequiredService<IAccessResolver>().Invalidate();
        var owner = new AccessInputs(RightsService.UserPrincipalPrefix + user.Id, user.DisplayName, [], []);
        var key = await _Factory.Services.GetRequiredService<IApiTokenService>().CreateAsync(owner, user.DisplayName,
            new ApiTokenCreateRequest { Name = Unique("t16-mcp-grp"), Days = 7, Scope = ApiTokenScopes.WriteAll, Perimeter = [_Dev.Id] },
            new HashSet<string>(role.Functions, StringComparer.Ordinal), AppUser.System, CancellationToken.None);
        await using var mcp = await ConnectAsync(key.Token);

        foreach (var tool in new[] { "delete_guest", "create_vm", "clone_guest" })
        {
            var why = Text(await mcp.CallToolAsync("why_hidden", new Dictionary<string, object?> { ["tool"] = tool }));
            Assert.That(why, Does.Contain("demandée sur un datacenter entier").And.Not.Contain("n'a pas la fonction"), tool);
        }
    }

    /// <summary>
    ///     MCP: a key narrowed to a single VM tries each tool on what is outside its group (the neighbouring VM, its
    ///     datacenter, its node, a storage), with the name retyped correctly. No action goes through and each refusal is traced; no read names
    ///     the neighbouring VM.
    /// </summary>
    [Test]
    public async Task McpTools_WhenTheKeyHasOneVmGroup_ShouldNeverActOrReadOutsideIt()
    {
        // All the tools (those a key without a group sees), even those the narrowed key does not see: a hidden tool can still be called.
        await using var open = await ConnectAsync((await CreateAsync(Unique("all"), null)).Token);
        await using var mcp = await ConnectAsync((await CreateAsync(Unique("sweep"), [_Dev.Id])).Token);
        var since = DateTimeOffset.UtcNow;
        var tools = (await open.ListToolsAsync()).Where(t => !_KeyOwnTools.Contains(t.Name)).ToList();
        var writes = tools.Where(t => t.ProtocolTool.Annotations?.ReadOnlyHint != true).Select(t => t.Name).ToList();
        var done = new List<string>();
        var leaks = new List<string>();
        foreach (var tool in tools)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            CallToolResult result;
            try
            {
                result = await mcp.CallToolAsync(tool.Name, Outside(tool.ProtocolTool.InputSchema), cancellationToken: timeout.Token);
            }
            catch (OperationCanceledException)
            {
                continue;
            }
            catch (McpProtocolException)
            {
                // Refused by the roles of the tool class before the gate: the trace is checked further down.
                continue;
            }

            var text = Text(result);
            if (result.IsError == true)
                continue;
            if (writes.Contains(tool.Name))
                done.Add($"{tool.Name} : {text[..Math.Min(160, text.Length)]}");
            else if (text.Contains(_Outside.Name, StringComparison.Ordinal))
                leaks.Add(tool.Name);
        }

        await using var db = await AuditAsync();
        var traced = (await db.AuditLog.AsNoTracking().Where(a => (a.Action == AuditActions.AccessDenied || a.Action == AuditActions.ParameterRefused) && a.Timestamp >= since).ToListAsync())
            .Where(a => !string.Concat(a.Details, a.DetailParts).Contains("HTTP 429", StringComparison.Ordinal)).Select(a => a.EntityId).ToHashSet(StringComparer.Ordinal);
        var silent = writes.Where(w => !traced.Contains("MCP " + w)).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(writes, Has.Count.GreaterThan(300), "les gestes du serveur MCP sont parcourus");
            Assert.That(done, Is.Empty, "gestes faits hors du groupe de la clé");
            Assert.That(silent, Is.Empty, "gestes refusés sans trace");
            Assert.That(leaks, Is.Empty, "lectures qui nomment la VM hors du groupe");
        });
    }

    /// <summary>
    ///     A key narrowed to one VM reads neither an "everywhere" Health decision (title, author, comment), nor the install command
    ///     of the maintenance script of a datacenter it does not see entirely (199 KB with the authorized_keys line).
    /// </summary>
    [Test]
    public async Task Reads_WhenTheKeyHasOneVmGroup_ShouldHideEverywhereDecisionsAndTheInstallCommand()
    {
        Assert.That((await _Admin.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var report = await SendAsync<HealthReportDto>(HttpMethod.Post, "/api/health/refresh", null);
        var finding = report.Sections.Single(s => s.Id == _Dc.Id).Findings.First(f => f.Check is not null && f.Key is not null);
        var decision = await SendAsync<HealthDecisionDto>(HttpMethod.Post, "/api/health/decisions",
            new HealthIgnoreRequest { Key = finding.Key!, Scope = HealthIgnoreScope.Check, Reason = HealthIgnoreReason.NotApplicable, Days = 30 });
        using var key = KeyClient((await CreateAsync(Unique("t6"), [_Dev.Id])).Token);
        try
        {
            var keyDecisions = await key.GetDataAsync<IReadOnlyList<HealthDecisionDto>>("/api/health/decisions");
            var keyReport = await key.GetDataAsync<HealthReportDto>("/api/health");
            var keyScript = await key.GetDataAsync<NodeSshScriptHostsDto>($"/api/node-ssh-scripts?datacenterId={_Dc.Id}");
            var adminScript = await SendAsync<NodeSshScriptHostsDto>(HttpMethod.Get, $"/api/node-ssh-scripts?datacenterId={_Dc.Id}", null);
            var adminDecisions = await SendAsync<IReadOnlyList<HealthDecisionDto>>(HttpMethod.Get, "/api/health/decisions", null);

            Assert.Multiple(() =>
            {
                Assert.That(keyDecisions, Is.Empty);
                Assert.That(keyReport.Ignored, Is.Empty);
                Assert.That(keyScript.InstallCommand, Is.Null);
                Assert.That(adminScript.InstallCommand, Is.Not.Null, "le datacenter entier : la commande reste");
                Assert.That(adminDecisions.Select(d => d.Id), Does.Contain(decision.Id));
            });
        }
        finally
        {
            await SendAsync<HealthDecisionDto>(HttpMethod.Delete, $"/api/health/decisions/{decision.Id}", null);
            await _Admin.DeleteAsync("/api/node-ssh/key");
        }
    }

    /// <summary>
    ///     Outside the sweep: wilco's Docker public key (a single one, without a datacenter, as in
    ///     AttackSweep), and the first 8 Lab tools (with no action reused: its own environments only, guarded by the Lab roles).
    /// </summary>
    private static readonly HashSet<string> _KeyOwnTools = new(StringComparer.Ordinal)
    {
        "key_docker",
        "list_templates", "list_environments", "get_environment", "create_environment", "start_environment", "stop_environment", "extend_environment",
        "delete_environment"
    };

    /// <summary>Arguments of a tool, from its schema: everything targets what is outside the key's group (neighbouring VM, its node, a storage).</summary>
    private Dictionary<string, object?> Outside(System.Text.Json.JsonElement schema)
    {
        var arguments = new Dictionary<string, object?>();
        if (!schema.TryGetProperty("properties", out var properties))
            return arguments;
        var required = schema.TryGetProperty("required", out var list) ? list.EnumerateArray().Select(r => r.GetString()).ToHashSet() : [];
        foreach (var property in properties.EnumerateObject())
        {
            var type = property.Value.TryGetProperty("type", out var t) ? t.ToString() : "string";
            object? value = property.Name switch
            {
                "datacenter" or "destination" or "destinationId" => _Dc.Id,
                "vmId" or "newVmId" => _Outside.VmId,
                "vmIds" => new[] { _Outside.VmId },
                "node" or "targetNode" => _Outside.Node,
                "storage" or "targetStorage" => "local",
                "confirmName" => _Outside.Name,
                // Well-formed values: the refusal must come from the scope, not from an unreadable argument.
                "snapshot" when type.Contains("string", StringComparison.Ordinal) => "attaque",
                "memory" => new[] { $"{_Outside.VmId}=1024" },
                "upid" => $"UPID:{_Outside.Node}:00001234:00005678:65000000:qmstart:{_Outside.VmId}:root@pam:",
                _ when !required.Contains(property.Name) => null,
                _ when property.Value.TryGetProperty("enum", out var values) => values[0].GetString(),
                _ when type.Contains("integer", StringComparison.Ordinal) => property.Value.TryGetProperty("minimum", out var min) ? min.GetInt64() : 1,
                _ when type.Contains("number", StringComparison.Ordinal) => 1,
                _ when type.Contains("array", StringComparison.Ordinal) => property.Value.TryGetProperty("items", out var items)
                                                                          && items.ToString().Contains("integer", StringComparison.Ordinal)
                    ? new object[] { 1 }
                    : new object[] { "x" },
                _ when type.Contains("boolean", StringComparison.Ordinal) => false,
                _ => "x"
            };
            if (value is not null)
                arguments[property.Name] = value;
        }

        if (properties.TryGetProperty("memoryMb", out _))
            arguments["memoryMb"] = 4096;
        return arguments;
    }

    private static string Unique(string name) => $"{name}-{Guid.NewGuid().ToString("N")[..6]}";

    private HttpClient KeyClient(string token)
    {
        var client = _Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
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

    private static string Text(CallToolResult result) => string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));

    private Task<ApiTokenCreatedDto> CreateAsync(string name, IReadOnlyList<string>? perimeter) =>
        SendAsync<ApiTokenCreatedDto>(HttpMethod.Post, "/api/me/tokens",
            new ApiTokenCreateRequest { Name = name, Days = 7, Scope = ApiTokenScopes.WriteAll, Perimeter = perimeter });

    private async Task<ApiTokenRow> RowAsync(long id)
    {
        await using var db = await DbAsync();
        return await db.ApiTokens.AsNoTracking().SingleAsync(t => t.Id == id);
    }

    private Task<AuditDbContext> AuditAsync() => _Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();

    private Task<WilcoDbContext> DbAsync() => _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object? payload)
    {
        using var request = new HttpRequestMessage(method, url) { Content = payload is null ? null : JsonContent.Create(payload) };
        var response = await _Admin.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }
}
