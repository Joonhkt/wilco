using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "Add a node" wizard end to end on the fake Proxmox (SSH key played): checks of the spare node (cards
///     enp1s0f0…, NTP missing), "Fix" (clock, card names then reboot), network of the model host applied with automatic
///     rollback, kept or rolled back, iperf3, pvecm add, then the actions of the Cluster step and their "Cancel".
/// </summary>
[TestFixture]
public sealed class NodeOnboardingIntegrationTests
{
    private static readonly Dictionary<string, string> _Settings = new() { ["Wilco:SimulatedNodeShell"] = "true" };
    private readonly SharedApiHosts _Hosts = new();
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Wizard_FromChecksToCluster_ShouldPrepareTheSpareNodeLikeTheOthersAndUndoEachStep()
    {
        var dc = await SetUpAsync();
        var spare = _Factory.FakePveState.SpareNode;
        var node = new NodeJoinRequest { Name = spare, Address = _Factory.FakePveState.SpareAddress, Link1 = "172.27.1.4" };

        // Checks: clock and cards to fix, MTU and 2FA later, the rest good.
        var checks = await PostAsync<NodeChecksDto>(Url(dc.Id, "checks"), node);
        Assert.That(checks.Error, Is.Null);
        var states = checks.Checks.ToDictionary(c => c.Code, c => c.State);
        Assert.Multiple(() =>
        {
            Assert.That(checks.Checks.Select(c => c.Code), Is.EqualTo(new[] { "versions", "repos", "clock", "dns", "nics", "mtu", "corosync", "pbs", "tfa" }));
            Assert.That(states["clock"], Is.EqualTo(NodeCheckState.Fix), Describe(checks));
            Assert.That(states["nics"], Is.EqualTo(NodeCheckState.Fix), Describe(checks));
            Assert.That(states["mtu"], Is.EqualTo(NodeCheckState.Later), Describe(checks));
            Assert.That(states["tfa"], Is.EqualTo(NodeCheckState.Later), Describe(checks));
            Assert.That(new[] { "versions", "repos", "dns", "corosync", "pbs" }.Select(c => states[c]), Is.All.EqualTo(NodeCheckState.Ok), Describe(checks));
            Assert.That(checks.Checks.Single(c => c.Code == "clock").Message, Does.Contain("NTP absent"));
            Assert.That(checks.Checks.Single(c => c.Code == "nics").Change, Does.Contain("enp1s0f0 → eno1"));
            Assert.That(checks.Checks.Single(c => c.Code == "corosync").Message, Does.StartWith("2 liens joignables"));
        });

        // Fix: the clock (read again right away), then the cards (reboot, expected).
        var clock = await PostAsync<NodeFixResultDto>(Url(dc.Id, "fix"), Fix(node, "clock"));
        var nics = await PostAsync<NodeFixResultDto>(Url(dc.Id, "fix"), Fix(node, "nics"));
        var justAfter = await PostAsync<bool>(Url(dc.Id, "reachable"), node);
        await WaitAsync(async () => !await PostAsync<bool>(Url(dc.Id, "reachable"), node));
        await WaitAsync(() => PostAsync<bool>(Url(dc.Id, "reachable"), node));
        var after = await PostAsync<NodeChecksDto>(Url(dc.Id, "checks"), node);
        var nothing = await _Client.PostAsJsonAsync(Url(dc.Id, "fix"), Fix(node, "dns"), ApiFactory.Json);
        // Never a member of the cluster, by name or address (S8): the key is not sent to it.
        var member = await _Client.PostAsJsonAsync(Url(dc.Id, "fix"), Fix(node with { Name = "pve-node-01" }, "nics"), ApiFactory.Json);
        var memberAddress = await _Client.PostAsJsonAsync(Url(dc.Id, "network/apply"), new NodeNetworkRequest { Name = "pve-node-09", Address = "10.0.100.11" },
            ApiFactory.Json);
        Assert.Multiple(() =>
        {
            Assert.That(clock.Checks?.Checks.Single(c => c.Code == "clock").State, Is.EqualTo(NodeCheckState.Ok));
            Assert.That(nics.Rebooting, Is.True);
            Assert.That(justAfter, Is.True, "redémarrage 5 s après la réponse : encore joignable (l'assistant attend de le voir tomber)");
            Assert.That(after.Checks.Single(c => c.Code == "nics").State, Is.EqualTo(NodeCheckState.Ok), Describe(after));
            Assert.That(nothing.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "rien à corriger");
            Assert.That(member.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "nom d'un membre");
            Assert.That(memberAddress.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "adresse d'un membre");
        });

        // Network: that of pve-node-01 (bond0 LACP, vlan-aware vmbr0, vmbr0.20, vmbr1 in 9000), applied then rolled back, applied then kept.
        var network = new NodeNetworkRequest { Name = node.Name, Address = node.Address };
        var plan = await PostAsync<NodeNetworkPlanDto>(Url(dc.Id, "network/plan"), network);
        var applied = await PostAsync<NodeNetworkApplyDto>(Url(dc.Id, "network/apply"), network);
        var bonded = _Factory.FakePveState.SpareInterfaces();
        await PostAsync<bool>(Url(dc.Id, "network/revert"), node);
        var reverted = _Factory.FakePveState.SpareInterfaces();
        await PostAsync<NodeNetworkApplyDto>(Url(dc.Id, "network/apply"), network);
        var iperf = await PostAsync<NodeIperfDto>(Url(dc.Id, "network/iperf"), network);
        await PostAsync<bool>(Url(dc.Id, "network/keep"), node);
        var keptAgain = await _Client.PostAsJsonAsync(Url(dc.Id, "network/keep"), node, ApiFactory.Json);
        var replan = await PostAsync<NodeNetworkPlanDto>(Url(dc.Id, "network/plan"), network);
        Assert.Multiple(() =>
        {
            Assert.That(plan.Blocked, Is.Null);
            Assert.That(plan.Member, Is.EqualTo("pve-node-01"));
            Assert.That(plan.Bond, Is.EqualTo("bond0"));
            Assert.That(plan.Slaves, Is.EqualTo(new[] { "eno1", "eno2" }));
            Assert.That(plan.Mode, Is.EqualTo(NodeBondMode.Lacp));
            Assert.That(plan.JumboMtu, Is.EqualTo(9000));
            Assert.That(plan.Vlans.Select(v => (v.Iface, v.Cidr)), Is.EqualTo(new[] { ("vmbr0.20", (string?)$"10.0.120.{node.Address.Split('.')[3]}/24") }));
            Assert.That(plan.Changes, Has.Some.Contains("bond0").And.Some.Contains("vmbr1"));
            Assert.That(plan.RevertSeconds, Is.EqualTo(120), "paramètre hotes.nouveau.reseau.retour");
            Assert.That(applied.Reachable, Is.True);
            Assert.That(applied.Seconds, Is.EqualTo(120));
            Assert.That(bonded.Single(i => (string?)i["iface"] == "bond0")["slaves"], Is.EqualTo("eno1 eno2"));
            Assert.That(bonded.Single(i => (string?)i["iface"] == "vmbr0")["bridge_ports"], Is.EqualTo("bond0"));
            Assert.That(bonded.Single(i => (string?)i["iface"] == "vmbr0")["cidr"], Is.EqualTo($"{node.Address}/24"), "adresse de l'hôte gardée");
            Assert.That(reverted.Select(i => i["iface"]), Has.None.EqualTo("bond0"), "« Revenir maintenant »");
            Assert.That(iperf.Gbits, Is.EqualTo(9.41));
            Assert.That(keptAgain.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "déjà gardé : rien en attente");
            Assert.That(replan.Changes, Is.Empty, "réseau déjà comme celui du modèle");
        });

        // Cluster: before the addition, nothing is done; pvecm add, then each action and its "Cancel".
        var step = new NodeStepRequest { Name = node.Name, Address = node.Address };
        var before = await PostAsync<NodeClusterStateDto>(Url(dc.Id, "cluster"), step);
        var early = await _Client.PostAsJsonAsync(Url(dc.Id, "cluster/firewall"), step, ApiFactory.Json);
        var join = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/node-join", node with { Password = "s3cret-root", HostKey = $"SHA256:fake-{spare}-host-key" });
        var joined = await WaitJobAsync(join.Id);
        var cluster = await PostAsync<NodeClusterStateDto>(Url(dc.Id, "cluster"), step);
        var firewall = await PostAsync<NodeFirewallResultDto>(Url(dc.Id, "cluster/firewall"), step);
        var rules = _Factory.FakePveState.HostFirewallRules(spare);
        var undo = new NodeFirewallUndoRequest { Name = node.Name, Rules = firewall.Rules, Copied = firewall.Copied, WasEnabled = firewall.WasEnabled };
        // A rule added on top since the copy: undoing by position would remove it.
        _Factory.FakePveState.AddHostFirewallRule(spare, new Dictionary<string, string> { ["type"] = "in", ["action"] = "ACCEPT", ["comment"] = "ajoutée depuis" });
        var undoChanged = await _Client.PostAsJsonAsync(Url(dc.Id, "cluster/firewall/undo"), undo, ApiFactory.Json);
        var rulesChanged = _Factory.FakePveState.HostFirewallRules(spare);
        _Factory.FakePveState.DeleteHostFirewallRule(spare, 0);
        await PostAsync<bool>(Url(dc.Id, "cluster/firewall/undo"), undo);
        var secret = TotpRules.NewSecret();
        var uri = TotpRules.Uri("wilco test", "root@pam", secret);
        var badCode = await _Client.PostAsJsonAsync(Url(dc.Id, "cluster/totp"), new NodeTotpRequest { Name = node.Name, Address = node.Address, Uri = uri, Code = "12a456" },
            ApiFactory.Json);
        var totp = await PostAsync<NodeTotpResultDto>(Url(dc.Id, "cluster/totp"),
            new NodeTotpRequest { Name = node.Name, Address = node.Address, Uri = uri, Code = TotpRules.Code(secret, DateTimeOffset.UtcNow)! });
        var withTotp = await PostAsync<NodeClusterStateDto>(Url(dc.Id, "cluster"), step);
        await PostAsync<bool>(Url(dc.Id, "cluster/totp/undo"), new NodeTotpUndoRequest { Name = node.Name, Address = node.Address, Id = totp.Id });
        var extras = await PostAsync<NodeHostExtrasDto>(Url(dc.Id, "cluster/host"), step);
        await PostAsync<bool>(Url(dc.Id, "cluster/host/undo"),
            new NodeHostExtrasUndoRequest { Name = node.Name, Address = node.Address, Accounts = extras.Accounts, Exporter = extras.Exporter, GovernorBefore = extras.GovernorBefore });
        // OSD: the free NVMe disks of the new host ("Add disks" of the Ceph page), then removed ("Cancel").
        var osdJob = await WaitJobAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/osds",
            new CephOsdBatchRequest { Disks = [.. cluster.Disks.Take(1).Select(d => new CephDiskRef { Node = spare, DevPath = d.DevPath })] })).Id);
        var withOsd = await PostAsync<NodeClusterStateDto>(Url(dc.Id, "cluster"), step);
        var vm = cluster.HaCandidates[0];
        var ha = await WaitJobAsync((await PostAsync<JobDto>(Url(dc.Id, "cluster/ha-test"), new NodeHaTestRequest { Name = node.Name, VmId = vm.VmId })).Id);
        var audit = await GetAsync<AuditPage>($"/api/audit?datacenterId={dc.Id}&pageSize=200");
        Assert.Multiple(() =>
        {
            Assert.That(before.Joined, Is.False);
            Assert.That(early.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "pas encore dans le cluster");
            Assert.That(joined.State, Is.EqualTo(JobState.Ok));
            Assert.That(cluster.Ceph, Is.True);
            Assert.That(cluster.Osds, Is.Empty, "nouvel hôte sans OSD");
            Assert.That(cluster.Disks.Select(d => d.Type), Is.Not.Empty.And.All.EqualTo("nvme"));
            Assert.That(osdJob.State, Is.EqualTo(JobState.Ok));
            Assert.That(withOsd.Osds, Has.Count.EqualTo(1));
            Assert.That(cluster.Joined, Is.True);
            Assert.That(cluster.Member, Is.EqualTo("pve-node-01"));
            Assert.That(cluster.RootTotp, Is.False);
            Assert.That(cluster.FirewallRules, Is.EqualTo(2));
            Assert.That(firewall.Rules, Is.EqualTo(2));
            Assert.That(rules.Select(r => r["comment"]), Is.EqualTo(new[] { "SSH", "Interface" }), "règles recopiées dans l'ordre");
            Assert.That(undoChanged.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(rulesChanged.Select(r => r["comment"]), Is.EqualTo(new[] { "ajoutée depuis", "SSH", "Interface" }), "rien retiré");
            Assert.That(_Factory.FakePveState.HostFirewallRules(spare), Is.Empty, "« Annuler »");
            Assert.That(badCode.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(withTotp.RootTotp, Is.True);
            Assert.That(extras.Governor, Is.EqualTo("performance"));
            Assert.That(extras.Ntp, Is.True, "réglé aux Vérifications");
            Assert.That(ha.State, Is.EqualTo(JobState.Ok));
            Assert.That(audit.Items.Select(a => a.Action), Has.Some.EqualTo(AuditActions.NodeSetup).And.Some.EqualTo(AuditActions.NodeNetwork)
                .And.Some.EqualTo(AuditActions.RootTwoFactor).And.Some.EqualTo(AuditActions.Firewall).And.Some.EqualTo(AuditActions.NodeIperf));
            Assert.That(audit.Items.Select(a => a.Details), Has.None.Contains(secret).And.None.Contains("otpauth"), "jamais le secret du TOTP");
        });
    }

    /// <summary>Production armed by passkey: the addition and the HA test, each with its own signature.</summary>
    [Test]
    public async Task Wizard_WhenEachJobIsSigned_ShouldJoinThenTestHa()
    {
        // The commands of the node are judged themselves, as on a real one: no signature covers the write that simulates them.
        ApiFactory host = null!;
        await using var signed = host = new ApiFactory(settings: _Settings, extraServices: services =>
            services.AddSingleton<INodeShell>(sp => new DirectNodeShell(sp.GetRequiredService<IProxmoxClientFactory>(), () => host, (target, _) => target.Modifies)));
        await SetUpAsync(host: host);
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        var (name, address) = (_Factory.FakePveState.SpareNode, _Factory.FakePveState.SpareAddress);
        await ProductionPasskeyTestSetup.SetForTesterAsync(_Factory.Services);
        try
        {
            await ProductionPasskeyTestSetup.SignAsync(_Client, dc.Id, PasskeyPlan.ForTool(ToolIds.NodeAdd));
            var joined = await WaitJobAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/node-join",
                new NodeJoinRequest { Name = name, Address = address, Link1 = "172.27.1.4", Password = "s3cret-root", HostKey = $"SHA256:fake-{name}-host-key" })).Id);
            var cluster = await PostAsync<NodeClusterStateDto>(Url(dc.Id, "cluster"), new NodeStepRequest { Name = name, Address = address });
            var test = new NodeHaTestRequest { Name = name, VmId = cluster.HaCandidates[0].VmId };

            await ProductionPasskeyTestSetup.SignAsync(_Client, dc.Id, PasskeyPlan.ForTool(ToolIds.NodeAdd));
            var other = await _Client.PostAsJsonAsync(Url(dc.Id, "cluster/ha-test"), test, ApiFactory.Json);
            await ProductionPasskeyTestSetup.SignAsync(_Client, dc.Id, PasskeyPlan.ForTool(ToolIds.NodeHaTest));
            var ha = await WaitJobAsync((await PostAsync<JobDto>(Url(dc.Id, "cluster/ha-test"), test)).Id);

            Assert.That((joined.State, other.IsSuccessStatusCode, ha.State), Is.EqualTo((JobState.Ok, false, JobState.Ok)),
                string.Join(" | ", joined.Steps.Concat(ha.Steps).Select(s => $"{s.Label} : {s.Message}")));
        }
        finally
        {
            await ProductionPasskeyTestSetup.SetAsync(_Factory.Services, false);
        }
    }

    [Test]
    public async Task Checks_WhenTheScriptIsTooOld_ShouldSayWhyInsteadOfChecking()
    {
        var dc = await SetUpAsync(o => o with { SshScriptVersion = 19 });
        var node = new NodeJoinRequest { Name = _Factory.FakePveState.SpareNode, Address = _Factory.FakePveState.SpareAddress };

        var checks = await PostAsync<NodeChecksDto>(Url(dc.Id, "checks"), node);

        Assert.That(checks.Error, Is.Not.Null.And.Contains("20"));
        Assert.That(checks.Checks, Is.Empty);
    }

    // ------------------------------------------------------------------------------------------------

    [Test]
    public async Task CopyFirewall_WhenARuleIsRefusedHalfway_ShouldLeaveTheNewHostAsItWas()
    {
        var dc = await SetUpAsync();
        var spare = _Factory.FakePveState.SpareNode;
        var node = new NodeJoinRequest { Name = spare, Address = _Factory.FakePveState.SpareAddress, Link1 = "172.27.1.4" };
        var joined = await WaitJobAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/node-join", node with { Password = "s3cret-root", HostKey = $"SHA256:fake-{spare}-host-key" })).Id);
        Assert.That(joined.State, Is.EqualTo(JobState.Ok));

        // The 2nd rule (out of 2) refused: pmxcfs lock taken elsewhere.
        _Factory.FakePveState.HostFirewallRuleFailsAt = 2;
        var response = await _Client.PostAsJsonAsync(Url(dc.Id, "cluster/firewall"), new NodeStepRequest { Name = node.Name, Address = node.Address }, ApiFactory.Json);
        Assert.Multiple(() =>
        {
            Assert.That(response.IsSuccessStatusCode, Is.False);
            Assert.That(_Factory.FakePveState.HostFirewallRules(spare), Is.Empty, "la règle déjà posée est retirée");
            Assert.That(_Factory.FakePveState.HostFirewallOptions(spare), Does.Not.ContainKey("enable"), "pare-feu jamais activé sans ses règles");
        });
    }

    [Test]
    public async Task HostExtras_WhenTheGovernorIsRefusedHalfway_ShouldRemoveTheAccountsAndExporterJustPosed()
    {
        var dc = await SetUpAsync();
        var spare = _Factory.FakePveState.SpareNode;
        var node = new NodeJoinRequest { Name = spare, Address = _Factory.FakePveState.SpareAddress, Link1 = "172.27.1.4" };
        var joined = await WaitJobAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/node-join", node with { Password = "s3cret-root", HostKey = $"SHA256:fake-{spare}-host-key" })).Id);
        Assert.That(joined.State, Is.EqualTo(JobState.Ok));

        // The model host has the exporter: it is installed on the new one, then the governor is refused; the result (and so "Cancel") is not
        // returned, the exporter installed by this call is removed.
        _Factory.FakePveState.FakeSsh("pve-node-01", "exporter");
        _Factory.FakePveState.HostGovernorRefusedOn = spare;
        var response = await _Client.PostAsJsonAsync(Url(dc.Id, "cluster/host"), new NodeStepRequest { Name = node.Name, Address = node.Address }, ApiFactory.Json);
        var audit = await GetAsync<AuditPage>($"/api/audit?datacenterId={dc.Id}&pageSize=200");
        Assert.Multiple(() =>
        {
            Assert.That(response.IsSuccessStatusCode, Is.False);
            Assert.That(audit.Items.Select(a => a.Details), Has.Some.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Onboard_Audit_Exporter, spare))
                .And.Some.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Onboard_Audit_ExporterUndo, spare)), "posé puis retiré");
            Assert.That(_Factory.FakePveState.HostExporter(spare), Is.False, "exporteur posé retiré");
            Assert.That(_Factory.FakePveState.HostAccounts(spare), Is.Empty);
        });
    }

    [Test]
    public async Task NodeSettings_WhenTheNodeIsInPlace_ShouldReadRepositoriesNtpAndDnsAndRefuseWhatNeedsNoFix()
    {
        var dc = await SetUpAsync();
        var url = $"/api/datacenters/{dc.Id}/nodes/pve-node-01/settings";

        var settings = await GetAsync<NodeChecksDto>(url);
        var again = await GetAsync<NodeChecksDto>(url);
        var dns = await _Client.PostAsJsonAsync($"{url}/dns", new { }, ApiFactory.Json);
        var unknown = await _Client.PostAsJsonAsync($"{url}/nics", new { }, ApiFactory.Json);
        var missing = await _Client.GetAsync($"/api/datacenters/{dc.Id}/nodes/{_Factory.FakePveState.SpareNode}/settings");
        Assert.Multiple(() =>
        {
            Assert.That(settings.Checks.Select(c => c.Code), Is.EqualTo(new[] { "repos", "clock", "dns" }), "les trois réglages, rien d'autre");
            Assert.That(settings.Checks.Select(c => c.State), Is.All.EqualTo(NodeCheckState.Ok), Describe(settings));
            Assert.That(Describe(again), Is.EqualTo(Describe(settings)), "deuxième visite : la dernière lecture, servie aussitôt");
            Assert.That(dns.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "rien à régler");
            Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "seuls dépôts, NTP et DNS se règlent ici");
            Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "nœud hors du cluster");
        });
    }

    private static string Url(string dcId, string action) => $"/api/datacenters/{dcId}/node-onboarding/{action}";

    private static NodeFixRequest Fix(NodeJoinRequest node, string code) => new() { Name = node.Name, Address = node.Address, Link1 = node.Link1, Code = code };

    private static string Describe(NodeChecksDto checks) => string.Join(" ; ", checks.Checks.Select(c => $"{c.Code} {c.State} : {c.Message}"));

    private async Task<DatacenterDto> SetUpAsync(Func<FakePveOptions, FakePveOptions>? options = null, ApiFactory? host = null)
    {
        _Factory = host ?? await _Hosts.GetAsync(settings: _Settings);
        await _Factory.InitializeFakePveAsync(o => (options ?? (x => x))(o with { CephFlags = [], CephRecovery = TimeSpan.Zero }));
        _Client = _Factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" })).StatusCode,
            Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        return dc;
    }

    private static async Task WaitAsync(Func<Task<bool>> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            if (await done())
                return;
            await Task.Delay(500);
        }

        Assert.Fail("L'hôte n'est pas revenu à temps.");
    }

    private Task<JobDto> WaitJobAsync(string id) => _Client.WaitJobAsync(id, 120);

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private async Task<T> PostAsync<T>(string url, object? request = null)
    {
        var response = await _Client.PostAsJsonAsync(url, request ?? new { }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, $"{url} : {body?.Error?.Message}");
        return body!.Data!;
    }
}
