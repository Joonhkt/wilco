using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "Upgrade to 9" (Proxmox VE 8 → 9) against the fake Proxmox: "Confirm" mandatory before "Run", cluster name typed,
///     node maintenance (evacuation, pve8to9 read again, repositories and dist-upgrade, reboot, version 9 read again, third-party
///     repositories restored); pve8to9 in FAIL: "Run" greyed out; failed dist-upgrade: stop without reboot, the node stays on 8, the failure
///     is audited.
/// </summary>
public sealed partial class MaintenanceIntegrationTests
{
    [Test]
    public async Task Major_WhenValidatedThenLaunched_ShouldUpgradeTheNodeTo9AndGiveBackTheAcceptedRepo()
    {
        var dc = await MajorSetUpAsync();
        var state = await GetAsync<NodeMajorUpgradeDto>($"/api/datacenters/{dc.Id}/maintenance/{ConsoleNode}/major");
        var early = await MajorStartAsync(dc, ["zabbix.list"]);
        var validated = await MajorValidateAsync(dc);
        var wrongName = await MajorStartAsync(dc, ["zabbix.list"], confirm: "autre");
        var started = await MajorStartAsync(dc, ["zabbix.list"]);
        Assert.That(started.Success, Is.True, started.Error?.Message);
        var done = await DriveAsync(started.Data!.Id, resolve: _ => null);
        var audit = await AuditAsync($"action={AuditActions.NodeMajorUpgrade}&datacenterId={dc.Id}");
        var again = await GetAsync<NodeMajorUpgradeDto>($"/api/datacenters/{dc.Id}/maintenance/{ConsoleNode}/major");
        Assert.Multiple(() =>
        {
            Assert.That((state.From, state.To), Is.EqualTo(("Proxmox VE 8 (bookworm)", "Proxmox VE 9 (trixie)")));
            Assert.That(state.Blocked, Is.Null, string.Join(" ; ", state.Prerequisites.Select(p => $"{p.Label} {p.Status} {p.Detail}")));
            Assert.That(state.Pve8to9?.Warnings, Is.EqualTo(1), "pve8to9 lu, un WARN montré");
            Assert.That(state.Repos.Select(r => r.Name), Is.EqualTo(new[] { "zabbix.list" }), "dépôt tiers proposé");
            Assert.That(early.Success, Is.False, "« Valider » obligatoire avant « Lancer »");
            Assert.That(validated.ValidatedAt, Is.Not.Null, validated.Simulation?.Summary);
            Assert.That(wrongName.Success, Is.False, "nom du cluster tapé");
            Assert.That(done.State, Is.Not.EqualTo(JobState.Error), Failures(done));
            Assert.That(done.OperationNumber, Does.StartWith("2347"));
            Assert.That(_Factory.FakePveState.NodesOnPve8.ContainsKey(ConsoleNode), Is.False, "nœud passé en 9");
            Assert.That(audit.Items.Select(e => e.Success), Has.Some.True.And.None.False, "dist-upgrade et dépôts rendus audités");
            Assert.That(again.Blocked, Is.Not.Null, "plus de montée pour un nœud en 9 (9 → 10 caché)");
        });
    }

    [Test]
    public async Task Major_WhenPve8to9Fails_ShouldGreyLaunchAndRefuseTheValidation()
    {
        var dc = await MajorSetUpAsync();
        _Factory.FakePveState.MajorFail[ConsoleNode] = "pve8to9";
        var state = await GetAsync<NodeMajorUpgradeDto>($"/api/datacenters/{dc.Id}/maintenance/{ConsoleNode}/major");
        var validated = await MajorValidateAsync(dc);
        var started = await MajorStartAsync(dc, []);
        Assert.Multiple(() =>
        {
            Assert.That(state.Blocked, Does.Contain("pve8to9"));
            Assert.That(validated.ValidatedAt, Is.Null, "verdict refusé");
            Assert.That(started.Success, Is.False);
        });
    }

    [Test]
    public async Task Major_WhenTheDistUpgradeFails_ShouldStopWithoutRebootAndAuditTheFailure()
    {
        var dc = await MajorSetUpAsync();
        Assert.That((await MajorValidateAsync(dc)).ValidatedAt, Is.Not.Null);
        _Factory.FakePveState.MajorFail[ConsoleNode] = "upgrade";
        var started = await MajorStartAsync(dc, []);
        Assert.That(started.Success, Is.True, started.Error?.Message);
        // The failure stops the rest: the maintenance waits for the person's decision (or ends in failure), never a reboot.
        var done = await WaitAsync(started.Data!.Id, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision));
        var audit = await AuditAsync($"action={AuditActions.NodeMajorUpgrade}&datacenterId={dc.Id}");
        var failed = done.Steps.First(s => s.State == JobState.Error);
        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.Not.EqualTo(JobState.Ok));
            Assert.That(failed.Message, Does.Contain("journalctl"), "la suite est dite");
            Assert.That(done.Steps.SkipWhile(s => s.Index != failed.Index).Skip(1).Where(s => s.Label.Contains(Messages.Maintenance_Step_Reboot.Split('{')[0].Trim(), StringComparison.Ordinal))
                .Select(s => s.State), Has.None.EqualTo(JobState.Ok), "jamais de redémarrage après un échec");
            Assert.That(_Factory.FakePveState.NodesOnPve8.ContainsKey(ConsoleNode), Is.True, "le nœud reste en 8");
            Assert.That(audit.Items.Select(e => e.Success), Has.Some.False, "échec audité");
        });
    }

    [TestCase("repos=pending", "encore en place", "remis comme avant")]
    [TestCase("packages=idle", "remis comme avant", "encore en place")]
    public async Task Major_WhenAptRefusesTheNewRepositories_ShouldSayWhetherTheOldOnesAreBack(string fact, string said, string unsaid)
    {
        var dc = await MajorSetUpAsync();
        Assert.That((await MajorValidateAsync(dc)).ValidatedAt, Is.Not.Null);
        _Factory.FakePveState.SshAnswers[(ConsoleNode, "pve-upgrade")] = () => new FakeShellAnswer(4, []) { Errors = ["apt-get update"] };
        _Factory.FakePveState.SshAnswers[(ConsoleNode, "facts")] = () => new FakeShellAnswer(0, ["version=1.0.0", $"node={ConsoleNode}", fact]);

        var started = await MajorStartAsync(dc, []);
        Assert.That(started.Success, Is.True, started.Error?.Message);
        var done = await WaitAsync(started.Data!.Id, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision));

        Assert.That(done.Steps.First(s => s.State == JobState.Error).Message, Does.Contain(said).And.Not.Contain(unsaid));
    }

    [Test]
    public async Task Major_WhenAVmComesBackDuringPve8to9_ShouldStopBeforeAnyWrite()
    {
        var dc = await MajorSetUpAsync();
        Assert.That((await MajorValidateAsync(dc)).ValidatedAt, Is.Not.Null);
        var state = _Factory.FakePveState;
        var back = state.RunningGuests()[0];
        var upgrades = 0;
        state.SshAnswers[(ConsoleNode, "pve8to9")] = () =>
        {
            // Read by the job, once the node is empty.
            if (!state.GuestsOn(ConsoleNode).Intersect(state.RunningGuests()).Any())
                state.Guest(back)!.Node = ConsoleNode;
            return state.DistUpgradeSsh(ConsoleNode, "pve8to9")!;
        };
        state.SshAnswers[(ConsoleNode, "pve-upgrade")] = () =>
        {
            Interlocked.Increment(ref upgrades);
            return state.DistUpgradeSsh(ConsoleNode, "pve-upgrade bookworm:trixie")!;
        };

        var started = await MajorStartAsync(dc, []);
        Assert.That(started.Success, Is.True, started.Error?.Message);
        var done = await WaitAsync(started.Data!.Id, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision));

        Assert.Multiple(() =>
        {
            Assert.That(state.Guest(back)!.Node, Is.EqualTo(ConsoleNode), "témoin : la VM est revenue");
            Assert.That(upgrades, Is.Zero, "aucun paquet touché");
            Assert.That(done.Steps.FirstOrDefault(s => s.State == JobState.Error)?.Message, Does.Contain($"({back})"));
        });
    }

    [Test]
    public async Task Major_WhenBootIsShort_ShouldBlockValidate()
    {
        var dc = await MajorSetUpAsync(o => o with { BootShortNodes = [ConsoleNode] });
        var state = await GetAsync<NodeMajorUpgradeDto>($"/api/datacenters/{dc.Id}/maintenance/{ConsoleNode}/major");
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{ConsoleNode}/major/validate", new NodeMajorUpgradeRequest(), ApiFactory.Json);
        var validated = await response.Content.ReadFromJsonAsync<ApiResponse<NodeMajorUpgradeDto>>(ApiFactory.Json);
        var boot = state.Prerequisites.SingleOrDefault(p => p.Label == Messages.Dist_Node_Boot);
        Assert.Multiple(() =>
        {
            Assert.That(boot?.Status, Is.EqualTo(DistCheckStatus.Blocking), boot?.Detail);
            Assert.That(boot?.Detail, Does.Contain("/dev/"), "la partition EFI à l'étroit est nommée");
            Assert.That(state.Blocked, Is.Not.Null, "« Valider » refusé");
            Assert.That(validated?.Data?.ValidatedAt, Is.Null, "verdict refusé");
        });
    }

    /// <summary>Cluster where <see cref="ConsoleNode" /> is still on 8.4 (the others already on 9: mixed versions allowed), SSH key tested.</summary>
    private async Task<DatacenterDto> MajorSetUpAsync(Func<FakePveOptions, FakePveOptions>? more = null)
    {
        var dc = await SetUpAsync(o => (more ?? (x => x))(o with { Pve8Nodes = [ConsoleNode] }));
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).IsSuccessStatusCode, Is.True);
        foreach (var node in new[] { "pve-node-01", ConsoleNode, Node })
            await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/{node}", null);
        return dc;
    }

    private async Task<NodeMajorUpgradeDto> MajorValidateAsync(DatacenterDto dc)
    {
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{ConsoleNode}/major/validate", new NodeMajorUpgradeRequest(), ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<NodeMajorUpgradeDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private async Task<ApiResponse<JobDto>> MajorStartAsync(DatacenterDto dc, IReadOnlyList<string> keep, string? confirm = null)
    {
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{ConsoleNode}/major",
            new NodeMajorUpgradeRequest { KeepRepos = keep, Confirm = confirm ?? dc.Name }, ApiFactory.Json);
        return (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
    }
}
