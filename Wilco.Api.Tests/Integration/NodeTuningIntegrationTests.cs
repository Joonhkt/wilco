using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Node and PBS optimizations through the maintenance SSH key, end to end against the fake Proxmox and the fake PBS (key played
///     by them, Wilco:SimulatedNodeShell): CPU governor read, set, kept on reboot and checked by the Health page; subscription banner
///     removed on a PBS; script updated through the key; script too old, which asks to paste the command again.
/// </summary>
[TestFixture]
public sealed class NodeTuningIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    /// <summary>Last node of the fake cluster: left in powersave at the start.</summary>
    private const string Powersave = "pve-node-03";

    private const string Node = "pve-node-01";

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Governor_WhenANodeIsNotInTheWantedOne_ShouldBeShownSetKeptAtBootAuditedAndCheckedByHealth()
    {
        var dc = await SetUpAsync();
        await JoinAsync(dc.Id, Node, Powersave);

        var before = await GetAsync<NodeTuningListDto>($"/api/datacenters/{dc.Id}/node-tuning");
        var healthBefore = await HealthAsync(dc.Id);
        var set = await PostJsonAsync<NodeTuningDto>($"/api/datacenters/{dc.Id}/node-tuning/{Powersave}/governor", new NodeGovernorRequest { Governor = "performance" });
        var healthAfter = await HealthAsync(dc.Id);
        var refused = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/node-tuning/{Node}/governor", new NodeGovernorRequest { Governor = "turbo" });
        var invalid = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/node-tuning/{Node}/governor", new NodeGovernorRequest { Governor = "x; reboot" });
        var audit = await AuditAsync($"action={AuditActions.NodeGovernor}&datacenterId={dc.Id}");

        var powersave = before.Nodes.Single(n => n.Node == Powersave);
        Assert.Multiple(() =>
        {
            Assert.That(before.HasKey, Is.True);
            Assert.That(before.DefaultGovernor, Is.EqualTo(NodeTuningRules.Performance));
            Assert.That(before.Nodes.Single(n => n.Node == "pve-node-02").Error, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.NodeSsh_NotJoined, "pve-node-02")),
                "un nœud jamais essayé n'est pas lu");
            Assert.That(powersave.Facts!.Governor, Is.EqualTo("powersave"));
            Assert.That(powersave.GovernorDeviates, Is.True);
            Assert.That(powersave.ScriptState, Is.EqualTo(NodeSshScriptState.Current));
            Assert.That(before.Nodes.Single(n => n.Node == Node).GovernorDeviates, Is.False);
            Assert.That(Governor(healthBefore)?.Items.Select(i => i.Label), Is.EqualTo(new[] { Powersave }), "point d'information de la page Santé");
            Assert.That(Governor(healthBefore)?.Severity, Is.EqualTo(HealthSeverity.Info));
            Assert.That(set.Facts!.Governor, Is.EqualTo("performance"));
            Assert.That(set.Facts.BootGovernor, Is.EqualTo("performance"), "gardé au redémarrage");
            Assert.That(set.GovernorChosen, Is.True);
            Assert.That(set.GovernorDeviates, Is.False);
            Assert.That(Governor(healthAfter), Is.Null, "plus rien à signaler");
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "governor non proposé par le nœud");
            Assert.That(invalid.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "jamais envoyé au script");
            Assert.That(audit.Items.Select(e => (e.Success, e.Details!.Contains("« governor performance »", StringComparison.Ordinal))), Is.EqualTo(new[] { (true, true) }));
        });
    }

    [Test]
    public async Task Governor_WhenApplied_ShouldClearTheHealthPointWithoutWaitingForTheNextCheck()
    {
        var dc = await SetUpAsync();
        await JoinAsync(dc.Id, Powersave);
        var before = await HealthAsync(dc.Id);

        await PostJsonAsync<NodeTuningDto>($"/api/datacenters/{dc.Id}/node-tuning/{Powersave}/governor", new NodeGovernorRequest { Governor = "performance" });
        HealthSectionDto after = before;
        for (var i = 0; i < 50 && Governor(after) is not null; i++)
        {
            await Task.Delay(200);
            after = (await GetAsync<HealthReportDto>("/api/health")).Sections.Single(s => s.Id == dc.Id);
        }

        Assert.Multiple(() =>
        {
            Assert.That(Governor(before), Is.Not.Null);
            Assert.That(Governor(after), Is.Null, "« Appliquer » : la Santé suit sans relance à la main");
        });
    }

    [Test]
    public async Task Governor_WhenChosenOnPurposeForANode_ShouldNoLongerBeReportedAndSurviveAReboot()
    {
        var dc = await SetUpAsync();
        await JoinAsync(dc.Id, Powersave);

        await PostJsonAsync<NodeTuningDto>($"/api/datacenters/{dc.Id}/node-tuning/{Powersave}/governor", new NodeGovernorRequest { Governor = "schedutil" });
        _Factory.FakePveState.Shell(Powersave).Rebooted(_Factory.FakePveState.InitialGovernor(Powersave));
        var after = await GetAsync<NodeTuningListDto>($"/api/datacenters/{dc.Id}/node-tuning");
        var health = await HealthAsync(dc.Id);

        var row = after.Nodes.Single(n => n.Node == Powersave);
        Assert.Multiple(() =>
        {
            Assert.That(row.Facts!.Governor, Is.EqualTo("schedutil"), "rétabli au démarrage par le service du script");
            Assert.That(row.WantedGovernor, Is.EqualTo("schedutil"));
            Assert.That(row.GovernorDeviates, Is.False);
            Assert.That(Governor(health), Is.Null, "réglé à dessein : ne remonte plus");
        });
    }

    [Test]
    public async Task Governor_WhenFollowingTheDefault_ShouldApplyItWithoutRememberingAChoice()
    {
        var dc = await SetUpAsync();
        await JoinAsync(dc.Id, Powersave);

        var chosen = await PostJsonAsync<NodeTuningDto>($"/api/datacenters/{dc.Id}/node-tuning/{Powersave}/governor", new NodeGovernorRequest { Governor = "schedutil" });
        var back = await PostJsonAsync<NodeTuningDto>($"/api/datacenters/{dc.Id}/node-tuning/{Powersave}/governor",
            new NodeGovernorRequest { Governor = "ignored", FollowDefault = true });

        Assert.Multiple(() =>
        {
            Assert.That(chosen.GovernorChosen, Is.True);
            Assert.That(back.Facts!.Governor, Is.EqualTo(NodeTuningRules.Performance), "le governor des Paramètres");
            Assert.That(back.GovernorChosen, Is.False, "le nœud suit de nouveau le paramètre");
            Assert.That(back.WantedGovernor, Is.EqualTo(NodeTuningRules.Performance));
        });
    }

    [Test]
    public async Task Nag_OnAPbs_ShouldBeTriedWithTheSameKeyRemovedOnceAndAudited()
    {
        await SetUpAsync();
        var pbs = await CreatePbsAsync();

        var test = await PostAsync<NodeSshTestDto>($"/api/node-ssh/test/{pbs.Id}/{NodeSshRules.PbsNode}");
        var status = await GetAsync<NodeSshStatusDto>("/api/node-ssh");
        var before = await GetAsync<NodeTuningListDto>($"/api/pbs/{pbs.Id}/node-tuning");
        var removed = await PostAsync<NodeTuningDto>($"/api/pbs/{pbs.Id}/node-tuning/subscription-nag");
        var again = await PostAsync<NodeTuningDto>($"/api/pbs/{pbs.Id}/node-tuning/subscription-nag");
        var audit = await AuditAsync($"action={AuditActions.SubscriptionNag}");

        Assert.Multiple(() =>
        {
            Assert.That(test.Success, Is.True, test.Message);
            Assert.That(status.Hosts.Single(h => h.DatacenterId == pbs.Id), Has.Property(nameof(NodeSshHostDto.Kind)).EqualTo(EndpointKind.Pbs)
                .And.Property(nameof(NodeSshHostDto.Fingerprint)).EqualTo("SHA256:fake-pbs-host-key"));
            Assert.That(before.Kind, Is.EqualTo(EndpointKind.Pbs));
            Assert.That(before.Nodes.Single().Label, Is.EqualTo(pbs.Name));
            Assert.That(before.Nodes.Single().Facts!.Nag, Is.EqualTo(SubscriptionNagState.Present));
            Assert.That(removed.Facts!.Nag, Is.EqualTo(SubscriptionNagState.Removed));
            Assert.That(removed.NagRemovalWanted, Is.True);
            Assert.That(again.Facts!.Nag, Is.EqualTo(SubscriptionNagState.Removed), "idempotent");
            Assert.That(audit.Items, Has.Count.EqualTo(2));
            Assert.That(audit.Items.All(e => e is { Success: true, EntityType: AuditEntityTypes.PbsServer }), Is.True);
        });
    }

    [Test]
    public async Task Script_WhenUpdatedThroughTheKey_ShouldSendTheEmbeddedScriptAndRememberItsVersion()
    {
        var dc = await SetUpAsync();
        await JoinAsync(dc.Id, Node);

        var result = await PostAsync<NodeSshTestDto>($"/api/node-ssh/script/{dc.Id}/{Node}");
        var status = await GetAsync<NodeSshStatusDto>("/api/node-ssh");
        var audit = await AuditAsync($"action={AuditActions.NodeSshScript}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(status.ScriptVersion, Is.EqualTo(NodeSshRules.ScriptVersion));
            Assert.That(status.Hosts.Single(h => h.Node == Node).ScriptState, Is.EqualTo(NodeSshScriptState.Current));
            Assert.That(_Factory.FakePveState.Shell(Node).Version, Is.EqualTo(NodeSshRules.ScriptVersion), "script reçu sur l'entrée standard, version lue");
            Assert.That(audit.Items.Select(e => e.Success), Is.EqualTo(new[] { true }));
        });
    }

    [Test]
    public async Task Script_WhenStillInVersionOne_ShouldAskToPasteTheCommandOnceAndNeverRunANewCommand()
    {
        var dc = await SetUpAsync(o => o with { SshScriptVersion = 1 });

        var test = await PostAsync<NodeSshTestDto>($"/api/node-ssh/test/{dc.Id}/{Node}");
        var status = await GetAsync<NodeSshStatusDto>("/api/node-ssh");
        var tuning = await GetAsync<NodeTuningListDto>($"/api/datacenters/{dc.Id}/node-tuning");
        var nag = await _Client.PostAsync($"/api/datacenters/{dc.Id}/node-tuning/{Node}/subscription-nag", null);
        var update = await PostAsync<NodeSshTestDto>($"/api/node-ssh/script/{dc.Id}/{Node}");
        var audit = await AuditAsync($"action={AuditActions.SubscriptionNag}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(test.Success, Is.True);
            Assert.That(test.Message, Does.Contain(string.Format(CultureInfo.CurrentCulture, Messages.NodeSsh_TestReinstall, 1, NodeSshRules.ScriptVersionText)));
            Assert.That(status.Hosts.Single().ScriptState, Is.EqualTo(NodeSshScriptState.Reinstall));
            Assert.That(tuning.Nodes.Single(n => n.Node == Node).Error, Does.Contain("version 1"));
            Assert.That(nag.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
            Assert.That(update.Success, Is.False);
            Assert.That(update.Message, Does.Contain("Recollez"));
            Assert.That(_Factory.FakePveState.Shell(Node).NagRemoved, Is.False, "rien n'a été lancé");
            Assert.That(audit.Items.Select(e => e.Success), Is.EqualTo(new[] { false }), "refus audité");
        });
    }

    // ------------------------------------------------------------------------------------------------

    private async Task<DatacenterDto> SetUpAsync(Func<FakePveOptions, FakePveOptions>? variant = null)
    {
        _Factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync(variant, variant);
        _Client = _Factory.CreateClient();
        var response = await _Client.PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter("DC " + Guid.NewGuid().ToString("N")[..6], DatacenterProtection.Test));
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        return body!.Data!;
    }

    /// <summary>Tries the key on these nodes (fingerprint retained): only the reached nodes are read and set.</summary>
    private async Task JoinAsync(string dcId, params string[] nodes)
    {
        foreach (var node in nodes)
        {
            var test = await PostAsync<NodeSshTestDto>($"/api/node-ssh/test/{dcId}/{node}");
            Assert.That(test.Success, Is.True, test.Message);
        }
    }

    private async Task<DatacenterDto> CreatePbsAsync()
    {
        var response = await _Client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer("PBS Optimisations"));
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private async Task<HealthSectionDto> HealthAsync(string dcId)
    {
        var report = await PostAsync<HealthReportDto>($"/api/health/{dcId}/refresh");
        return report.Sections.Single(s => s.Id == dcId);
    }

    private static HealthFindingDto? Governor(HealthSectionDto section) =>
        section.Findings.SingleOrDefault(f => f.Check == HealthCheckIds.Governor);

    private Task<AuditPage> AuditAsync(string query) => GetAsync<AuditPage>("/api/audit?" + query);

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private Task<T> PostAsync<T>(string url) => _Client.PostDataAsync<T>(url);

    private async Task<T> PostJsonAsync<T>(string url, object request)
    {
        var response = await _Client.PostAsJsonAsync(url, request, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }
}
