using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Mvc.Testing;
using Wilco.Api.Tests.Support;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Cluster operations against the fake Proxmox: datacenter firewall (refusal to cut wilco's access, access rules,
///     rules, lists, aliases), certificates of all nodes (ACME and SSH key) and SSH script then banner on all nodes, as jobs.
/// </summary>
[TestFixture]
public sealed class ClusterSecurityOpsIntegrationTests
{
    private const string wilco = "172.21.3.2";

    /// <summary>
    ///     Accelerated API clock: each firewall change waits at least 12 s (Proxmox applies it every 10 s) before
    ///     checking wilco's access; played in a few tenths of a second (the fake Proxmox applies immediately).
    /// </summary>
    private readonly ScalableTimeProvider _Clock = new();
    private ApiFactory _Factory = null!;
    /// <summary>Server served with <see cref="_Clock" />: client and services use it.</summary>
    private WebApplicationFactory<Program> _Api = null!;
    private HttpClient _Client = null!;

    // One API for the whole class (simulated node shell), reset before each test: database, fake Proxmox, settings.
    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync();
        _Api = _Factory.WithClock(_Clock);
        _Client = _Api.CreateClient();
    }

    [SetUp]
    public Task SetUp()
    {
        _Clock.Reset();
        _Clock.Speed = 50;
        return _Factory.ResetSharedAsync(_Api);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Api.DisposeAsync();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Firewall_WhenEnablingWithoutAccessRules_ShouldRefuseThenAcceptOnceTheyAreAdded()
    {
        var dc = await SetUpAsync();
        var start = await GetAsync<ClusterFirewallDto>($"/api/datacenters/{dc.Id}/firewall");

        var off = await SendAsync(HttpMethod.Put, dc.Id, "options", new FirewallOptionsRequest { Enabled = false });
        var refused = await SendAsync(HttpMethod.Put, dc.Id, "options", new FirewallOptionsRequest { Enabled = true });
        // Ceph cluster, DROP input: without the Ceph rule, turning it back on would cut Ceph between the nodes (refused since R2 qualification).
        var ceph = await SendAsync(HttpMethod.Post, dc.Id, "ceph-rule", null);
        var added = await SendAsync(HttpMethod.Post, dc.Id, "access-rules", null);
        var on = await SendAsync(HttpMethod.Put, dc.Id, "options", new FirewallOptionsRequest { Enabled = true });
        var final = await GetAsync<ClusterFirewallDto>($"/api/datacenters/{dc.Id}/firewall");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.Firewall}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(start is { Enabled: true, PolicyIn: "DROP", Access: { WilcoAddress: wilco, Gui: false, Ssh: true } }, Is.True, "8006 ouvert au seul réseau d'admin");
            Assert.That(start.IpSets.Select(s => s.Name), Does.Contain("admins"));
            Assert.That(start.Groups.Select(g => g.Name), Is.EqualTo(new[] { "web" }));
            Assert.That(off.StatusCode, Is.EqualTo(HttpStatusCode.OK), "éteindre ne coupe rien");
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "l'interface serait coupée");
            Assert.That(ceph.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(added.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(on.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(final is { Enabled: true, Access: { Gui: true, Ssh: true } }, Is.True);
            Assert.That(final.Rules[0] is { Action: "ACCEPT", Source: wilco, Proto: "tcp", Dport: "8006" }, Is.True, "règle d'accès en tête");
            // Actions of the datacenter firewall (the automatic rollback timers, per node, are audited separately under the same code).
            Assert.That(audit.Items.Where(e => e.EntityType == AuditEntityTypes.Datacenter).Select(e => e.Success), Is.EquivalentTo(new[] { true, false, true, true, true }), "refus audité");
        });
    }

    [Test]
    public async Task Firewall_WhenEditingRulesListsAndAliases_ShouldWriteThemInProxmoxOrder()
    {
        var dc = await SetUpAsync();
        var count = (await GetAsync<ClusterFirewallDto>($"/api/datacenters/{dc.Id}/firewall")).Rules.Count;

        var added = await OkAsync(HttpMethod.Post, dc.Id, "rules", new FirewallRuleRequest { Type = "in", Action = "DROP", Proto = "tcp", Dport = "3389", Comment = "rdp" });
        var moved = await OkAsync(HttpMethod.Put, dc.Id, "rules/0",
            new FirewallRuleRequest { Type = "in", Action = "REJECT", Proto = "tcp", Dport = "3389", Comment = "rdp", MoveTo = count, Digest = added.Digest });
        var removed = await OkAsync(HttpMethod.Delete, dc.Id, $"rules/{count}?digest={moved.Digest}", null);
        await OkAsync(HttpMethod.Post, dc.Id, "ipsets", new FirewallIpSetRequest { Name = "lyon", Comment = "Lyon" });
        var entry = await OkAsync(HttpMethod.Post, dc.Id, "ipsets/lyon/entries", new FirewallIpSetEntryRequest { Cidr = "172.22.0.0/24" });
        var entryRemoved = await OkAsync(HttpMethod.Delete, dc.Id, $"ipsets/lyon/entries?cidr={Uri.EscapeDataString("172.22.0.0/24")}", null);
        await OkAsync(HttpMethod.Post, dc.Id, "ipsets/lyon/entries", new FirewallIpSetEntryRequest { Cidr = "172.22.0.9" });
        var setRemoved = await OkAsync(HttpMethod.Delete, dc.Id, "ipsets/lyon", null);
        await OkAsync(HttpMethod.Post, dc.Id, "aliases", new FirewallAliasRequest { Name = "nas", Cidr = "10.0.100.50" });
        var alias = await OkAsync(HttpMethod.Put, dc.Id, "aliases/nas", new FirewallAliasRequest { Cidr = "10.0.100.51", Comment = "NAS" });
        var aliasRemoved = await OkAsync(HttpMethod.Delete, dc.Id, "aliases/nas", null);

        Assert.Multiple(() =>
        {
            Assert.That(moved.Rules[^1] is { Action: "REJECT", Dport: "3389", Comment: "rdp" }, Is.True, "modifiée puis descendue en dernier");
            Assert.That(moved.Rules, Has.Count.EqualTo(count + 1));
            Assert.That(removed.Rules, Has.Count.EqualTo(count));
            Assert.That(entry.IpSets.Single(s => s.Name == "lyon").Entries.Select(e => e.Cidr), Is.EqualTo(new[] { "172.22.0.0/24" }));
            Assert.That(entryRemoved.IpSets.Single(s => s.Name == "lyon").Entries, Is.Empty, "adresse avec « / » retirée");
            Assert.That(setRemoved.IpSets.Select(s => s.Name), Does.Not.Contain("lyon"), "liste non vide : entrées retirées d'abord");
            Assert.That(alias.Aliases.Single(a => a.Name == "nas") is { Cidr: "10.0.100.51", Comment: "NAS" }, Is.True);
            Assert.That(aliasRemoved.Aliases.Select(a => a.Name), Does.Not.Contain("nas"));
        });
    }

    [Test]
    public async Task Firewall_WhenTheListChangedSinceItWasRead_ShouldRefuseAndKeepTheRule()
    {
        var dc = await SetUpAsync();
        var read = await GetAsync<ClusterFirewallDto>($"/api/datacenters/{dc.Id}/firewall");
        await OkAsync(HttpMethod.Post, dc.Id, "aliases", new FirewallAliasRequest { Name = "nas", Cidr = "10.0.100.50" });

        var stale = await SendAsync(HttpMethod.Put, dc.Id, "rules/1",
            new FirewallRuleRequest { Type = "in", Action = "DROP", Proto = "tcp", Dport = "8006", Source = "172.22.0.0/24", Digest = read.Digest });
        var staleDelete = await SendAsync(HttpMethod.Delete, dc.Id, $"rules/1?digest={read.Digest}", null);
        var after = await GetAsync<ClusterFirewallDto>($"/api/datacenters/{dc.Id}/firewall");
        var message = (await stale.Content.ReadFromJsonAsync<ApiResponse<ClusterFirewallDto>>(ApiFactory.Json))!.Error?.Message;
        var fresh = await OkAsync(HttpMethod.Delete, dc.Id, $"rules/1?digest={after.Digest}", null);

        Assert.Multiple(() =>
        {
            Assert.That(read.Digest, Is.Not.Null.And.Not.EqualTo(after.Digest), "version lue avec la liste");
            Assert.That(stale.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(message, Does.Contain("a changé"));
            Assert.That(staleDelete.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(after.Rules[1] is { Action: "ACCEPT", Comment: "admin-lyon" }, Is.True, "règle intacte");
            Assert.That(fresh.Rules, Has.Count.EqualTo(after.Rules.Count - 1), "version à jour : supprimée");
        });
    }

    [Test]
    public async Task Firewall_WhenARuleIsModifiedThenDeleted_ShouldAuditItsContentBeforeAndAfter()
    {
        var dc = await SetUpAsync();
        var read = await GetAsync<ClusterFirewallDto>($"/api/datacenters/{dc.Id}/firewall");

        var edited = await OkAsync(HttpMethod.Put, dc.Id, "rules/1",
            new FirewallRuleRequest { Type = "in", Action = "REJECT", Proto = "tcp", Dport = "8006", Source = "172.22.0.0/24", Comment = "admin-lyon", Digest = read.Digest });
        await OkAsync(HttpMethod.Delete, dc.Id, $"rules/1?digest={edited.Digest}", null);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.Firewall}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(audit.Items.Select(e => e.Details), Has.Some.Contains(
                "IN ACCEPT 172.22.0.0/24 → tcp/8006 « admin-lyon » ⇒ IN REJECT 172.22.0.0/24 → tcp/8006 « admin-lyon »"));
            Assert.That(audit.Items.Select(e => e.Details), Has.Some.Contains("règle 1 supprimée : IN REJECT 172.22.0.0/24 → tcp/8006 « admin-lyon »"));
        });
    }

    [Test]
    public async Task Firewall_WhenCephRunsWithoutItsRule_ShouldWarnAndAddItFromTheClusterNetwork()
    {
        var dc = await SetUpAsync();
        var start = await GetAsync<ClusterFirewallDto>($"/api/datacenters/{dc.Id}/firewall");

        var node = await GetAsync<ClusterFirewallDto>($"/api/datacenters/{dc.Id}/firewall/nodes/pve-node-01");
        var added = await OkAsync(HttpMethod.Post, dc.Id, "ceph-rule", null);
        var again = await SendAsync(HttpMethod.Post, dc.Id, "ceph-rule", null);

        Assert.Multiple(() =>
        {
            Assert.That(start is { LocalNetwork: "10.0.100.0/24", CephRuleMissing: true }, Is.True, "Ceph bloqué par l'entrée DROP");
            Assert.That(start.Groups.Single().Rules.Single() is { Proto: "tcp", Dport: "80,443" }, Is.True, "contenu du groupe lisible");
            Assert.That(added.Rules[0] is { Action: "ACCEPT", Macro: "Ceph", Source: "10.0.100.0/24", Type: "in" }, Is.True, "règle Ceph en tête");
            Assert.That(node.CephRuleMissing, Is.True, "la page d'un nœud dit la même chose que celle du datacenter");
            Assert.That(added.CephRuleMissing, Is.False);
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "déjà là");
        });
    }

    [Test]
    public async Task Firewall_WhenTheProductionDatacenterIsNotArmed_ShouldRefuseWithoutWriting()
    {
        var dc = await SetUpAsync(DatacenterProtection.Production);

        var response = await SendAsync(HttpMethod.Post, dc.Id, "aliases", new FirewallAliasRequest { Name = "nas", Cidr = "10.0.100.50" });
        var state = await GetAsync<ClusterFirewallDto>($"/api/datacenters/{dc.Id}/firewall");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(state.Aliases.Select(a => a.Name), Does.Not.Contain("nas"));
        });
    }

    [Test]
    public async Task PreviewCertificates_WhenOneNodeIsAsked_ShouldComputeBlockedOnThatNodeOnly()
    {
        // The window of one valid node must not leave "Renew" active because another node expires soon.
        var dc = await SetUpAsync(joined: ["pve-node-01", "pve-node-03"], variant: o => o with { AcmeCertificateDays = 20 });
        var all = await GetAsync<ClusterNodeOpsPreviewDto>($"/api/datacenters/{dc.Id}/all-nodes/certificates");
        var one = await GetAsync<ClusterNodeOpsPreviewDto>($"/api/datacenters/{dc.Id}/all-nodes/certificates?node=pve-node-01");

        Assert.Multiple(() =>
        {
            Assert.That(all.Blocked, Is.Null, "deux nœuds expirent bientôt");
            Assert.That(one.Nodes.Select(n => n.Node), Is.EqualTo(new[] { "pve-node-01" }));
            Assert.That(one.Blocked, Is.Not.Null, "pve-node-01 est valable : rien à renouveler sur lui");
        });
    }

    [Test]
    public async Task Certificates_WhenRenewingAllNodes_ShouldRenewOnlyTheExpiringOnesThroughAcmeOrTheSshKey()
    {
        var dc = await SetUpAsync(joined: ["pve-node-01", "pve-node-03"], variant: o => o with { AcmeCertificateDays = 20 });
        var preview = await GetAsync<ClusterNodeOpsPreviewDto>($"/api/datacenters/{dc.Id}/all-nodes/certificates");

        var job = await StartAsync($"/api/datacenters/{dc.Id}/all-nodes/certificates");
        var done = await WaitAsync(job.Id);
        var after = await GetAsync<ClusterNodeOpsPreviewDto>($"/api/datacenters/{dc.Id}/all-nodes/certificates");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.NodeCertificate}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(preview.Nodes.Single(n => n.Node == "pve-node-01").Skip, Does.StartWith("Valable jusqu'au "), "auto-signé à 600 jours : sauté");
            Assert.That(preview.Nodes.Where(n => n.Node != "pve-node-01").Select(n => n.Skip), Is.All.Null, "ACME sur le deuxième, clé SSH sur le troisième");
            Assert.That(preview.Nodes.Single(n => n.Node == "pve-node-03").ExpiresAt, Is.LessThan(DateTimeOffset.UtcNow.AddDays(30)));
            Assert.That(done.State, Is.EqualTo(JobState.Ok), "un nœud encore valable n'est pas un avertissement : " + Summary(done));
            Assert.That(after.Nodes.Single(n => n.Node == "pve-node-03").ExpiresAt, Is.GreaterThan(DateTimeOffset.UtcNow.AddDays(700)), "auto-signé : 2 ans");
            Assert.That(after.Nodes.Single(n => n.Node == "pve-node-02").ExpiresAt, Is.GreaterThan(DateTimeOffset.UtcNow.AddDays(80)), "ACME : 90 jours");
            Assert.That(after.Blocked, Is.EqualTo("Certificats valides plus de 30 jours : rien à renouveler"), "tout est valable au-delà de 30 jours");
            Assert.That(done.Steps.Where(s => s.Label.Contains("contrôler", StringComparison.Ordinal)).Select(s => s.Message), Has.All.Contain("→"));
            Assert.That(audit.Items.Where(e => e.Success).Select(e => e.EntityName), Is.EquivalentTo(new[] { "pve-node-02", "pve-node-03" }));
            Assert.That(audit.Items.Select(e => e.Details), Has.None.Contain("force"), "ACME renouvelé sans « force »");
        });
    }

    [Test]
    public async Task Certificates_WhenTheProductionDatacenterIsNotArmed_ShouldRefuseTheLaunch()
    {
        var dc = await SetUpAsync(DatacenterProtection.Production, joined: ["pve-node-03"]);

        var response = await _Client.PostAsync($"/api/datacenters/{dc.Id}/all-nodes/certificates", null);
        var refused = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.RunTool}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "armement vérifié au lancement, pas dans le job");
            Assert.That(refused.Items.Where(e => !e.Success).Select(e => e.Details), Has.Some.Contain(ToolIds.ClusterCertificates));
        });
    }

    [Test]
    public async Task AllNodes_WhenLaunchedTwiceOrDuringAnotherClusterOperation_ShouldStartASingleJob()
    {
        var dc = await SetUpAsync(joined: ["pve-node-01", "pve-node-03"], variant: o => o with { AcmeCertificateDays = 20 });
        var url = $"/api/datacenters/{dc.Id}/all-nodes/certificates";

        var clicks = await Task.WhenAll(_Client.PostAsync(url, null), _Client.PostAsync(url, null));
        var scripts = await _Client.PostAsync($"/api/datacenters/{dc.Id}/all-nodes/scripts", null);
        var started = clicks.Single(r => r.StatusCode == HttpStatusCode.OK);
        var job = (await started.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!;
        var preview = await GetAsync<ClusterNodeOpsPreviewDto>($"/api/datacenters/{dc.Id}/all-nodes/scripts");
        await WaitAsync(job.Id);

        Assert.Multiple(() =>
        {
            Assert.That(clicks.Select(r => r.StatusCode), Is.EquivalentTo(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }), "deux clics : un seul job");
            Assert.That(scripts.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "l'autre action « Tous les nœuds » attend la fin");
            Assert.That(preview.ActiveJobId, Is.EqualTo(job.Id));
        });
    }

    [Test]
    public async Task Scripts_WhenRunOnAllNodes_ShouldUpdateTheJoinedOnesAndSkipTheOthersWithTheReason()
    {
        var dc = await SetUpAsync(joined: ["pve-node-01", "pve-node-02"], variant: o => o with { SshScriptVersion = 11 });
        var preview = await GetAsync<ClusterNodeOpsPreviewDto>($"/api/datacenters/{dc.Id}/all-nodes/scripts");

        var done = await WaitAsync((await StartAsync($"/api/datacenters/{dc.Id}/all-nodes/scripts")).Id);
        var status = await GetAsync<NodeSshStatusDto>("/api/node-ssh");

        Assert.Multiple(() =>
        {
            Assert.That(preview.Nodes.Single(n => n.Node == "pve-node-03").Skip, Is.Not.Null, "clé jamais essayée");
            Assert.That(done.State, Is.EqualTo(JobState.Warning), "un nœud sauté : " + Summary(done));
            Assert.That(done.Steps.Where(s => s.State == JobState.Error), Is.Empty, Summary(done));
            Assert.That(status.Hosts.Where(h => h.DatacenterId == dc.Id).Select(h => h.ScriptVersion), Is.All.EqualTo(NodeSshRules.ScriptVersion), "script mis à jour");
        });
    }

    [Test]
    public async Task Scripts_WhenScriptAndBannerAreAlreadyUpToDate_ShouldHaveNothingToDo()
    {
        var dc = await SetUpAsync(joined: ["pve-node-01", "pve-node-02"]);
        await WaitAsync((await StartAsync($"/api/datacenters/{dc.Id}/all-nodes/scripts")).Id);

        var preview = await GetAsync<ClusterNodeOpsPreviewDto>($"/api/datacenters/{dc.Id}/all-nodes/scripts");
        var again = await _Client.PostAsync($"/api/datacenters/{dc.Id}/all-nodes/scripts", null);

        Assert.Multiple(() =>
        {
            Assert.That(preview.Nodes.Where(n => n.Node != "pve-node-03").Select(n => n.Skip), Is.All.EqualTo("Script et bandeau à jour."));
            Assert.That(preview.Blocked, Is.EqualTo("Rien à faire."), "« Lancer » désactivé");
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        });
    }

    [TestCase("pve-node-01", "Rien à faire.")]
    [TestCase("pve-node-03", "Clé SSH jamais essayée (empreinte non épinglée).")]
    public async Task Scripts_WhenAskedForOneNodeThatHasNothingToRun_ShouldSayWhy(string node, string reason)
    {
        var dc = await SetUpAsync(joined: ["pve-node-01"]);

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/all-nodes/scripts", new NodeScriptsRequest { Nodes = [node], RemoveNag = false });

        Assert.That((await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Error?.Message, Is.EqualTo(reason));
    }

    [Test]
    public async Task Scripts_WhenTheNodeScriptIsNewer_ShouldRemoveTheBannerWithoutDowngradingTheScript()
    {
        var dc = await SetUpAsync(joined: ["pve-node-01"], variant: o => o with { SshScriptVersion = NodeSshRules.ScriptVersion + 1 });
        var preview = await GetAsync<ClusterNodeOpsPreviewDto>($"/api/datacenters/{dc.Id}/all-nodes/scripts");

        var done = await WaitAsync((await StartAsync($"/api/datacenters/{dc.Id}/all-nodes/scripts")).Id);
        var status = await GetAsync<NodeSshStatusDto>("/api/node-ssh");

        Assert.Multiple(() =>
        {
            Assert.That(preview.Nodes.Single(n => n.Node == "pve-node-01").Plan, Is.EqualTo("Script à jour : retirer le bandeau."));
            Assert.That(done.Steps.Where(s => s.State == JobState.Error), Is.Empty, Summary(done));
            Assert.That(status.Hosts.Single(h => h.DatacenterId == dc.Id && h.Node == "pve-node-01").ScriptVersion, Is.EqualTo(NodeSshRules.ScriptVersion + 1),
                "script plus récent gardé : " + Summary(done));
        });
    }

    // ------------------------------------------------------------------------------------------------

    [Test]
    public async Task NodeRule_WhenItWouldCutWilcoOrItsMoveFails_ShouldRefuseOrLeaveItOff()
    {
        var dc = await SetUpAsync();
        const string node = "pve-node-01";
        await OkAsync(HttpMethod.Post, dc.Id, $"nodes/{node}/access-rules", null);
        var drop = new FirewallRuleRequest { Type = "in", Action = "DROP", Proto = "tcp", Dport = "8006", Comment = "b2-infra" };

        var onTop = await SendAsync(HttpMethod.Post, dc.Id, $"nodes/{node}/rules", drop);
        var count = _Factory.FakePveState.HostFirewallRules(node).Count;
        _Factory.FakePveState.FirewallMoveFails = true;
        var failed = await SendAsync(HttpMethod.Post, dc.Id, $"nodes/{node}/rules", drop with { MoveTo = count });
        var left = _Factory.FakePveState.HostFirewallRules(node);
        _Factory.FakePveState.FirewallMoveFails = false;
        var placed = await OkAsync(HttpMethod.Post, dc.Id, $"nodes/{node}/rules", drop with { MoveTo = count });
        var end = _Factory.FakePveState.HostFirewallRules(node)[^1];

        Assert.Multiple(() =>
        {
            Assert.That(onTop.IsSuccessStatusCode, Is.False, "DROP 8006 en tête : wilco coupé, refusé avant l'envoi");
            Assert.That(failed.IsSuccessStatusCode, Is.False, "déplacement refusé par Proxmox");
            // A failure on the way restores the old firewall (node's automatic rollback), no more disabled rule left at the top.
            Assert.That(left.Select(r => r["action"] as string), Has.No.Member("DROP"), "échec du déplacement : ancien pare-feu remis");
            Assert.That(left, Has.Count.EqualTo(count));
            Assert.That(placed.Rules[^1] is { Action: "DROP", Dport: "8006", Enabled: true }, Is.True, "placée en bas puis allumée");
            Assert.That(Convert.ToInt32(end["enable"], System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo(1));
            Assert.That(placed.Rules, Has.Count.EqualTo(count + 1));
        });
    }

    [Test]
    public async Task GroupRule_WhenANodeCitesTheGroupAndTheRuleWouldCutWilcoOrItsMoveFails_ShouldRefuseOrLeaveItOff()
    {
        var dc = await SetUpAsync();
        const string node = "pve-node-01";
        await OkAsync(HttpMethod.Post, dc.Id, "groups", new FirewallGroupRequest { Name = "b2infra" });
        await OkAsync(HttpMethod.Post, dc.Id, $"nodes/{node}/access-rules", null);
        await OkAsync(HttpMethod.Post, dc.Id, $"nodes/{node}/rules", new FirewallRuleRequest { Type = "group", Action = "b2infra" });
        var drop = new FirewallRuleRequest { Type = "in", Action = "DROP", Proto = "tcp", Dport = "8006" };

        var refused = await SendAsync(HttpMethod.Post, dc.Id, "groups/b2infra/rules", drop);
        await OkAsync(HttpMethod.Post, dc.Id, "groups/b2infra/rules", new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Proto = "tcp", Dport = "8006", Source = wilco });
        _Factory.FakePveState.FirewallMoveFails = true;
        var failed = await SendAsync(HttpMethod.Post, dc.Id, "groups/b2infra/rules", drop with { MoveTo = 1 });
        _Factory.FakePveState.FirewallMoveFails = false;
        var group = (await GetAsync<ClusterFirewallDto>($"/api/datacenters/{dc.Id}/firewall")).Groups.Single(g => g.Name == "b2infra");

        Assert.Multiple(() =>
        {
            Assert.That(refused.IsSuccessStatusCode, Is.False, "groupe cité en tête du nœud : DROP 8006 coupe wilco, refusé");
            Assert.That(failed.IsSuccessStatusCode, Is.False);
            Assert.That(group.Rules.Single() is { Action: "ACCEPT", Source: wilco, Enabled: true }, Is.True,
                "échec du déplacement : ancien groupe remis, plus de règle éteinte laissée en tête");
        });
    }

    private async Task<DatacenterDto> SetUpAsync(DatacenterProtection protection = DatacenterProtection.Test, IReadOnlyList<string>? joined = null,
        Func<FakePveOptions, FakePveOptions>? variant = null)
    {
        if (variant is not null)
            await _Factory.InitializeFakePveAsync(variant);
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, protection);
        foreach (var (key, value) in new[] { (ServicesSettings.LinksWilcoAddress.Key, wilco), (MaintenanceSettings.PollSeconds.Key, "1") })
        {
            var saved = await _Client.PutAsJsonAsync($"/api/settings/{key}", new SettingUpdateRequest { Value = value });
            Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK), key);
        }

        // Firewall: without a list, all reachable nodes (automatic rollback set on each).
        if (joined is null)
            await _Factory.JoinNodesAsync(_Client, dc.Id);
        else if (joined.Count > 0)
        {
            Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
            foreach (var node in joined)
            {
                var test = await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/{node}", null);
                Assert.That((await test.Content.ReadFromJsonAsync<ApiResponse<NodeSshTestDto>>(ApiFactory.Json))!.Data!.Success, Is.True, node);
            }
        }

        return dc;
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string dcId, string path, object? body) =>
        _Client.SendAsync(new HttpRequestMessage(method, $"/api/datacenters/{dcId}/firewall/{path}")
        {
            Content = body is null ? null : JsonContent.Create(body, body.GetType(), options: ApiFactory.Json)
        });

    private async Task<ClusterFirewallDto> OkAsync(HttpMethod method, string dcId, string path, object? body)
    {
        var response = await SendAsync(method, dcId, path, body);
        var read = await response.Content.ReadFromJsonAsync<ApiResponse<ClusterFirewallDto>>(ApiFactory.Json);
        Assert.That(read!.Success, Is.True, $"{method} {path} : {read.Error?.Message}");
        return read.Data!;
    }

    private async Task<JobDto> StartAsync(string url)
    {
        var response = await _Client.PostAsync(url, null);
        var read = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        Assert.That(read!.Success, Is.True, read.Error?.Message);
        return read.Data!;
    }

    private Task<JobDto> WaitAsync(string id) => _Client.WaitJobAsync(id, 120, j => j.IsFinished || j.State == JobState.Waiting);

    private static string Summary(JobDto job) => string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}"));

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);
}
