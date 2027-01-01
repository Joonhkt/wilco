using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Automatic rollback of the firewall (a change that loses control is undone;
///     an unreadable security group turns read-only) against the fake Proxmox and its simulated key: access kept → change kept;
///     API lost → restored through the key; key lost → restored by the node's timer; wilco silent → the node restores on its own; datacenter:
///     guard on each node, restored once; without a key: refused before anything is sent; group read-only if a node firewall is unreadable.
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class FirewallGuardIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();
    private const string wilco = "172.21.3.2";
    private const string Node = "pve-node-01";

    private static readonly FirewallRuleRequest _Harmless = new() { Type = "in", Action = "ACCEPT", Proto = "tcp", Dport = "9100", Source = "172.21.9.0/24", Comment = "fw-retour" };

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    private async Task<string> SetUpAsync(bool join = true)
    {
        _Factory = await _Hosts.GetAsync(settings: ApiFactory.NodeShell);
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var saved = await _Client.PutAsJsonAsync($"/api/settings/{ServicesSettings.LinksWilcoAddress.Key}", new SettingUpdateRequest { Value = wilco });
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        if (join)
            await _Factory.JoinNodesAsync(_Client, dc.Id);
        return dc.Id;
    }

    private async Task<(HttpStatusCode Status, ClusterFirewallDto? Data, string? Error)> SendAsync(HttpMethod method, string dc, string path, object? body)
    {
        using var response = await _Client.SendAsync(new HttpRequestMessage(method, $"/api/datacenters/{dc}/firewall/{path}")
        {
            Content = body is null ? null : JsonContent.Create(body, body.GetType(), options: ApiFactory.Json)
        });
        var read = await response.Content.ReadFromJsonAsync<ApiResponse<ClusterFirewallDto>>(ApiFactory.Json);
        return (response.StatusCode, read?.Data, read?.Error?.Message);
    }

    private IReadOnlyList<string?> HostRules() => [.. _Factory.FakePveState.HostFirewallRules(Node).Select(r => r["comment"] as string)];

    private bool AnyGuard() => _Factory.FakePveState.NodeStates().Any(n => _Factory.FakePveState.HasFwGuard(n.Name));

    [TestCase("rules")]
    [TestCase("nodes/pve-node-01/rules")]
    [TestCase("groups/web/rules")]
    [TestCase("vnets/vnet20/rules")]
    public async Task RuleAtAPosition_WhenTheListReadIsNotSaid_ShouldRefuseAndChangeNothing(string rules)
    {
        var dc = await SetUpAsync();
        var rule = _Harmless with { Type = rules.StartsWith("vnets", StringComparison.Ordinal) ? "forward" : "in" };
        var added = await SendAsync(HttpMethod.Post, dc, rules, rule);
        Assert.That(added.Status, Is.EqualTo(HttpStatusCode.OK), added.Error);

        var update = await SendAsync(HttpMethod.Put, dc, $"{rules}/0", rule with { Comment = "à l'aveugle" });
        var delete = await SendAsync(HttpMethod.Delete, dc, $"{rules}/0", null);
        var known = await SendAsync(HttpMethod.Delete, dc, $"{rules}/0?digest={added.Data!.Digest}", null);

        Assert.That((update.Status, delete.Status), Is.EqualTo((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest)));
        Assert.That(known.Status, Is.EqualTo(HttpStatusCode.OK), known.Error);
    }

    [Test]
    public async Task NodeRule_WhenWilcoStillReachesTheNode_ShouldKeepTheChangeWithoutAClick()
    {
        var dc = await SetUpAsync();

        var added = await SendAsync(HttpMethod.Post, dc, $"nodes/{Node}/rules", _Harmless);

        Assert.Multiple(() =>
        {
            Assert.That(added.Status, Is.EqualTo(HttpStatusCode.OK), added.Error);
            Assert.That(HostRules(), Does.Contain("fw-retour"), "modification gardée");
            Assert.That(AnyGuard(), Is.False, "minuterie arrêtée par fw-keep : rien ne reviendra");
            Assert.That(added.Data?.WriteBlocked, Is.Null);
        });
    }

    [Test]
    public async Task NodeRule_WhenTheApiIsLostAfterTheChange_ShouldPutTheOldFirewallBackThroughTheKey()
    {
        var dc = await SetUpAsync();
        var before = HostRules();
        _Factory.FakePveState.FirewallCutsApi.Add(Node);

        var added = await SendAsync(HttpMethod.Post, dc, $"nodes/{Node}/rules", _Harmless);

        Assert.Multiple(() =>
        {
            Assert.That(added.Status, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(added.Error, Does.Contain(Node).And.Contain("8006"), "ce qui est perdu est dit");
            Assert.That(HostRules(), Is.EqualTo(before), "ancien pare-feu remis tout de suite");
            Assert.That(AnyGuard(), Is.False);
        });
    }

    [TestCase(4, "", "des règles plus récentes sont en place")]
    [TestCase(5, "une copie de l'ancien pare-feu a disparu sur pve-node-01 ; le reste est remis", "une copie a disparu")]
    public async Task NodeRule_WhenTheNodeWillNotPutItsOldFirewallBack_ShouldNotAnnounceItsReturn(int exit, string answered, string said)
    {
        var dc = await SetUpAsync();
        _Factory.FakePveState.FirewallCutsApi.Add(Node);
        _Factory.FakePveState.SshAnswers[(Node, "fw-revert")] = () => new FakeShellAnswer(exit, []) { Errors = [answered] };

        var added = await SendAsync(HttpMethod.Post, dc, $"nodes/{Node}/rules", _Harmless);

        Assert.That(added.Status, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(added.Error, Does.Contain(said).And.Contain(Node).And.Not.Contain("remet seul").And.Not.Contain("Ancien pare-feu remis."));
    }

    [TestCase("waiting", "attend encore")]
    [TestCase("retry", "réessaie seul")]
    [TestCase("newer", "des règles plus récentes sont en place")]
    public async Task NodeRule_WhenTheNodeStillHoldsAnOldFirewall_ShouldSayWhyAndChangeNothing(string why, string said)
    {
        var dc = await SetUpAsync();
        var before = HostRules();
        _Factory.FakePveState.SshAnswers[(Node, "fw-guard")] = () => new FakeShellAnswer(3, [$"held=1790000000 {why}"]) { Errors = ["ancien pare-feu encore garde"] };

        var added = await SendAsync(HttpMethod.Post, dc, $"nodes/{Node}/rules", _Harmless);

        Assert.That(added.Status, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(added.Error, Does.Contain(said).And.Contain(Node).And.Not.Contain("held=").And.Not.Contain("encore garde"));
        Assert.That(HostRules(), Is.EqualTo(before));
    }

    [Test]
    public async Task NodeRule_WhenTheKeyIsLostAfterTheChange_ShouldBePutBackByTheNodeTimer()
    {
        var dc = await SetUpAsync();
        var before = HostRules();
        _Factory.FakePveState.FirewallCutsKey.Add(Node);

        var added = await SendAsync(HttpMethod.Post, dc, $"nodes/{Node}/rules", _Harmless);
        var waiting = _Factory.FakePveState.HasFwGuard(Node);
        _Factory.FakePveState.ExpireFwGuardForTest(Node);

        Assert.Multiple(() =>
        {
            Assert.That(added.Status, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(added.Error, Does.Contain("22"), "clé perdue dite, retour à l'heure de la minuterie");
            Assert.That(waiting, Is.True, "jamais gardée : la minuterie du nœud attend");
            Assert.That(HostRules(), Is.EqualTo(before), "le nœud remet seul l'ancien pare-feu");
        });
    }

    [Test]
    public async Task NodeRule_WhenWilcoIsSilentUntilTheTimerFires_ShouldBePutBackByTheNodeAlone()
    {
        var dc = await SetUpAsync();
        var before = HostRules();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _Factory.FakePveState.FirewallStatusHold = hold;

        var pending = SendAsync(HttpMethod.Post, dc, $"nodes/{Node}/rules", _Harmless);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!HostRules().Contains("fw-retour") && DateTime.UtcNow < deadline && !pending.IsCompleted)
            await Task.Delay(50);
        var written = HostRules().Contains("fw-retour");
        _Factory.FakePveState.ExpireFwGuardForTest(Node);
        var restored = HostRules();
        _Factory.FakePveState.FirewallStatusHold = null;
        hold.SetResult();
        var answer = await pending;

        Assert.Multiple(() =>
        {
            Assert.That(written, Is.True, "écrit, wilco muet pendant sa vérification");
            Assert.That(restored, Is.EqualTo(before), "le nœud remet seul l'ancien pare-feu, sans wilco");
            Assert.That(answer.Status, Is.EqualTo(HttpStatusCode.Conflict), "wilco revenu : rien à garder, il le dit");
            Assert.That(HostRules(), Is.EqualTo(before));
            Assert.That(AnyGuard(), Is.False);
        });
    }

    [Test]
    public async Task DatacenterRule_WhenTheBodyIsEmpty_ShouldRefuseAndAddNothing()
    {
        var dc = await SetUpAsync();
        var start = await SendAsync(HttpMethod.Get, dc, "", null);

        var refused = await SendAsync(HttpMethod.Post, dc, "rules", new { });
        var end = await SendAsync(HttpMethod.Get, dc, "", null);

        Assert.Multiple(() =>
        {
            Assert.That(refused.Status, Is.EqualTo(HttpStatusCode.BadRequest), refused.Error);
            Assert.That(refused.Error, Does.Contain("Sens"));
            Assert.That(end.Data!.Rules, Has.Count.EqualTo(start.Data!.Rules.Count), "aucune règle « in ACCEPT any » ajoutée");
        });
    }

    [Test]
    public async Task DatacenterRule_WhenOneNodeLosesTheApi_ShouldArmEveryNodeAndPutClusterFwBackOnce()
    {
        var dc = await SetUpAsync();
        var start = await SendAsync(HttpMethod.Get, dc, "", null);
        var kept = await SendAsync(HttpMethod.Post, dc, "rules", _Harmless);
        _Factory.FakePveState.FirewallCutsApi.Add("pve-node-02");

        var lost = await SendAsync(HttpMethod.Post, dc, "rules", _Harmless with { Dport = "9101", Comment = "fw-retour-2" });
        var end = await SendAsync(HttpMethod.Get, dc, "", null);

        Assert.Multiple(() =>
        {
            Assert.That(start.Data?.WriteBlocked, Is.Null, start.Error);
            Assert.That(kept.Status, Is.EqualTo(HttpStatusCode.OK), kept.Error);
            Assert.That(lost.Status, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(lost.Error, Does.Contain("pve-node-02"));
            Assert.That(end.Data!.Rules.Select(r => r.Comment), Does.Contain("fw-retour").And.Not.Contain("fw-retour-2"), "cluster.fw remis, la 1re modification reste");
            Assert.That(AnyGuard(), Is.False, "les autres nœuds n'avaient plus rien à remettre");
        });
    }

    [Test]
    public async Task DatacenterRule_WhenTheConnectionBreaksDuringTheRollback_ShouldGoOnWithTheOtherNodes()
    {
        var dc = await SetUpAsync();
        _Factory.FakePveState.FirewallCutsApi.Add("pve-node-02");
        _Factory.FakePveState.LoseSshAnswer.Add(("pve-node-01", "fw-revert"));

        var lost = await SendAsync(HttpMethod.Post, dc, "rules", _Harmless);

        Assert.Multiple(() =>
        {
            Assert.That(lost.Status, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(lost.Error, Does.Contain("pve-node-02").And.Contain("8006"), "la raison du retour reste dite");
            Assert.That(AnyGuard(), Is.False, "les nœuds suivants sont remis tout de suite");
        });
    }

    /// <summary>Somebody else changes the list between the read and the write: refused, and their rule stays, even though a copy was kept before it.</summary>
    [Test]
    public async Task DatacenterRule_WhenSomebodyElseChangesTheListMeanwhile_ShouldRefuseAndKeepTheirChange()
    {
        var dc = await SetUpAsync();
        var added = await SendAsync(HttpMethod.Post, dc, "rules", _Harmless);
        SomebodyElseChangesTheListOnTheLastNode();

        var refused = await SendAsync(HttpMethod.Delete, dc, $"rules/0?digest={added.Data!.Digest}", null);
        _Factory.FakePveState.SshAnswers.Clear();
        var end = await SendAsync(HttpMethod.Get, dc, "", null);

        Assert.Multiple(() =>
        {
            Assert.That(refused.Status, Is.EqualTo(HttpStatusCode.Conflict), refused.Error);
            Assert.That(end.Data!.Rules.Select(r => r.Comment), Does.Contain("theirs").And.Contain("fw-retour"));
            Assert.That(AnyGuard(), Is.False, "no timer left that would remove it later");
        });
    }

    /// <summary>Same, once a rule of the change is in place: nothing is put back, both stay, and the refusal says it.</summary>
    [Test]
    public async Task RunAsync_WhenTheListChangesOnceARuleIsWritten_ShouldPutNothingBackAndSayIt()
    {
        var dc = await SetUpAsync();
        var datacenter = (await _Factory.Services.GetRequiredService<IDatacenterRepository>().GetAsync(dc, CancellationToken.None))!;
        using var scope = _Factory.Services.CreateScope();
        var guard = scope.ServiceProvider.GetRequiredService<FirewallGuardService>();

        var refused = await Assert.ThrowsAsync<ApiException>(() => guard.RunAsync(datacenter, AppUser.System, [Node], "test", async writer =>
        {
            await writer.PostAsync("cluster/firewall/rules", [new("type", "in"), new("action", "ACCEPT"), new("comment", "ours")], CancellationToken.None);
            _Factory.FakePveState.AddFirewallRule(_Theirs);
            throw ApiException.Conflict(Messages.Firewall_Changed);
        }, CancellationToken.None));
        var end = await SendAsync(HttpMethod.Get, dc, "", null);

        Assert.Multiple(() =>
        {
            Assert.That(refused!.Message, Is.EqualTo(string.Format(CultureInfo.InvariantCulture, Messages.FwGuard_Left, Messages.Firewall_Changed)));
            Assert.That(end.Data!.Rules.Select(r => r.Comment), Does.Contain("theirs").And.Contain("ours"));
            Assert.That(AnyGuard(), Is.False);
        });
    }

    private static readonly Dictionary<string, string> _Theirs = new() { ["type"] = "in", ["action"] = "ACCEPT", ["proto"] = "tcp", ["dport"] = "9300", ["comment"] = "theirs" };

    /// <summary>The other nodes hold their copy by then: it does not have the rule added here.</summary>
    private void SomebodyElseChangesTheListOnTheLastNode() =>
        _Factory.FakePveState.SshAnswers[(_Factory.FakePveState.NodeStates().Select(n => n.Name).Order(StringComparer.Ordinal).Last(), "fw-guard")] = () =>
        {
            _Factory.FakePveState.AddFirewallRule(_Theirs);
            return new FakeShellAnswer(0, []);
        };

    [Test]
    public async Task Firewall_WhenTheMaintenanceKeyIsMissing_ShouldGreyWritesAndRefuseBeforeSending()
    {
        var dc = await SetUpAsync(join: false);
        var before = HostRules();

        var read = await SendAsync(HttpMethod.Get, dc, $"nodes/{Node}", null);
        var refused = await SendAsync(HttpMethod.Post, dc, $"nodes/{Node}/rules", _Harmless);
        var audit = (await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?action={AuditActions.Firewall}&datacenterId={dc}", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(read.Data?.WriteBlocked, Is.Not.Null, "boutons grisés avec la raison");
            Assert.That(refused.Status, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(HostRules(), Is.EqualTo(before), "rien d'envoyé sans retour automatique");
            Assert.That(audit.Items.Any(e => !e.Success), Is.True, "refus audité");
        });
    }

    [Test]
    public async Task Group_WhenANodeFirewallIsUnreadable_ShouldBeReadOnlyAndRefuseEveryChange()
    {
        var dc = await SetUpAsync();
        var group = (await SendAsync(HttpMethod.Get, dc, "", null)).Data!.Groups.Single(g => g.Name == "web");
        _Factory.FakePveState.FirewallUnreadable.Add("pve-node-02");

        var usage = (await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<FirewallGroupUsageDto>>>($"/api/datacenters/{dc}/firewall/groups-usage", ApiFactory.Json))!.Data!;
        var rule = await SendAsync(HttpMethod.Post, dc, "groups/web/rules", _Harmless);
        var comment = await SendAsync(HttpMethod.Put, dc, "groups/web", new FirewallGroupRequest { Name = "web", Comment = "changé" });
        var delete = await SendAsync(HttpMethod.Delete, dc, "groups/web", null);
        var after = (await SendAsync(HttpMethod.Get, dc, "", null)).Data!.Groups.Single(g => g.Name == "web");
        var audit = (await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?action={AuditActions.Firewall}&datacenterId={dc}", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(usage.Single(u => u.Group == "web").ReadOnly, Does.Contain("pve-node-02"), "lecture seule, avec le nœud illisible");
            Assert.That(rule.Status, Is.EqualTo(HttpStatusCode.Conflict), "règle refusée (avant : nœud illisible sauté)");
            Assert.That(rule.Error, Does.Contain("pve-node-02"));
            Assert.That(comment.Status, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(delete.Status, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(after.Rules.Count, Is.EqualTo(group.Rules.Count));
            Assert.That(after.Comment, Is.EqualTo(group.Comment));
            Assert.That(audit.Items.Count(e => !e.Success), Is.GreaterThanOrEqualTo(3), "refus audités");
            Assert.That(AnyGuard(), Is.False, "refus avant la garde : rien de posé");
        });
    }
}
