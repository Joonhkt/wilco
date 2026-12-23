using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Node maintenance by a member node end to end against the fake Proxmox, through a key narrowed to an object group
///     (pve-node-03 and pve-node-02, plus one VM of pve-node-03): preview and simulation without any VM name it does not see, only its own
///     nodes receive, whole-cluster steps refused, node outside its groups unknown (404), evacuation run to its other node only.
/// </summary>
[TestFixture]
// One factory per test: the evacuation moves the fake Proxmox VMs, the other tests start from its original state.
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Fabrique et clients libérés par TearDown, un jeu par test.")]
public sealed class NodeMaintenanceMemberIntegrationTests
{
    private const string Node = "pve-node-03";
    private const string Other = "pve-node-02";
    private const string Foreign = "pve-node-01";

    private ApiFactory _Factory = null!;
    private HttpClient _Admin = null!;
    private HttpClient _Key = null!;
    private DatacenterDto _Dc = null!;
    private GuestSummary _Seen = null!;
    /// <summary>Names of the VMs it does not see, distinctive enough to be searched for in an answer ("dev-sql-01").</summary>
    private List<string> _Hidden = [];

    [SetUp]
    public async Task SetUp()
    {
        _Factory = new ApiFactory();
        // Enough RAM for a single other node to take all the VMs of pve-node-03; Ceph with no flag or wait.
        await _Factory.InitializeFakePveAsync(o => o with { CephFlags = [], CephRecovery = TimeSpan.Zero, NodeMemoryGb = 512 });
        _Admin = _Factory.CreateClient();
        var saved = await _Admin.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" });
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        _Dc = await ApiFactory.CreateDatacenterAsync(_Admin, DatacenterProtection.Test);
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        var guests = await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(_Dc.Id, CancellationToken.None), CancellationToken.None);
        _Seen = guests.First(g => g is { Node: Node, IsTemplate: false, IsRunning: true });
        _Hidden = [.. guests.Where(g => g.VmId != _Seen.VmId).Select(g => g.Name).Where(n => n.Length > 3 && n[^3] == '-' && char.IsAsciiDigit(n[^2]) && char.IsAsciiDigit(n[^1]))];
        Assert.That(guests.Count(g => g is { Node: Node, IsTemplate: false }), Is.GreaterThan(1), "garde du test : pve-node-03 porte d'autres VM");
        var group = await SendAsync<ObjectGroupDto>(HttpMethod.Post, "/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = "noeuds-" + Guid.NewGuid().ToString("N")[..6],
            Members =
            [
                new ObjectGroupMemberDto { Type = ObjectMemberType.Node, Id = AccessRules.NodeScopeId(_Dc.Id, Node), Label = Node },
                new ObjectGroupMemberDto { Type = ObjectMemberType.Node, Id = AccessRules.NodeScopeId(_Dc.Id, Other), Label = Other },
                new ObjectGroupMemberDto { Type = ObjectMemberType.Vm, Id = AccessRules.VmScopeId(_Dc.Id, _Seen.VmId), Label = _Seen.Name }
            ]
        });
        var created = await SendAsync<ApiTokenCreatedDto>(HttpMethod.Post, "/api/me/tokens",
            new ApiTokenCreateRequest { Name = "cle-" + Guid.NewGuid().ToString("N")[..6], Days = 7, Scope = ApiTokenScopes.WriteAll, Perimeter = [group.Id] });
        _Key = _Factory.CreateClient();
        _Key.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", created.Token);
    }

    [TearDown]
    public async Task TearDown()
    {
        _Key.Dispose();
        _Admin.Dispose();
        await _Factory.DisposeAsync();
    }

    private static MaintenanceRequest Evacuate => new() { Operations = MaintenanceOperations.Evacuate, NonMigratable = MaintenanceNonMigratable.Shutdown };

    [Test]
    public async Task Preview_WhenNodeMember_ShouldCountHiddenVmsNameNoneAndSendThemOnlyToHerNodes()
    {
        var response = await _Key.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/maintenance/{Node}/preview", Evacuate, ApiFactory.Json);
        var json = await response.Content.ReadAsStringAsync();
        var admin = await (await _Admin.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/maintenance/{Node}/preview", Evacuate, ApiFactory.Json)).Content.ReadAsStringAsync();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), json);
        var preview = (await response.Content.ReadFromJsonAsync<ApiResponse<MaintenancePreviewDto>>(ApiFactory.Json))!.Data!;
        Assert.Multiple(() =>
        {
            foreach (var name in _Hidden)
                Assert.That(json, Does.Not.Contain(name), $"VM qu'elle ne voit pas : {name}");
            Assert.That(_Hidden.Any(admin.Contains), Is.True, "garde du test : la vue du datacenter entier les nomme");
            Assert.That(preview.Guests.Select(g => g.VmId), Is.EqualTo(new[] { _Seen.VmId }));
            Assert.That(preview.HiddenGuests, Is.GreaterThan(0), "les autres comptées");
            Assert.That(preview.Guests.Where(g => g.Target is not null).Select(g => g.Target), Is.All.EqualTo(Other));
            Assert.That(preview.Targets.Select(t => t.Node), Has.None.EqualTo(Foreign), "nœud hors de ses groupes jamais montré");
            Assert.That(preview.Checks.Any(c => c is { Code: NodeMaintenanceRules.CheckCode, Status: MaintenanceCheckStatus.Info }), Is.True, "« Vos nœuds » dit où vont les VM");
            Assert.That(preview.Blocked, Is.Null, preview.Blocked);
        });
    }

    [Test]
    public async Task Simulate_WhenNodeMember_ShouldNameNoHiddenVm()
    {
        var response = await _Key.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/maintenance/{Node}/simulate", Evacuate, ApiFactory.Json);
        var json = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), json);
            foreach (var name in _Hidden)
                Assert.That(json, Does.Not.Contain(name), $"VM qu'elle ne voit pas : {name}");
        });
    }

    [Test]
    public async Task Start_WhenAStepIsClusterWide_ShouldRefuseNamingTheStep()
    {
        // All the operations offered by default, on a Ceph cluster: noout, HA maintenance and reboot apply to the whole cluster.
        var preview = await _Key.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/maintenance/{Node}/preview", new MaintenanceRequest(), ApiFactory.Json);
        var body = (await preview.Content.ReadFromJsonAsync<ApiResponse<MaintenancePreviewDto>>(ApiFactory.Json))!.Data!;
        var start = await _Key.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/maintenance/{Node}", new MaintenanceRequest(), ApiFactory.Json);
        var refusal = await start.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(body.Checks.Count(c => c is { Code: NodeMaintenanceRules.CheckCode, Status: MaintenanceCheckStatus.Blocking }), Is.GreaterThanOrEqualTo(2));
            Assert.That(body.Blocked, Is.Not.Null);
            Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), refusal);
            foreach (var name in _Hidden)
                Assert.That(refusal, Does.Not.Contain(name));
        });
    }

    [Test]
    public async Task Start_WhenTheLocalDiskStorageIsOutsideHerGroups_ShouldAnswerForbiddenAuditedAndAdminShouldPass()
    {
        // Destination storage of the local disks on its other node, outside its groups (they only have nodes and one VM).
        var request = Evacuate with { ArrivalStorages = new Dictionary<string, string> { [Other] = "local-arrivee-cle" } };
        var schedule = new MaintenanceScheduleRequest { Maintenance = request, RunAt = DateTimeOffset.UtcNow.AddHours(2) };
        var start = await _Key.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/maintenance/{Node}", request, ApiFactory.Json);
        var refusal = await start.Content.ReadAsStringAsync();
        var scheduled = await _Key.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/maintenance/{Node}/schedule", schedule, ApiFactory.Json);
        var admin = await _Admin.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/maintenance/{Node}/schedule", schedule, ApiFactory.Json);
        var audit = await _Admin.GetStringAsync($"/api/audit?action={AuditActions.AccessDenied}");

        Assert.Multiple(() =>
        {
            Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), refusal);
            Assert.That(refusal, Does.Contain("local-arrivee-cle"));
            Assert.That(scheduled.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(audit, Does.Contain("local-arrivee-cle"), "refus tracé");
            Assert.That(admin.StatusCode, Is.Not.EqualTo(HttpStatusCode.Forbidden), "le datacenter entier n'est jamais restreint");
        });
    }

    [Test]
    public async Task Maintenance_WhenTheNodeIsOutsideHerGroups_ShouldBeUnknown()
    {
        var preview = await _Key.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/maintenance/{Foreign}/preview", Evacuate, ApiFactory.Json);
        var start = await _Key.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/maintenance/{Foreign}", Evacuate, ApiFactory.Json);
        var schedule = await _Key.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/maintenance/{Foreign}/schedule",
            new MaintenanceScheduleRequest { Maintenance = Evacuate, RunAt = DateTimeOffset.UtcNow.AddHours(2) }, ApiFactory.Json);
        var cluster = await _Key.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/maintenance/cluster", new ClusterUpdateRequest(), ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(preview.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(schedule.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(cluster.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "tout le cluster : datacenter entier, comme avant");
        });
    }

    [Test]
    public async Task Schedule_WhenItReplacesARowOfANodeOutsideHerGroups_ShouldAnswerNotFoundAndLeaveIt()
    {
        var foreign = await _Admin.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/maintenance/{Foreign}/schedule",
            new MaintenanceScheduleRequest { Maintenance = Evacuate, RunAt = DateTimeOffset.UtcNow.AddHours(8) }, ApiFactory.Json);
        var row = (await foreign.Content.ReadFromJsonAsync<ApiResponse<ScheduledMaintenanceDto>>(ApiFactory.Json))!.Data!;
        var replace = await _Key.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/maintenance/{Node}/schedule",
            new MaintenanceScheduleRequest { Maintenance = Evacuate, RunAt = DateTimeOffset.UtcNow.AddHours(9), Replaces = row.Id }, ApiFactory.Json);
        var body = await replace.Content.ReadAsStringAsync();
        var left = await _Admin.GetDataAsync<IReadOnlyList<ScheduledMaintenanceDto>>("/api/maintenance/scheduled");

        Assert.Multiple(() =>
        {
            Assert.That(foreign.IsSuccessStatusCode, Is.True, "l'admin programme le nœud hors de ses groupes");
            Assert.That(replace.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), body);
            Assert.That(left.Select(s => s.Node), Is.EqualTo(new[] { Foreign }), "ligne du nœud hors droit intacte, rien de programmé à sa place");
        });
    }

    [Test]
    public async Task Cancel_WhenTheRowIsOfANodeOutsideHerGroups_ShouldAnswerNotFoundLikeAnUnknownIdAndLeaveIt()
    {
        var foreign = await _Admin.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/maintenance/{Foreign}/schedule",
            new MaintenanceScheduleRequest { Maintenance = Evacuate, RunAt = DateTimeOffset.UtcNow.AddHours(8) }, ApiFactory.Json);
        var row = (await foreign.Content.ReadFromJsonAsync<ApiResponse<ScheduledMaintenanceDto>>(ApiFactory.Json))!.Data!;
        var others = await _Key.DeleteAsync($"/api/maintenance/scheduled/{row.Id}");
        var unknown = await _Key.DeleteAsync($"/api/maintenance/scheduled/{row.Id + 1000}");
        var othersBody = System.Text.RegularExpressions.Regex.Replace(await others.Content.ReadAsStringAsync(), "00-[0-9a-f]{32}-[0-9a-f]{16}-00", "");
        var unknownBody = System.Text.RegularExpressions.Regex.Replace(await unknown.Content.ReadAsStringAsync(), "00-[0-9a-f]{32}-[0-9a-f]{16}-00", "");
        var left = await _Admin.GetDataAsync<IReadOnlyList<ScheduledMaintenanceDto>>("/api/maintenance/scheduled");

        Assert.Multiple(() =>
        {
            Assert.That(others.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "ligne d'un nœud hors de ses groupes");
            Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "n° inconnu");
            Assert.That(othersBody, Is.EqualTo(unknownBody), "même réponse (hors identifiant de trace) : aucun moyen de les distinguer");
            Assert.That(left.Select(s => s.Id), Is.EqualTo(new[] { row.Id }), "ligne intacte");
        });
    }

    [Test]
    public void StuckReason_WhenProxmoxGivesNoneForAPersonLimitedToNodes_ShouldBlameHerGroupsNotProxmox()
    {
        var stuck = typeof(MaintenanceService).GetMethod("StuckReason", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        string Reason(bool limited, string? raw) =>
            (string)stuck.Invoke(null, [new ToolItemDto { VmId = 1, Name = "vm", Reason = raw }, new MaintenanceRequest(), limited])!;

        Assert.Multiple(() =>
        {
            Assert.That(Reason(true, null), Does.Contain("vos groupes").And.Not.Contain("Proxmox").And.Not.Contain("Choisissez"));
            Assert.That(Reason(false, null), Does.Contain("Proxmox"), "compte du datacenter entier : inchangé");
            Assert.That(Reason(true, "Verrou sur 101"), Is.EqualTo("Verrou sur 101"), "la raison brute de Proxmox gardée quand elle existe");
        });
    }

    [Test]
    public void GetMaintenanceStatus_WhenMirroredToMcp_ShouldNotNeedTheWholeDatacenter()
    {
        // The service already filters by node and VM: the MCP mirror does not require the whole datacenter of a member node.
        var tools = typeof(MaintenanceService).Assembly.GetType("Wilco.Api.Mcp.Tools.LectNoeuds1McpTools")!;
        var mirror = tools.GetMethod("GetMaintenanceStatusAsync")!.GetCustomAttributes(false).Single(a => a.GetType().Name == "McpMirrorAttribute");

        Assert.That(mirror.GetType().GetProperty("WholeDatacenter")!.GetValue(mirror), Is.EqualTo(false));
    }

    [Test]
    public async Task Start_WhenNodeMemberEvacuatesHerNode_ShouldMoveVmsOnlyToHerNodesAndNameNoHiddenVm()
    {
        var before = await GuestsAsync();
        var leaving = before.Where(g => g is { Node: Node, IsTemplate: false, IsRunning: true }).Select(g => g.VmId).ToList();
        var start = await _Key.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/maintenance/{Node}", Evacuate, ApiFactory.Json);
        var started = await start.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        Assert.That(started!.Success, Is.True, started.Error?.Message);

        var done = await DriveAsync(started.Data!.Id);
        var seenJob = await (await _Key.GetAsync($"/api/jobs/{done.Id}")).Content.ReadAsStringAsync();
        var seenList = await (await _Key.GetAsync("/api/jobs")).Content.ReadAsStringAsync();
        var seenJournal = await (await _Key.GetAsync($"/api/jobs/{done.Id}/journal")).Content.ReadAsStringAsync();
        var adminJob = await (await _Admin.GetAsync($"/api/jobs/{done.Id}")).Content.ReadAsStringAsync();
        var after = await GuestsAsync();

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.Not.EqualTo(JobState.Error), string.Join(" | ", done.Steps.Where(s => s.State == JobState.Error).Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(after.Where(g => leaving.Contains(g.VmId)).Select(g => g.Node), Is.All.EqualTo(Other), "vers son autre nœud seulement");
            foreach (var name in _Hidden)
            {
                Assert.That(seenJob, Does.Not.Contain(name), $"job : {name}");
                Assert.That(seenList, Does.Not.Contain(name), $"liste des jobs : {name}");
                Assert.That(seenJournal, Does.Not.Contain(name), $"journal : {name}");
            }

            Assert.That(_Hidden.Any(adminJob.Contains), Is.True, "garde du test : le job vu du datacenter entier les nomme");
            Assert.That(seenJob, Does.Contain(_Seen.Name), "sa VM reste nommée");
        });
    }

    private async Task<JobDto> DriveAsync(string id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(150);
        while (DateTime.UtcNow < deadline)
        {
            var job = (await (await _Admin.GetAsync($"/api/jobs/{id}")).Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!;
            if (job.IsFinished)
                return job;
            Assert.That(job.Steps.Any(s => s is { State: JobState.Waiting, Manual: not null }) || job.Phases.Any(p => p.AwaitingDecision), Is.False,
                $"question inattendue : {string.Join(" | ", job.Steps.Where(s => s.Manual is not null).Select(s => s.Manual!.Instruction))}");
            await Task.Delay(300);
        }

        Assert.Fail($"Le job {id} n'est pas terminé à temps");
        throw new InvalidOperationException("inaccessible");
    }

    private async Task<IReadOnlyList<GuestSummary>> GuestsAsync()
    {
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        var record = await inventory.GetDatacenterAsync(_Dc.Id, CancellationToken.None);
        inventory.Invalidate(_Dc.Id);
        return await inventory.GetGuestsAsync(record, CancellationToken.None);
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object? payload)
    {
        using var request = new HttpRequestMessage(method, url) { Content = payload is null ? null : JsonContent.Create(payload) };
        var response = await _Admin.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }
}
