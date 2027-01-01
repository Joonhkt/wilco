using Entities.Settings;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using Entities.Models;
using Entities.Resources;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Resilience, end to end against the fake Proxmox: HA tool (exclusions, 2-node cluster without QDevice),
///     N+1 (configured RAM, not relocatable, quorum), HA migrations followed to the end, reboot required, optional apt update,
///     new health checks, maximum console duration.
/// </summary>
[TestFixture]
public sealed class ResilienceIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    /// <summary>Second fake cluster of the demo: 2 nodes, without QDevice, with a failed replication.</summary>
    private static readonly Func<FakePveOptions, FakePveOptions> _Lyon = o => o with { ClusterName = "pve-lyon", NodeCount = 2, NodePrefix = "lyon-pve", Seed = 2 };

    [Test]
    public async Task HaTool_WhenTwoNodesWithoutQDevice_ShouldBlockPreviewAndRefuseApply()
    {
        await using var setup = await Setup.StartAsync(_Hosts, _Lyon);

        var preview = await setup.PreviewAsync(ToolIds.Ha);
        Assert.Multiple(() =>
        {
            Assert.That(preview.Blocked, Does.Contain("QDevice").And.Contain("quorum").And.Contain("pvecm qdevice setup"));
            Assert.That(preview.Items, Is.Empty);
        });

        var response = await setup.Client.PostAsJsonAsync($"/api/datacenters/{setup.Dc.Id}/tools/{ToolIds.Ha}/apply",
            new ToolApplyRequest { Items = [new ToolTarget { VmId = 102 }] });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var overview = await setup.GetAsync<DatacenterOverviewDto>($"/api/datacenters/{setup.Dc.Id}/overview");
        Assert.Multiple(() =>
        {
            Assert.That(body!.Error?.Code, Is.EqualTo(ApiErrorCodes.InvalidState), "un appel direct ne contourne pas le refus");
            Assert.That(body.Error!.Message, Does.Contain("QDevice"));
            Assert.That(overview.HaResources.Select(r => r.Sid), Has.None.EqualTo("vm:102"));
        });
    }

    [Test]
    public async Task HaTool_WhenTwoNodesWithQDevice_ShouldPreviewNormally()
    {
        await using var setup = await Setup.StartAsync(_Hosts, o => _Lyon(o) with { QDeviceHost = "172.22.0.50" });

        var preview = await setup.PreviewAsync(ToolIds.Ha);

        Assert.Multiple(() =>
        {
            Assert.That(preview.Blocked, Is.Null);
            Assert.That(preview.Items, Is.Not.Empty);
            Assert.That(preview.Notes, Has.Some.Contains("QDevice 172.22.0.50"));
        });
    }

    [Test]
    public async Task HaTool_ShouldNotPreselectGuestsTheHaCouldNotRestartElsewhere()
    {
        await using var setup = await Setup.StartAsync(_Hosts);

        var preview = await setup.PreviewAsync(ToolIds.Ha);
        var items = preview.Items.ToDictionary(i => i.VmId);
        Assert.Multiple(() =>
        {
            Assert.That(items[100].Applicable, Is.False);
            Assert.That(items[100].Reason, Does.StartWith("disque local sur zfs-fast"));
            Assert.That(items[107].Reason, Does.StartWith("disque local sur local-lvm"), "local-lvm existe partout mais n'est pas partagé");
            Assert.That(items[114].Applicable, Is.False);
            Assert.That(items[114].Reason, Does.StartWith("PCI hostpci0"));
            Assert.That(items[102] is { Applicable: true, Preselected: true }, Is.True);
            Assert.That(items.Keys, Has.None.EqualTo(101).And.None.EqualTo(105).And.None.EqualTo(9001), "déjà sous HA, ou template");
            Assert.That(preview.Notes, Has.Some.Contains("perdre un nœud le garde"));
        });

        var job = await setup.ApplyAsync(ToolIds.Ha, new ToolApplyRequest { Items = [new ToolTarget { VmId = 102 }, new ToolTarget { VmId = 100 }] });
        var overview = await setup.GetAsync<DatacenterOverviewDto>($"/api/datacenters/{setup.Dc.Id}/overview");
        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", job.Steps.Select(s => s.Message)));
            Assert.That(job.Steps, Has.Count.EqualTo(1), "une VM non faisable cochée par un appel direct est écartée");
            Assert.That(overview.HaResources.Select(r => r.Sid), Has.Some.EqualTo("vm:102").And.None.EqualTo("vm:100"));
        });
    }

    [Test]
    public async Task Migrate_WhenGuestUnderHa_ShouldFollowTheRealMigrationToTheEnd()
    {
        await using var setup = await Setup.StartAsync(_Hosts);
        var plan = await setup.GetAsync<MigrationPlanDto>($"/api/datacenters/{setup.Dc.Id}/guests/101/migration-plan");
        var target = plan.Candidates.Single(c => c.Recommended).Node;

        var response = await setup.Client.PostAsJsonAsync($"/api/datacenters/{setup.Dc.Id}/guests/101/migrate", new MigrateRequest { TargetNode = target });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        Assert.That(body!.Data!.Task!.Type, Is.EqualTo("hamigrate"), "Proxmox ne fait que transmettre la demande à la HA");

        var task = await setup.WaitForTaskAsync(body.Data.Upid!);
        // Task finished = VM actually on the target (before, the hamigrate request was enough to finish the task).
        var guest = await setup.GetAsync<GuestDetailDto>($"/api/datacenters/{setup.Dc.Id}/guests/101");
        var history = await setup.GetAsync<IReadOnlyList<TaskDto>>($"/api/datacenters/{setup.Dc.Id}/guests/101/tasks");
        Assert.Multiple(() =>
        {
            Assert.That(task.State, Is.EqualTo(TaskState.Ok), task.ExitStatus);
            Assert.That(guest.Summary.Node, Is.EqualTo(target));
            Assert.That(task.Description, Does.Contain("migration lancée par la HA"));
            Assert.That(history.Where(t => t.Type == "qmigrate").Select(t => t.State), Has.Some.EqualTo(TaskState.Ok));
        });

        // Log of the request: that of the real migration follows it, after it, under a separator.
        var log = await setup.GetAsync<TaskLogDto>($"/api/tasks/log?datacenterId={setup.Dc.Id}&upid={Uri.EscapeDataString(body.Data.Upid!)}");
        var separator = log.Lines.ToList().IndexOf(Messages.Task_HaJournal_Separator);
        Assert.Multiple(() =>
        {
            Assert.That(log.Lines[0], Does.StartWith("Requesting HA migration for VM 101"));
            Assert.That(separator, Is.GreaterThan(0), string.Join(" | ", log.Lines));
            Assert.That(log.Lines.Skip(separator + 1), Has.Some.Contains("starting migration of VM 101"));
        });
    }

    [Test]
    public async Task Evacuate_WhenGuestUnderHa_ShouldWarnAboutFailbackAndFinishOnlyOnTheTarget()
    {
        await using var setup = await Setup.StartAsync(_Hosts);

        var preview = await setup.PreviewAsync(ToolIds.Evacuate, "pve-node-03", option: true);
        var ha = preview.Items.Single(i => i.VmId == 105);
        Assert.Multiple(() =>
        {
            Assert.That(ha.Applicable, Is.True);
            Assert.That(ha.Preselected, Is.False, "la HA la ramènerait : à cocher à la main");
            Assert.That(ha.Reason, Does.Contain("groupe HA « prod »").And.Contain("maintenance HA"), "le groupe préfère pve-node-03, sans nofailback");
            Assert.That(preview.Notes, Has.Some.Contains("ha-manager crm-command node-maintenance enable pve-node-03"));
        });

        var job = await setup.ApplyAsync(ToolIds.Evacuate, new ToolApplyRequest { Choice = "pve-node-03", Items = [new ToolTarget { VmId = 105 }] });
        var guest = await setup.GetAsync<GuestDetailDto>($"/api/datacenters/{setup.Dc.Id}/guests/105");
        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", job.Steps.Select(s => s.Message)));
            Assert.That(guest.Summary.Node, Is.EqualTo(ha.Argument), "l'étape n'est finie que quand la VM tourne sur la cible");
        });
    }

    [Test]
    public async Task Capacity_ShouldCountLocalDiskGuestsApartAndReadTheQuorum()
    {
        await using var setup = await Setup.StartAsync(_Hosts);

        var capacity = await setup.GetAsync<CapacityReportDto>($"/api/datacenters/{setup.Dc.Id}/capacity");
        var dashboard = await setup.GetAsync<DashboardDto>($"/api/dashboard?datacenterId={setup.Dc.Id}");
        var first = capacity.Nodes.Single(n => n.Node == "pve-node-01");
        var relocatable = dashboard.Guests.Where(g => g is { Node: "pve-node-01", IsRunning: true, IsTemplate: false } && g.VmId != 100).Sum(g => g.MemTotal);
        Assert.Multiple(() =>
        {
            Assert.That(first.NotRelocatable.Select(g => g.VmId), Is.EqualTo(new[] { 100 }));
            Assert.That(first.NotRelocatable.Single().Reason, Is.EqualTo("disque local sur zfs-fast"));
            Assert.That(first.LossToAbsorb, Is.EqualTo(relocatable), "RAM configurée des VM relogeables");
            Assert.That(capacity.Verdict, Is.Not.EqualTo(NodeLossVerdict.Absorbed), "jamais « vert » avec une VM non relogeable");
            Assert.That(capacity.SurvivesNodeLoss, Is.False);
            Assert.That(capacity.Quorum.Nodes, Is.EqualTo(3));
            Assert.That(capacity.Quorum.QDevice, Is.EqualTo(QDeviceState.Absent));
            Assert.That(capacity.Quorum.NodeLossBreaksQuorum, Is.False);
            Assert.That(capacity.HaGuestsRunning, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task Capacity_WhenTwoNodesWithoutQDevice_ShouldLoseQuorum()
    {
        await using var setup = await Setup.StartAsync(_Hosts, _Lyon);

        var capacity = await setup.GetAsync<CapacityReportDto>($"/api/datacenters/{setup.Dc.Id}/capacity");

        Assert.Multiple(() =>
        {
            Assert.That(capacity.Verdict, Is.EqualTo(NodeLossVerdict.QuorumLost));
            Assert.That(capacity.SurvivesNodeLoss, Is.False);
            Assert.That(capacity.Quorum.TwoNodesWithoutQDevice, Is.True);
            Assert.That(capacity.Findings, Has.Some.Contains("perdre un nœud fait perdre le quorum"));
        });
    }

    [Test]
    public async Task Updates_ShouldRequireRebootWhenANewerKernelIsInstalled()
    {
        await using var setup = await Setup.StartAsync(_Hosts);

        var updates = await setup.GetAsync<IReadOnlyList<NodeUpdatesDto>>($"/api/datacenters/{setup.Dc.Id}/updates");
        var upgraded = updates.Single(u => u.Node == "pve-node-03");
        var pending = updates.Single(u => u.Node == "pve-node-01");
        Assert.Multiple(() =>
        {
            Assert.That(upgraded.Packages, Is.Empty, "dist-upgrade fait : plus rien en attente…");
            Assert.That(upgraded.RebootRequired, Is.True, "… mais le nouveau noyau ne sert qu'après un redémarrage");
            Assert.That(upgraded.InstalledKernel, Is.EqualTo("6.14.11-2-pve"));
            Assert.That(upgraded.RunningKernel, Is.EqualTo("6.14.8-2-pve"));
            Assert.That(pending.KernelUpdatePending, Is.True);
            Assert.That(pending.RebootRequired, Is.False);
        });
    }

    [Test]
    public async Task RefreshUpdates_WhenTokenLacksSysModify_ShouldExplainTheOptionalPrivilege()
    {
        await using var setup = await Setup.StartAsync(_Hosts, o => o with { DeniedPrivileges = ["Sys.Modify"] });

        var response = await setup.Client.PostAsync($"/api/datacenters/{setup.Dc.Id}/updates/pve-node-01/refresh", null);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        var audit = await setup.GetAsync<AuditPage>($"/api/audit?action={AuditActions.AptRefresh}");

        Assert.Multiple(() =>
        {
            Assert.That(body!.Success, Is.False);
            Assert.That(body.Error!.Message, Does.Contain("Sys.Modify").And.Contain("chaque nuit"));
            Assert.That(body.Error.TechnicalDetails, Does.Contain("Permission check failed"), "réponse de Proxmox gardée dans le détail");
            Assert.That(audit.Items.Any(e => e is { EntityId: "pve-node-01", Success: false }), Is.True);
        });
    }

    [Test]
    public async Task Health_ShouldReportDisksRebootAndGuestsThatWouldNotRestart()
    {
        await using var setup = await Setup.StartAsync(_Hosts);

        var report = await setup.GetAsync<HealthReportDto>("/api/health?refresh=true");
        var titles = report.Findings.Select(f => f.Title).ToList();
        var pinned = report.Findings.Single(f => f.Title.Contains("ne redémarreraient pas seules", StringComparison.Ordinal)
                                                 || f.Title.Contains("ne redémarrerait pas seule", StringComparison.Ordinal));
        var reboot = report.Findings.Single(f => f.Title.StartsWith("pve-node-03 : redémarrage requis", StringComparison.Ordinal));
        Assert.Multiple(() =>
        {
            Assert.That(reboot.Link, Is.EqualTo($"/datacenters/{setup.Dc.Id}/nodes/pve-node-03?tab=updates"), "onglet Mises à jour de la fiche du nœud");
            Assert.That(reboot.Items.Single().Link, Is.EqualTo($"/inventory?dc={setup.Dc.Id}&node=pve-node-03"), "inventaire du nœud en lien secondaire");
            Assert.That(reboot.InventoryLink, Is.Null, "pas de sélection de VM : la pastille n'est pas une VM");
            Assert.That(titles, Has.Some.EqualTo("Pool ZFS zfs-fast de pve-node-01 : DEGRADED"));
            Assert.That(titles, Has.Some.EqualTo("Disque /dev/nvme0n1 de pve-node-02 : 14 % de durée de vie restante"));
            Assert.That(titles, Has.Some.StartsWith("Métadonnées du LVM-thin pve/data de pve-node-03 remplies à"));
            Assert.That(titles, Has.Some.EqualTo("pve-node-03 : redémarrage requis (noyau 6.14.11-2-pve installé, 6.14.8-2-pve en cours)"));
            Assert.That(pinned.Severity, Is.EqualTo(HealthSeverity.Info));
            Assert.That(pinned.Items.Single().Link, Does.EndWith("/vms/100"));
            Assert.That(report.Findings.Where(f => f.Category == "Disques").All(f => f.Severity == HealthSeverity.Warning), Is.True);
            Assert.That(report.Findings.Select(f => f.Category), Has.None.EqualTo("Réplication"));
            Assert.That(titles, Has.None.Contains("QDevice"), "3 nœuds : pas besoin de QDevice");
            Assert.That(report.Skipped.Where(s => !s.Contains("chiffrement", StringComparison.Ordinal)), Has.None.Contains("disques").And.None.Contains("noyau"),
                "SMART, ZFS et noyau lus ; seul le SED (clé SSH absente) peut manquer");
        });
    }

    [Test]
    public async Task Health_WhenTwoNodes_ShouldReportMissingQDeviceAndFailedReplication()
    {
        await using var setup = await Setup.StartAsync(_Hosts, _Lyon);

        var report = await setup.GetAsync<HealthReportDto>("/api/health?refresh=true");
        var replication = report.Findings.Single(f => f.Category == "Réplication");
        Assert.Multiple(() =>
        {
            Assert.That(report.Findings.Single(f => f.Title.Contains("QDevice", StringComparison.Ordinal)).Severity, Is.EqualTo(HealthSeverity.Warning));
            Assert.That(report.Findings.Single(f => f.Title.Contains("QDevice", StringComparison.Ordinal)).Title, Does.Contain("à 2 nœuds sans QDevice"));
            Assert.That(replication.Title, Is.EqualTo("Réplications en échec : 1"));
            Assert.That(replication.Items.Single().Label, Is.EqualTo("lyon-dev-sql-01 (100) → lyon-pve-02"));
            Assert.That(replication.Items.Single().Note, Does.Contain("zfs-fast").And.Contain("jamais"));
        });
    }

    [Test]
    public async Task Health_WhenClusterHasASingleCorosyncLink_ShouldWarn()
    {
        await using var setup = await Setup.StartAsync(_Hosts, o => o with { CorosyncLinks = 1 });

        var report = await setup.GetAsync<HealthReportDto>("/api/health?refresh=true");

        var finding = report.Findings.Single(f => f.Check == "corosync-single-link");
        Assert.Multiple(() =>
        {
            Assert.That(finding.Title, Is.EqualTo("Corosync : un seul lien"));
            Assert.That(finding.Severity, Is.EqualTo(HealthSeverity.Warning));
        });
    }

    [TestCase(2, "")]
    [TestCase(1, "Sys.Audit")]
    public async Task Health_WhenTwoCorosyncLinksOrListUnreadable_ShouldNotWarn(int links, string denied)
    {
        await using var setup = await Setup.StartAsync(_Hosts, o => o with { CorosyncLinks = links, DeniedPrivileges = denied.Length == 0 ? [] : [denied] });

        var report = await setup.GetAsync<HealthReportDto>("/api/health?refresh=true");

        Assert.Multiple(() =>
        {
            Assert.That(report.Findings.Select(f => f.Check), Has.None.EqualTo("corosync-single-link"));
            Assert.That(report.Skipped.Any(s => s.Contains("corosync", StringComparison.Ordinal)), Is.EqualTo(denied.Length > 0), "droit manquant : dit dans les contrôles pas faits, sans point");
        });
    }

    [Test]
    public async Task Console_WhenDatacenterIsRemoved_ShouldCloseAtTheNextCheckWithAMessage()
    {
        // Recheck every second (setting "securite.console.reverification").
        await using var setup = await Setup.StartAsync(_Hosts, settings: new Dictionary<string, string> { [SecuritySettings.ConsoleRightsCheckSeconds.Key] = "1" });
        var response = await setup.Client.PostAsync($"/api/datacenters/{setup.Dc.Id}/guests/100/console", null);
        var ticket = (await response.Content.ReadFromJsonAsync<ApiResponse<ConsoleTicketDto>>(ApiFactory.Json))!.Data!;

        var client = setup.Factory.Server.CreateWebSocketClient();
        client.SubProtocols.Add("binary");
        using var socket = await client.ConnectAsync(new Uri(setup.Factory.Server.BaseAddress, $"api/console/{ticket.SessionId}"), CancellationToken.None);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var buffer = new byte[4096];
        var banner = await socket.ReceiveAsync(buffer, timeout.Token);
        Assert.That(Encoding.ASCII.GetString(buffer, 0, banner.Count), Is.EqualTo("RFB 003.008\n"));

        var deleted = await setup.Client.DeleteAsync($"/api/datacenters/{setup.Dc.Id}");
        Assert.That(deleted.IsSuccessStatusCode, Is.True);

        WebSocketReceiveResult received;
        do
            received = await socket.ReceiveAsync(buffer, timeout.Token);
        while (received.MessageType != WebSocketMessageType.Close);

        Assert.Multiple(() =>
        {
            Assert.That(socket.CloseStatus, Is.EqualTo(WebSocketCloseStatus.PolicyViolation));
            Assert.That(socket.CloseStatusDescription, Is.EqualTo(Messages.N3_Console_DatacenterRemoved));
        });
    }

    /// <summary>Test API plugged into a fake Proxmox (possible variant), with a test datacenter (armed by default).</summary>
    private sealed class Setup : IAsyncDisposable
    {
        private Setup(ApiFactory factory, HttpClient client, DatacenterDto dc) => (Factory, Client, Dc) = (factory, client, dc);

        public ApiFactory Factory { get; }
        public HttpClient Client { get; }
        public DatacenterDto Dc { get; }

        public static async Task<Setup> StartAsync(SharedApiHosts hosts, Func<FakePveOptions, FakePveOptions>? pve = null, IReadOnlyDictionary<string, string>? settings = null)
        {
            var factory = await hosts.GetAsync(settings: settings);
            await factory.InitializeFakePveAsync(pve);
            var client = factory.CreateClient();
            return new Setup(factory, client, await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test));
        }

        public async Task<T> GetAsync<T>(string url)
        {
            var body = await Client.GetFromJsonAsync<ApiResponse<T>>(url, ApiFactory.Json);
            Assert.That(body!.Success, Is.True, body.Error?.Message);
            return body.Data!;
        }

        public Task<ToolPreviewDto> PreviewAsync(string tool, string? choice = null, bool option = false) =>
            GetAsync<ToolPreviewDto>($"/api/datacenters/{Dc.Id}/tools/{tool}/preview?option={option}" + (choice is null ? "" : $"&choice={Uri.EscapeDataString(choice)}"));

        public async Task<JobDto> ApplyAsync(string tool, ToolApplyRequest request)
        {
            var response = await Client.PostAsJsonAsync($"/api/datacenters/{Dc.Id}/tools/{tool}/apply", request);
            var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
            Assert.That(body!.Success, Is.True, body.Error?.Message);
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < deadline)
            {
                var job = await GetAsync<JobDto>($"/api/jobs/{body.Data!.Id}");
                if (job.IsFinished)
                    return job;
                await Task.Delay(150);
            }

            Assert.Fail("Le job n'est pas terminé à temps");
            throw new InvalidOperationException("inaccessible");
        }

        public async Task<TaskDto> WaitForTaskAsync(string upid)
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < deadline)
            {
                var task = (await GetAsync<IReadOnlyList<TaskDto>>("/api/tasks/tracked")).FirstOrDefault(t => t.Upid == upid);
                if (task is { IsFinished: true })
                    return task;
                await Task.Delay(100);
            }

            Assert.Fail($"La tâche {upid} n'est pas terminée à temps");
            throw new InvalidOperationException("inaccessible");
        }

        public ValueTask DisposeAsync()
        {
            Client.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
