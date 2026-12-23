using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Member node of an object group end to end, through a key narrowed to the group: the group's node opens, another
///     node remains unknown, whole-datacenter actions stay refused, no VM is named by the node.
/// </summary>
[TestFixture]
public sealed class NodeMemberIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Admin = null!;
    private DatacenterDto _Dc = null!;
    private string _Inside = "";
    private string _Outside = "";
    private ObjectGroupDto _Node = null!;
    private ObjectGroupDto _Parent = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Admin = _Factory.CreateClient();
        _Dc = await ApiFactory.CreateDatacenterAsync(_Admin, DatacenterProtection.Test);
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        var record = await inventory.GetDatacenterAsync(_Dc.Id, CancellationToken.None);
        var guests = await inventory.GetGuestsAsync(record, CancellationToken.None);
        var nodes = (await inventory.GetNodesAsync(record, CancellationToken.None)).Select(n => n.Name).Order(StringComparer.Ordinal).ToList();
        // The group's node carries VMs: the node page must not name any of them.
        _Inside = nodes.First(n => guests.Any(g => g.Node == n));
        _Outside = nodes.First(n => n != _Inside);
        _Node = await SendAsync<ObjectGroupDto>(HttpMethod.Post, "/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = Unique("noeud"),
            Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Node, Id = AccessRules.NodeScopeId(_Dc.Id, _Inside), Label = _Inside }]
        });
        _Parent = await SendAsync<ObjectGroupDto>(HttpMethod.Post, "/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = Unique("parent"),
            Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Group, Id = _Node.Id, Label = _Node.Name }]
        });
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task NodePage_WhenTheKeyHasTheNodeGroup_ShouldOpenThatNodeAndHideTheOther()
    {
        using var key = await KeyAsync(_Node.Id);

        var inside = await key.GetAsync($"/api/datacenters/{_Dc.Id}/nodes/{_Inside}");
        var outside = await key.GetAsync($"/api/datacenters/{_Dc.Id}/nodes/{_Outside}");
        var outsideHardware = await key.GetAsync($"/api/datacenters/{_Dc.Id}/nodes/{_Outside}/hardware");
        // Hardware tab (PCI/USB) of its node readable, the other not.
        var insideDevices = await key.GetAsync($"/api/datacenters/{_Dc.Id}/nodes/{_Inside}/devices");
        var outsideDevices = await key.GetAsync($"/api/datacenters/{_Dc.Id}/nodes/{_Outside}/devices");
        // Foreign node = nonexistent node, same answer (without echoing the input), otherwise the member learns that it exists.
        var absent = await key.GetAsync($"/api/datacenters/{_Dc.Id}/nodes/pve-zzz");

        Assert.Multiple(async () =>
        {
            Assert.That(inside.StatusCode, Is.EqualTo(HttpStatusCode.OK), await inside.Content.ReadAsStringAsync());
            Assert.That(outside.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(outsideHardware.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(insideDevices.StatusCode, Is.EqualTo(HttpStatusCode.OK), await insideDevices.Content.ReadAsStringAsync());
            Assert.That(outsideDevices.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(absent.StatusCode, Is.EqualTo(outside.StatusCode));
            Assert.That(await BodyAsync(outside), Is.EqualTo(await BodyAsync(absent)).And.Not.Contain("pve-zzz"));
        });
    }

    [Test]
    public async Task ScriptHosts_WhenReadByANodeMember_ShouldListHerNodeOnly()
    {
        // The page of its node said "SSH key never tried", "3 out of 7", because the host list of the script only kept
        // whole datacenters. Its node is there, never the other; the install command stays reserved to the whole datacenter.
        Assert.That((await _Admin.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var contexts = _Factory.Services.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<WilcoDbContext>>();
        await using (var db = await contexts.CreateDbContextAsync())
        {
            foreach (var node in new[] { _Inside, _Outside })
                db.NodeSshHosts.Add(new NodeSshHostRow
                {
                    DatacenterId = _Dc.Id, Node = node, Address = "10.0.0.1", Fingerprint = "SHA256:t17", PinnedAt = DateTimeOffset.UtcNow,
                    ScriptVersion = NodeSshRules.ScriptVersion
                });
            await db.SaveChangesAsync();
        }

        try
        {
            using var key = await KeyAsync(_Node.Id);
            var mine = await key.GetDataAsync<NodeSshScriptHostsDto>($"/api/node-ssh-scripts?datacenterId={_Dc.Id}");
            var all = await key.GetDataAsync<NodeSshScriptHostsDto>("/api/node-ssh-scripts");
            var admin = await SendAsync<NodeSshScriptHostsDto>(HttpMethod.Get, $"/api/node-ssh-scripts?datacenterId={_Dc.Id}", null);

            Assert.Multiple(() =>
            {
                Assert.That(admin.Hosts.Select(h => h.Node), Is.SupersetOf(new[] { _Inside, _Outside }));
                Assert.That(mine.Hosts.Select(h => h.Node).ToList(), Is.EqualTo(new[] { _Inside }));
                Assert.That(all.Hosts.Select(h => h.Node).ToList(), Is.EqualTo(new[] { _Inside }));
                Assert.That(mine.InstallCommand, Is.Null);
            });
        }
        finally
        {
            await using var db = await contexts.CreateDbContextAsync();
            db.NodeSshHosts.RemoveRange(db.NodeSshHosts.Where(h => h.DatacenterId == _Dc.Id));
            await db.SaveChangesAsync();
            await _Admin.DeleteAsync("/api/node-ssh/key");
        }
    }

    [Test]
    public async Task NodeReads_WhenTheKeyHasTheNodeGroupByMcp_ShouldReadItsNodeLikeTheApiAndRefuseTheOther()
    {
        var created = await SendAsync<ApiTokenCreatedDto>(HttpMethod.Post, "/api/me/tokens",
            new ApiTokenCreateRequest { Name = Unique("mcp-lect"), Days = 7, Scope = ApiTokenScopes.WriteAll, Perimeter = [_Node.Id] });
        await using var mcp = await ConnectAsync(created.Token);
        Dictionary<string, object?> Node(string node) => new() { ["datacenter"] = _Dc.Id, ["node"] = node };

        var inside = await mcp.CallToolAsync("get_node", Node(_Inside));
        var services = await mcp.CallToolAsync("get_node_services", Node(_Inside));
        var outside = await mcp.CallToolAsync("get_node", Node(_Outside));
        var absent = await mcp.CallToolAsync("get_node", Node("pve-zzz"));

        Assert.Multiple(() =>
        {
            Assert.That(inside.IsError, Is.Not.True, "lecture de son nœud : ouverte, comme l'API");
            Assert.That(services.IsError, Is.Not.True, Text(services));
            Assert.That(outside.IsError, Is.True, "un autre nœud reste inconnu");
            Assert.That(Text(outside), Is.EqualTo(Text(absent)).And.Not.Contain("pve-zzz"), "étranger = inexistant");
        });
    }

    [Test]
    public async Task NodePage_WhenOpenedThroughTheNodeOnly_ShouldNameNoVm()
    {
        using var key = await KeyAsync(_Node.Id);

        var seen = await (await key.GetAsync($"/api/datacenters/{_Dc.Id}/nodes/{_Inside}")).Content.ReadFromJsonAsync<ApiResponse<NodeDetailDto>>(ApiFactory.Json);
        var admin = await (await _Admin.GetAsync($"/api/datacenters/{_Dc.Id}/nodes/{_Inside}")).Content.ReadFromJsonAsync<ApiResponse<NodeDetailDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(admin!.Data!.Guests, Is.Not.Empty, "garde du test : le nœud porte des VM");
            Assert.That(seen!.Data!.Guests, Is.Empty);
        });
    }

    // The output of a task of its node ("Node shell") named another node and its IP, on the API as on MCP.
    [Test]
    public async Task NodeTasks_WhenAnExitStatusNamesAnotherNode_ShouldNameNeitherItNorItsAddress()
    {
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        var record = await inventory.GetDatacenterAsync(_Dc.Id, CancellationToken.None);
        var ip = (await inventory.GetNodesAsync(record, CancellationToken.None)).First(n => n.Name == _Outside).Ip ?? "10.99.9.93";
        var raw = $"command 'termproxy --path /nodes/{_Outside} -o HostKeyAlias={_Outside} root@{ip}' failed";
        _Factory.FakePveState.AddVzdumpTask(_Inside, DateTimeOffset.UtcNow.AddMinutes(-1), TimeSpan.FromSeconds(5), raw);
        using var key = await KeyAsync(_Node.Id);
        var created = await SendAsync<ApiTokenCreatedDto>(HttpMethod.Post, "/api/me/tokens",
            new ApiTokenCreateRequest { Name = Unique("mcp-taches"), Days = 7, Scope = ApiTokenScopes.WriteAll, Perimeter = [_Node.Id] });
        await using var mcp = await ConnectAsync(created.Token);

        var seen = await key.GetStringAsync($"/api/datacenters/{_Dc.Id}/nodes/{_Inside}/tasks");
        var admin = await _Admin.GetStringAsync($"/api/datacenters/{_Dc.Id}/nodes/{_Inside}/tasks");
        var byMcp = Text(await mcp.CallToolAsync("get_node_tasks", new Dictionary<string, object?> { ["datacenter"] = _Dc.Id, ["node"] = _Inside }));

        Assert.Multiple(() =>
        {
            Assert.That(admin, Does.Contain($"HostKeyAlias={_Outside}"), "garde du test : le datacenter entier lit le texte brut");
            Assert.That(seen, Does.Contain("HostKeyAlias=").And.Not.Contain(_Outside).And.Not.Contain(ip));
            Assert.That(byMcp, Does.Contain("HostKeyAlias=").And.Not.Contain(_Outside).And.Not.Contain(ip));
        });
    }

    // Its job from another tool (RAM) and its bell named another node (raw Proxmox message).
    [Test]
    public async Task OtherToolJob_WhenItsTextsNameAnotherNode_ShouldNameItNeitherInTheJobNorInTheBell()
    {
        using var key = await KeyAsync(_Node.Id);
        var me = (await key.GetFromJsonAsync<ApiResponse<EffectiveAccessDto>>("/api/me/access", ApiFactory.Json))!.Data!;
        var id = Unique("t11-ram");
        var now = DateTimeOffset.UtcNow;
        await _Factory.Services.GetRequiredService<IJobRepository>().SaveAsync(new JobDto
        {
            Id = id, Tool = ToolIds.RamReclaim, Title = $"RAM rendue vers {_Outside}", DatacenterId = _Dc.Id, DatacenterName = _Dc.Name, RequestedBy = "moi",
            RequestedById = me.PrincipalId, StartedAt = now.AddMinutes(-2), EndedAt = now.AddMinutes(-1), State = JobState.Error,
            Steps = [new JobStepDto { Index = 0, Label = $"RAM de {_Inside}", State = JobState.Error, Message = $"Proxmox a répondu : migration aborted, {_Outside} refused" }]
        }, CancellationToken.None);

        var seen = await key.GetStringAsync($"/api/jobs/{id}");
        var admin = await _Admin.GetStringAsync($"/api/jobs/{id}");
        var bell = await key.GetStringAsync("/api/bell");

        Assert.Multiple(() =>
        {
            Assert.That(admin, Does.Contain($"{_Outside} refused"), "garde du test : le datacenter entier lit le texte brut");
            Assert.That(seen, Does.Contain("migration aborted").And.Contain(_Inside).And.Not.Contain(_Outside));
            Assert.That(bell, Does.Contain("RAM rendue vers").And.Not.Contain(_Outside));
        });
    }

    // Its job without a datacenter of its own (report read) was listed then "not found", neither pushed nor sent by mail.
    [Test]
    public async Task AllDatacentersJob_WhenHerOwnIsOpened_ShouldBeShownMaskedAndReachHer()
    {
        using var key = await KeyAsync(_Node.Id);
        var me = (await key.GetFromJsonAsync<ApiResponse<EffectiveAccessDto>>("/api/me/access", ApiFactory.Json))!.Data!;
        var job = new JobDto
        {
            Id = Unique("t12-relire"), Tool = ToolIds.ReportRead, Title = "Relecture du rapport Réseau", DatacenterId = JobRules.AllDatacentersId,
            DatacenterName = "Tous", RequestedBy = "moi", RequestedById = me.PrincipalId, StartedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
            EndedAt = DateTimeOffset.UtcNow, State = JobState.Error,
            Steps = [new JobStepDto { Index = 0, Label = $"Relire {_Inside}", State = JobState.Error, Message = $"{_Outside} injoignable" }]
        };
        await _Factory.Services.GetRequiredService<IJobRepository>().SaveAsync(job, CancellationToken.None);

        var seen = await key.GetAsync($"/api/jobs/{job.Id}");
        var owner = await _Factory.Services.GetRequiredService<IMaintenanceViews>().OwnerMaskAsync(job, CancellationToken.None);

        Assert.Multiple(async () =>
        {
            var body = await seen.Content.ReadAsStringAsync();
            Assert.That(seen.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
            Assert.That(body, Does.Contain($"Relire {_Inside}").And.Not.Contain($"{_Outside} injoignable"));
            Assert.That(owner, Is.Not.Null, "poussé et envoyé par mail");
        });
    }

    // Its "all datacenters" job is pushed to it and its manual action is sent to it by mail, masked.
    [Test]
    public async Task AllDatacentersJob_WhenItsLimitedOwnerFollowsIt_ShouldPushAndMailItMasked()
    {
        using var key = await KeyAsync(_Node.Id);
        var me = (await key.GetFromJsonAsync<ApiResponse<EffectiveAccessDto>>("/api/me/access", ApiFactory.Json))!.Data!;
        var hub = Substitute.For<Microsoft.AspNetCore.SignalR.IHubContext<Hubs.ProxmoxHub, Hubs.IProxmoxHubClient>>();
        var mine = Substitute.For<Hubs.IProxmoxHubClient>();
        hub.Clients.User(me.PrincipalId).Returns(mine);
        var pushed = new HubNotifier(hub, _Factory.Services.GetRequiredService<Hubs.HubPerimeters>(), _Factory.Services, NullLogger<HubNotifier>.Instance);
        var job = new JobDto
        {
            Id = Unique("t13-pousse"), Tool = ToolIds.ReportRead, Title = $"Relire {_Outside}", DatacenterId = JobRules.AllDatacentersId, DatacenterName = "Tous",
            RequestedBy = "moi@example.com", RequestedById = me.PrincipalId, StartedAt = DateTimeOffset.UtcNow, State = JobState.Running, Steps = []
        };
        var notifications = Substitute.For<INotificationService>();
        var arming = Substitute.For<IArmingService>();
        arming.IsArmed(Arg.Any<string>(), Arg.Any<DatacenterRecord>()).Returns(true);
        var runner = new JobRunner(Substitute.For<ITaskTracker>(), arming, Substitute.For<ITokenArmingGrants>(), Substitute.For<IAuditService>(),
            Substitute.For<IHubNotifier>(), Substitute.For<IJobRepository>(), notifications, Substitute.For<INotificationEvents>(),
            _Factory.Services.GetRequiredService<ISettingsService>(), TimeProvider.System, new HealthAfterChange(Substitute.For<IServiceProvider>()),
            NullLogger<JobRunner>.Instance, _Factory.Services);
        var all = new DatacenterRecord { Id = JobRules.AllDatacentersId, Name = "Tous", ApiUrl = "", TokenId = "", TokenSecret = "" };
        var asking = new JobStep("Relire", async (context, _) =>
        {
            await context.AskAsync(new JobManualAction($"Joindre {_Outside}") { Choices = [new JobManualChoiceDto("ok", "Continuer", "bi-check")] });
            return null;
        });
        var owner = new AppUser(me.PrincipalId, "moi@example.com", [], null, null);

        await pushed.JobUpdatedAsync(job);
        var started = await runner.StartAsync(ToolIds.ReportRead, $"Relire {_Outside}", all, owner, [asking], 1);
        for (var i = 0; i < 50 && notifications.ReceivedCalls().All(c => c.GetMethodInfo().Name != nameof(INotificationService.SendToUserAsync)); i++)
            await Task.Delay(100);
        await runner.CancelAsync(started.Id, owner);

        await mine.Received(1).JobUpdated(Arg.Is<JobDto>(j => !j.Title.Contains(_Outside)));
        await notifications.Received(1).SendToUserAsync("moi@example.com", Arg.Is<Func<NotificationText>>(f => !f().Subject.Contains(_Outside) && !f().Body.Contains(_Outside)),
            Arg.Any<NotificationLink?>(), Arg.Any<AppUser>(), Arg.Any<string?>(), Arg.Any<string?>());
    }

    // The backup storages listed all the nodes of the datacenter.
    [Test]
    public async Task BackupStorages_WhenReadByANodeMember_ShouldListOnlyHerNodes()
    {
        using var key = await KeyAsync(_Node.Id);
        var url = $"/api/datacenters/{_Dc.Id}/backup-storages";

        var seen = await key.GetFromJsonAsync<ApiResponse<List<DatacenterBackupStorageDto>>>(url, ApiFactory.Json);
        var admin = await _Admin.GetFromJsonAsync<ApiResponse<List<DatacenterBackupStorageDto>>>(url, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(admin!.Data!.SelectMany(s => s.Nodes.Concat(s.MissingOn)), Does.Contain(_Outside), "garde du test");
            Assert.That(seen!.Data!.SelectMany(s => s.Nodes.Concat(s.MissingOn)), Does.Not.Contain(_Outside).And.Contain(_Inside));
        });
    }

    // The settings of its node (API and MCP get_node_setting) named the reference node, outside its scope.
    [Test]
    public async Task NodeSettings_WhenReadByANodeMember_ShouldNotNameTheReferenceNode()
    {
        using var key = await KeyAsync(_Node.Id);
        var created = await SendAsync<ApiTokenCreatedDto>(HttpMethod.Post, "/api/me/tokens",
            new ApiTokenCreateRequest { Name = Unique("mcp-regl"), Days = 7, Scope = ApiTokenScopes.WriteAll, Perimeter = [_Node.Id] });
        await using var mcp = await ConnectAsync(created.Token);
        var url = $"/api/datacenters/{_Dc.Id}/nodes/{_Inside}/settings";

        var admin = await _Admin.GetStringAsync(url);
        var seen = await key.GetStringAsync(url);
        var byMcp = Text(await mcp.CallToolAsync("get_node_setting", new Dictionary<string, object?> { ["datacenter"] = _Dc.Id, ["node"] = _Inside }));

        Assert.Multiple(() =>
        {
            Assert.That(admin, Does.Contain(_Outside), "garde du test : le datacenter entier lit le nœud de référence");
            Assert.That(seen, Does.Not.Contain(_Outside));
            Assert.That(byMcp, Does.Not.Contain(_Outside));
        });
    }

    // The name of a deleted VM it did not see was no longer masked (mask built from the live inventory).
    [Test]
    public async Task NodeTasks_WhenTheyNameADeletedVmOutsideHerPerimeter_ShouldMaskIt()
    {
        var name = Unique("t12-supprimee");
        await _Factory.Services.GetRequiredService<IAuditRepository>().InsertAsync(new AuditRecord
        {
            Timestamp = DateTimeOffset.UtcNow.AddMinutes(-2), UserId = "user:admin", UserEmail = "admin@example.com", Action = AuditActions.Destroy,
            EntityType = AuditEntityTypes.VirtualMachine, EntityId = "98765", EntityName = name, DatacenterId = _Dc.Id, DatacenterName = _Dc.Name, Success = true
        }, CancellationToken.None);
        // A VM deleted outside wilco (no trace in the journal), whose name wilco had read, too.
        var gone = Unique("t13-hors");
        var goneId = _Factory.FakePveState.AddVmForTest("stopped", gone);
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        var record = await inventory.GetDatacenterAsync(_Dc.Id, CancellationToken.None);
        inventory.Invalidate(_Dc.Id);
        await inventory.GetGuestsAsync(record, CancellationToken.None);
        _Factory.FakePveState.RemoveVmForTest(goneId);
        inventory.Invalidate(_Dc.Id);
        await inventory.GetGuestsAsync(record, CancellationToken.None);
        _Factory.FakePveState.AddVzdumpTask(_Inside, DateTimeOffset.UtcNow.AddMinutes(-1), TimeSpan.FromSeconds(5), $"clone de {name} et de {gone} échoué");
        using var key = await KeyAsync(_Node.Id);
        var url = $"/api/datacenters/{_Dc.Id}/nodes/{_Inside}/tasks";

        var admin = await _Admin.GetStringAsync(url);
        var seen = await key.GetStringAsync(url);

        Assert.Multiple(() =>
        {
            Assert.That(admin, Does.Contain(name).And.Contain(gone), "garde du test : le datacenter entier lit les noms");
            Assert.That(seen, Does.Contain("clone de").And.Not.Contain(name).And.Not.Contain(gone));
        });
    }

    // A task of its node without a VM was listed, but its log refused ("whole datacenter required").
    [Test]
    public async Task NodeTaskLog_WhenTheTaskIsOnHerNodeWithoutVm_ShouldBeReadable()
    {
        _Factory.FakePveState.AddVzdumpTask(_Inside, DateTimeOffset.UtcNow.AddMinutes(-1), TimeSpan.FromSeconds(5), "OK", $"INFO: vers {_Outside}");
        using var key = await KeyAsync(_Node.Id);
        var tasks = (await key.GetFromJsonAsync<ApiResponse<List<TaskDto>>>($"/api/datacenters/{_Dc.Id}/nodes/{_Inside}/tasks", ApiFactory.Json))!.Data!;
        var upid = tasks.First(t => t.Upid.Contains(":vzdump:", StringComparison.Ordinal)).Upid;

        var log = await key.GetAsync($"/api/tasks/log?datacenterId={_Dc.Id}&upid={Uri.EscapeDataString(upid)}");

        var body = await log.Content.ReadAsStringAsync();
        Assert.That(log.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That(body, Does.Contain("INFO: vers").And.Not.Contain(_Outside));
    }

    // After a restart (new service, outside a request, no page open), its job from another tool is still pushed to it, masked.
    [Test]
    public async Task OwnerMask_WhenTheServiceRestartedWithoutAnyRead_ShouldStillReachHerMasked()
    {
        var user = (await SendAsync<TemporaryPasswordDto>(HttpMethod.Post, "/api/rights/users",
            new UserUpsertRequest { Login = "u" + Guid.NewGuid().ToString("N")[..10], DisplayName = Unique("zoe") })).User;
        await SendAsync<AssignmentDto>(HttpMethod.Post, "/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = user.Id, Profile = Profiles.OperateurInfra, ScopeType = ScopeType.Group, ScopeId = _Node.Id
        });
        _Factory.Services.GetRequiredService<IAccessResolver>().Invalidate();
        var job = new JobDto
        {
            Id = Unique("t11-ram"), Tool = ToolIds.RamReclaim, Title = $"RAM rendue vers {_Outside}", DatacenterId = _Dc.Id, DatacenterName = _Dc.Name,
            RequestedBy = "zoe", RequestedById = RightsService.UserPrincipalPrefix + user.Id, StartedAt = DateTimeOffset.UtcNow, State = JobState.Waiting
        };
        var restarted = new MaintenanceViews(Substitute.For<IAccessContext>(), _Factory.Services, NullLogger<MaintenanceViews>.Instance);

        var mask = await restarted.OwnerMaskAsync(job, CancellationToken.None);

        Assert.That(mask, Is.Not.Null, "poussé et envoyé par mail");
        Assert.That(MaintenanceProjection.Job(job, mask!).Title, Is.EqualTo("RAM rendue vers un autre nœud"));
    }

    [Test]
    public async Task DatacenterGestures_WhenTheKeyHasOnlyANode_ShouldStayRefused()
    {
        using var key = await KeyAsync(_Node.Id);

        var maintenance = await key.GetAsync($"/api/datacenters/{_Dc.Id}/maintenance");
        var ceph = await key.GetAsync($"/api/datacenters/{_Dc.Id}/ceph");
        var cluster = await key.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/maintenance/cluster", new ClusterUpdateRequest());
        var nodeMaintenance = await key.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/maintenance/{_Inside}", new MaintenanceRequest());
        var otherShell = await key.PostAsync($"/api/datacenters/{_Dc.Id}/nodes/{_Outside}/shell", null);
        // Shell of its own node: root on one node = root on the whole cluster, the whole datacenter is required (before the "key without
        // shell" rule), refusal traced.
        var ownShell = await key.PostAsync($"/api/datacenters/{_Dc.Id}/nodes/{_Inside}/shell", null);
        var ownShellBody = await ownShell.Content.ReadAsStringAsync();
        var denied = await _Admin.GetStringAsync($"/api/audit?action={AuditActions.AccessDenied}&pageSize=500");
        // The same key through MCP, same projection and same refusals as the API.
        var created = await SendAsync<ApiTokenCreatedDto>(HttpMethod.Post, "/api/me/tokens",
            new ApiTokenCreateRequest { Name = Unique("mcp"), Days = 7, Scope = ApiTokenScopes.WriteAll, Perimeter = [_Node.Id] });
        await using var mcp = await ConnectAsync(created.Token);
        Dictionary<string, object?> Node(string node, string? previewId = null) =>
            new() { ["datacenter"] = _Dc.Id, ["node"] = node, ["previewId"] = previewId };
        var ownPreview = await mcp.CallToolAsync("start_maintenance", Node(_Inside));
        var previewId = System.Text.RegularExpressions.Regex.Match(Text(ownPreview), "previewId : ([0-9a-f]{12})").Groups[1].Value;
        var ownStart = await mcp.CallToolAsync("start_maintenance", Node(_Inside, previewId));
        var otherNode = await mcp.CallToolAsync("start_maintenance", Node(_Outside));
        var wholeCluster = await mcp.CallToolAsync("start_maintenance_cluster", new Dictionary<string, object?> { ["datacenter"] = _Dc.Id });
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        var names = (await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(_Dc.Id, CancellationToken.None), CancellationToken.None))
            .Select(g => g.Name).Where(n => n.Length > 0).ToList();

        var maintenanceBody = await maintenance.Content.ReadAsStringAsync();
        Assert.Multiple(() =>
        {
            // Maintenance status: open to the member node, its nodes only.
            Assert.That(maintenance.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(maintenanceBody, Does.Not.Contain($"\"{_Outside}\""));
            Assert.That(ceph.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(cluster.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            // The maintenance of its node opens, but all the default operations on a Ceph cluster (noout, HA, reboot)
            // apply to the whole cluster: refused (409), nothing is sent.
            Assert.That(nodeMaintenance.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "maintenance d'un nœud : étapes de tout le cluster refusées");
            Assert.That(otherShell.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "shell : le datacenter entier exigé");
            Assert.That(ownShell.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(ownShellBody, Does.Contain("entier"), "refusé par le droit, pas par la clé");
            Assert.That(denied, Does.Contain($"/nodes/{_Inside}/shell"), "refus tracé");
            Assert.That(ownPreview.IsError, Is.Not.True, Text(ownPreview));
            Assert.That(names.Where(n => Text(ownPreview).Contains(n, StringComparison.Ordinal)), Is.Empty, "aperçu de son nœud : aucune VM nommée");
            Assert.That(ownStart.IsError, Is.True, "étapes de tout le cluster refusées, comme l'API (409)");
            Assert.That(otherNode.IsError, Is.True, "autre nœud : inconnu");
            Assert.That(wholeCluster.IsError, Is.True, "tout le cluster : refusé");
        });
    }

    [Test]
    public async Task NodePage_WhenTheNodeIsInANestedGroup_ShouldOpenIt()
    {
        using var key = await KeyAsync(_Parent.Id);

        var inside = await key.GetAsync($"/api/datacenters/{_Dc.Id}/nodes/{_Inside}");
        var outside = await key.GetAsync($"/api/datacenters/{_Dc.Id}/nodes/{_Outside}");

        Assert.Multiple(async () =>
        {
            Assert.That(inside.StatusCode, Is.EqualTo(HttpStatusCode.OK), await inside.Content.ReadAsStringAsync());
            Assert.That(outside.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        });
    }

    [Test]
    public async Task NodePage_WhenTheKeyHasAVmGroupOnly_ShouldNotOpenAnyNode()
    {
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        var guest = (await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(_Dc.Id, CancellationToken.None), CancellationToken.None))[0];
        var vm = await SendAsync<ObjectGroupDto>(HttpMethod.Post, "/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = Unique("vm"),
            Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Vm, Id = AccessRules.VmScopeId(_Dc.Id, guest.VmId), Label = guest.Name }]
        });
        using var key = await KeyAsync(vm.Id);

        var node = await key.GetAsync($"/api/datacenters/{_Dc.Id}/nodes/{guest.Node}");
        // VM outside its groups = nonexistent VM (same code, same text).
        var other = (await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(_Dc.Id, CancellationToken.None), CancellationToken.None))
            .First(g => g.VmId != guest.VmId);
        var hidden = await key.GetAsync($"/api/datacenters/{_Dc.Id}/guests/{other.VmId}");
        var absent = await key.GetAsync($"/api/datacenters/{_Dc.Id}/guests/987654");

        Assert.Multiple(async () =>
        {
            Assert.That(node.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "comme avant : une VM n'ouvre aucun nœud");
            Assert.That(hidden.StatusCode, Is.EqualTo(absent.StatusCode));
            Assert.That((await BodyAsync(hidden)).Replace(other.VmId.ToString(CultureInfo.InvariantCulture), "N", StringComparison.Ordinal),
                Is.EqualTo((await BodyAsync(absent)).Replace("987654", "N", StringComparison.Ordinal)));
        });
    }

    [Test]
    public async Task PowerOff_WhenTheKeyHasOnlyTheNodeAndCephRuns_ShouldNeedTheWholeDatacenter()
    {
        using var key = await KeyAsync(_Node.Id);

        var response = await key.PostAsync($"/api/datacenters/{_Dc.Id}/nodes/{_Inside}/hardware/power-off", null);
        var admin = await _Admin.PostAsync($"/api/datacenters/{_Dc.Id}/nodes/{_Inside}/hardware/power-off", null);

        Assert.Multiple(async () =>
        {
            // Without noout, Ceph rebalances the whole cluster: like the "Stop" step of maintenance.
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), await response.Content.ReadAsStringAsync());
            Assert.That(admin.StatusCode, Is.Not.EqualTo(HttpStatusCode.Forbidden), "datacenter entier : la règle ne joue pas");
        });
    }

    // Applying the network of its node cuts all its VMs; allowed only if they are all its own, otherwise whole datacenter + reason.
    [Test]
    public async Task NetworkApply_WhenOtherVmsRunOnHerNode_ShouldNeedTheWholeDatacenterAndSayWhy()
    {
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        var onNode = (await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(_Dc.Id, CancellationToken.None), CancellationToken.None))
            .Where(g => g.Node == _Inside && !g.IsTemplate).ToList();
        var everything = await SendAsync<ObjectGroupDto>(HttpMethod.Post, "/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = Unique("noeud-et-vm"),
            Members =
            [
                new ObjectGroupMemberDto { Type = ObjectMemberType.Node, Id = AccessRules.NodeScopeId(_Dc.Id, _Inside), Label = _Inside },
                .. onNode.Select(g => new ObjectGroupMemberDto { Type = ObjectMemberType.Vm, Id = AccessRules.VmScopeId(_Dc.Id, g.VmId), Label = g.Name })
            ]
        });
        using var nodeOnly = await KeyAsync(_Node.Id);
        using var withVms = await KeyAsync(everything.Id);
        var url = $"/api/datacenters/{_Dc.Id}/nodes/{_Inside}/network-edit";

        var refused = await nodeOnly.PostAsync(url + "/apply", null);
        var refusedBody = (await refused.Content.ReadFromJsonAsync<ApiResponse<NodeNetworkStateDto>>(ApiFactory.Json))?.Error?.Message;
        var state = await nodeOnly.GetFromJsonAsync<ApiResponse<NodeNetworkStateDto>>(url, ApiFactory.Json);
        var allowed = await withVms.PostAsync(url + "/apply", null);
        var allowedState = await withVms.GetFromJsonAsync<ApiResponse<NodeNetworkStateDto>>(url, ApiFactory.Json);

        Assert.Multiple(async () =>
        {
            Assert.That(onNode, Is.Not.Empty, "garde du test : le nœud porte des VM");
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(refusedBody, Does.Contain("d'autres VM tournent sur ce nœud"));
            Assert.That(state!.Data!.ApplyBlocked, Does.Contain("d'autres VM tournent sur ce nœud"), "raison sous « Appliquer » grisé");
            Assert.That(allowed.StatusCode, Is.Not.EqualTo(HttpStatusCode.Forbidden), await allowed.Content.ReadAsStringAsync());
            Assert.That(allowedState!.Data!.ApplyBlocked ?? "", Does.Not.Contain("d'autres VM"));
        });
    }

    private static string Unique(string name) => $"{name}-{Guid.NewGuid().ToString("N")[..6]}";

    private async Task<HttpClient> KeyAsync(string groupId)
    {
        var created = await SendAsync<ApiTokenCreatedDto>(HttpMethod.Post, "/api/me/tokens",
            new ApiTokenCreateRequest { Name = Unique("cle"), Days = 7, Scope = ApiTokenScopes.WriteAll, Perimeter = [groupId] });
        var client = _Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", created.Token);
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

    /// <summary>Body of an error without its tracking number (the only byte that changes from one call to another).</summary>
    private static async Task<string> BodyAsync(HttpResponseMessage response)
    {
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        body["error"]?.AsObject().Remove("traceId");
        return body.ToJsonString();
    }

    private static string Text(CallToolResult result) => string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object? payload)
    {
        using var request = new HttpRequestMessage(method, url) { Content = payload is null ? null : JsonContent.Create(payload) };
        var response = await _Admin.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }
}
