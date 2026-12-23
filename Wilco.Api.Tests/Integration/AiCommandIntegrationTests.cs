using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Command proposed by the AI against the fake Proxmox: "Run" ceph -s on a VM's node (run-readonly script, audited
///     2390, output kept with the conversation and reused by "It doesn't work"); a write (rm -rf /) refused and audited without sending
///     anything to the node; a read in a container (pct exec); ready terminal of a container (console noted with the conversation).
/// </summary>
[TestFixture]
public sealed class AiCommandIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Run_WhenCephStatusIsAskedForTheNodeOfAVm_ShouldRunItThroughTheScriptAuditItAndKeepItsOutput()
    {
        var dc = await SetUpAsync();
        var vm = await RunningGuestAsync(dc.Id, GuestType.Qemu);
        var id = await ConversationAsync(dc.Id, vm.VmId);

        var run = await PostAsync<AiCommandRunDto>($"/api/datacenters/{dc.Id}/guests/{vm.VmId}/ai-command", new AiCommandRequest { ConversationId = id, Command = "ceph -s" });
        var page = await GetAsync<AiConversationDto>($"/api/ai/conversations/{id}");
        var retry = await PostAsync<AiExplanationDto>($"/api/ai/conversations/{id}/retry", new { });
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.AiCommand}&pageSize=50");

        Assert.Multiple(() =>
        {
            Assert.That(run.Where, Is.EqualTo(AiCommandWhere.Host));
            Assert.That(run.Target, Is.EqualTo(vm.Node));
            Assert.That(run.Output, Does.Contain("HEALTH_WARN").And.Not.Contain("wilco-exit"));
            Assert.That(run.ExitCode, Is.Zero);
            Assert.That(_Factory.FakePveState.ReadOnlyRuns, Is.EqualTo(new[] { (vm.Node, "host,ceph,-s") }), "sur le nœud de la VM, par le script");
            Assert.That(page.Latest.Run?.Output, Does.Contain("HEALTH_WARN"), "gardée avec la conversation");
            Assert.That(retry.Retries, Is.EqualTo(1));
            var entry = audit.Items.Single();
            Assert.That(entry.Success, Is.True);
            Assert.That(entry.Details, Does.Contain("ceph -s").And.Contain($"n°{id}"));
            Assert.That(entry.OperationNumber, Does.StartWith("2390"), "docs/numeros.md : commande de lecture sur l'hôte");
        });
    }

    [Test]
    public async Task Run_WhenTheCommandWritesOrChainsAnother_ShouldRefuseAuditAndSendNothing()
    {
        var dc = await SetUpAsync();
        var vm = await RunningGuestAsync(dc.Id, GuestType.Qemu);
        var id = await ConversationAsync(dc.Id, vm.VmId);

        var statuses = new List<HttpStatusCode>();
        foreach (var command in new[] { "rm -rf /", "ceph -s; reboot", "qm stop " + vm.VmId, "cat /etc/shadow", "ceph -s\r" })
            statuses.Add((await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/{vm.VmId}/ai-command",
                new AiCommandRequest { ConversationId = id, Command = command }, ApiFactory.Json)).StatusCode);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.AiCommand}&pageSize=50");

        Assert.Multiple(() =>
        {
            Assert.That(statuses, Has.All.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(_Factory.FakePveState.ReadOnlyRuns, Is.Empty, "rien n'est parti vers le nœud");
            Assert.That(audit.Items, Has.Count.EqualTo(5).And.All.Matches<AuditEntryDto>(e => e is { Success: false }), "chaque refus est audité");
            Assert.That(audit.Items.Select(e => e.Details), Has.Some.Contain("rm -rf /"));
        });
    }

    [Test]
    public async Task Run_WhenTheConversationIsNotAboutThisVmOrNotHers_ShouldRefuse()
    {
        var dc = await SetUpAsync();
        var vm = await RunningGuestAsync(dc.Id, GuestType.Qemu);
        var other = await ConversationAsync(dc.Id, vm.VmId + 1);
        var foreign = await ConversationAsync(dc.Id, vm.VmId, owner: "someone-else");
        var elsewhere = await ConversationAsync("autre-datacenter", vm.VmId);

        var wrongVm = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/{vm.VmId}/ai-command", new AiCommandRequest { ConversationId = other, Command = "uptime" }, ApiFactory.Json);
        var notHers = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/{vm.VmId}/ai-command", new AiCommandRequest { ConversationId = foreign, Command = "uptime" }, ApiFactory.Json);
                var sameNumber = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/{vm.VmId}/ai-command", new AiCommandRequest { ConversationId = elsewhere, Command = "uptime" }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(wrongVm.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(notHers.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(sameNumber.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "même n° de VM, autre datacenter");
            Assert.That(_Factory.FakePveState.ReadOnlyRuns, Is.Empty);
        });
    }

    [Test]
    public async Task Run_WhenTheReadIsForAContainer_ShouldRunItInsideByPctExec()
    {
        var dc = await SetUpAsync();
        var ct = await RunningGuestAsync(dc.Id, GuestType.Lxc);
        var id = await ConversationAsync(dc.Id, ct.VmId);

        var run = await PostAsync<AiCommandRunDto>($"/api/datacenters/{dc.Id}/guests/{ct.VmId}/ai-command", new AiCommandRequest { ConversationId = id, Command = "df -h" });
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.AiCommand}&pageSize=50");

        Assert.Multiple(() =>
        {
            Assert.That(run.Where, Is.EqualTo(AiCommandWhere.Guest));
            Assert.That(run.Output, Does.Contain("/dev/sda1"));
            Assert.That(_Factory.FakePveState.ReadOnlyRuns, Is.EqualTo(new[] { (ct.Node, $"ct{ct.VmId},df,-h") }));
            Assert.That(audit.Items.Single().EntityId, Is.EqualTo(ct.VmId.ToString(CultureInfo.InvariantCulture)), "tracée sur le conteneur");
            Assert.That(audit.Items.Single().OperationNumber, Does.StartWith("1290"));
        });
    }

    [Test]
    public async Task Terminal_WhenReadyForAContainer_ShouldOpenItsTerminalAndNoteTheConversation()
    {
        var dc = await SetUpAsync();
        var ct = await RunningGuestAsync(dc.Id, GuestType.Lxc);
        var id = await ConversationAsync(dc.Id, ct.VmId);
        var foreign = await ConversationAsync(dc.Id, ct.VmId, owner: "someone-else");

        var ticket = await PostAsync<ConsoleTicketDto>($"/api/datacenters/{dc.Id}/guests/{ct.VmId}/console?mode=Terminal&aiConversation={id}", new { });
        var refused = await _Client.PostAsync($"/api/datacenters/{dc.Id}/guests/{ct.VmId}/console?mode=Terminal&aiConversation={foreign}", null);
        var shell = await PostAsync<NodeShellSessionDto>($"/api/datacenters/{dc.Id}/nodes/{ct.Node}/shell?aiConversation={id}", new { });
        var console = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.Console}&pageSize=50");
        var shells = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.NodeShell}&pageSize=50");

        Assert.Multiple(() =>
        {
            Assert.That(ticket.Mode, Is.EqualTo(ConsoleMode.Terminal));
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "la conversation d'une autre personne");
            Assert.That(shell.SessionId, Is.Not.Empty);
            Assert.That(console.Items.Single(e => e.Success).Details, Does.Contain("mode=terminal").And.Contain($"n°{id}"));
            Assert.That(shells.Items.Single().Details, Does.Contain($"n°{id}"));
            Assert.That(_Factory.FakePveState.ReadOnlyRuns, Is.Empty, "terminal prêt : rien n'est lancé");
        });
    }

    // ------------------------------------------------------------------ outils

    private async Task<DatacenterDto> SetUpAsync()
    {
        _Factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true", ["Ui:Edition"] = "Démo" });
        await _Factory.InitializeFakePveAsync(seed: 1);
        _Client = _Factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            Assert.That((await PostAsync<NodeSshTestDto>($"/api/node-ssh/test/{dc.Id}/{node}", new { })).Success, Is.True, node);
        return dc;
    }

    /// <summary>Conversation targeting this VM: "Explain" (simulated demo answers), or kept for another person.</summary>
    private async Task<long> ConversationAsync(string dcId, int vmId, string? owner = null)
    {
        if (owner is null)
            return (await PostAsync<AiExplanationDto>("/api/ai/explain", new AiExplainRequest
            {
                Text = "HEALTH_WARN slow ops", Check = "ceph", Kind = "Ceph", Subject = "Ceph lent", Target = new AiTargetRef(dcId, "Paris", vmId, "x", null)
            })).ConversationId!.Value;
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var row = new AiConversationRow
        {
            OwnerId = owner, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow, Subject = "Ceph lent", Sent = "Vérification : ceph",
            Actions = "", Rounds = "[{\"text\":\"Ceph est lent.\",\"solutions\":[{\"kind\":\"Command\",\"title\":\"État\",\"command\":\"ceph -s\"}]}]",
            TargetDatacenterId = dcId, TargetVmId = vmId, TargetName = "x", DatacenterName = "Paris"
        };
        db.AiConversations.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }

    private async Task<GuestSummary> RunningGuestAsync(string dcId, GuestType type) =>
        (await GetAsync<DashboardDto>($"/api/dashboard?datacenterId={dcId}")).Guests.First(g => g is { IsRunning: true, IsTemplate: false } && g.Type == type);

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private Task<T> PostAsync<T>(string url, object body) => _Client.PostDataAsync<T>(url, body);
}
