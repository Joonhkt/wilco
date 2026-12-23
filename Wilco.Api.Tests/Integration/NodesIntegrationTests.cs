using System.Net;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Settings;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Datacenters and hosts, against the fake Proxmox (3 nodes, Ceph): list of datacenters with their nodes, page of a node (status,
///     charts, network, services, disks, tasks), clear refusals (unknown node, invalid name or period), fallback URL.
/// </summary>
[TestFixture]
public sealed class NodesIntegrationTests
{
    private const string Live = "http://fake-pve.test:8006";
    private const string Dead = "http://dead-pve.test:8006";

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    // Read-only: one fake cluster for the whole class (the tests that change a setting restore it).
    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task List_ShouldGiveEachDatacenterWithItsNodesVersionsRebootAndUpdates()
    {
        var list = await GetAsync<IReadOnlyList<DatacenterNodesDto>>("/api/nodes?refresh=true");
        var dc = list.Single(d => d.Datacenter.Id == _Datacenter.Id);
        var nodes = dc.Nodes.ToDictionary(n => n.Summary.Name);

        Assert.Multiple(() =>
        {
            Assert.That(dc.Health.Reachable, Is.True, dc.Health.Error?.Message);
            Assert.That((dc.Health.ClusterName, dc.Health.Quorate), Is.EqualTo(("pve-test", (bool?)true)));
            Assert.That(dc.Version, Is.EqualTo("9.0.10"));
            Assert.That((dc.Totals.NodesOnline, dc.Totals.NodesTotal), Is.EqualTo((3, 3)));
            Assert.That(dc.Totals.GuestsTotal, Is.EqualTo(18), "templates exclus");
            Assert.That(dc.Ceph, Is.Not.Null);
            Assert.That((dc.Ceph!.Installed, dc.Ceph.Health), Is.EqualTo((true, "HEALTH_WARN")));
            Assert.That(dc.Ha.MasterNode, Is.EqualTo("pve-node-01"));
            Assert.That(dc.FactsReadAt, Is.Not.Null);
            Assert.That(dc.Datacenter.Arming.ArmedByDefault, Is.True, "datacenter de test");

            Assert.That(nodes.Keys, Is.EquivalentTo(new[] { "pve-node-01", "pve-node-02", "pve-node-03" }));
            Assert.That(nodes["pve-node-01"].Summary.Ip, Is.EqualTo("10.0.100.11"));
            Assert.That((nodes["pve-node-01"].PveVersion, nodes["pve-node-03"].PveVersion), Is.EqualTo(("9.0.10", "9.0.11")), "version seule, sans « pve-manager/ »");
            Assert.That((nodes["pve-node-01"].PendingUpdates, nodes["pve-node-01"].KernelUpdatePending), Is.EqualTo(((int?)4, true)));
            Assert.That(nodes["pve-node-03"].PendingUpdates, Is.Zero);
            Assert.That((nodes["pve-node-03"].RebootRequired, nodes["pve-node-03"].InstalledKernel), Is.EqualTo((true, "6.14.11-2-pve")),
                "mis à jour, nouveau noyau installé mais pas en service");
            Assert.That(nodes["pve-node-01"].RebootRequired, Is.False);
            Assert.That(nodes["pve-node-01"].Templates, Is.EqualTo(7), "5 Windows, 2 cloud-init");
            Assert.That((nodes["pve-node-01"].LrmState, nodes["pve-node-02"].LrmState), Is.EqualTo(("idle", "active")));
            Assert.That(nodes["pve-node-01"].HaMaster, Is.True);
            Assert.That(nodes.Values.Select(n => n.FactsError), Has.All.Null);
        });
    }

    /// <summary>Datacenters page (several seconds to build): reopened, it answers from the snapshot, Ceph and the caller's arming included.</summary>
    [Test]
    public async Task List_WhenOpenedAgain_ShouldAnswerFromTheSnapshotInUnder100Ms()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await GetAsync<IReadOnlyList<DatacenterNodesDto>>("/api/nodes");
        var first = clock.Elapsed;
        var again = new List<TimeSpan>();
        IReadOnlyList<DatacenterNodesDto> list = [];
        for (var i = 0; i < 3; i++)
        {
            clock.Restart();
            list = await GetAsync<IReadOnlyList<DatacenterNodesDto>>("/api/nodes");
            again.Add(clock.Elapsed);
        }

        TestContext.Out.WriteLine($"Datacenters : première ouverture {first.TotalMilliseconds:F0} ms, suivantes {string.Join(" / ", again.Select(t => t.TotalMilliseconds.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)))} ms");
        var dc = list.Single(d => d.Datacenter.Id == _Datacenter.Id);
        Assert.Multiple(() =>
        {
            Assert.That(again.Min(), Is.LessThan(TimeSpan.FromMilliseconds(100)));
            Assert.That((dc.Health.Reachable, dc.Nodes.Count, dc.Ceph?.Installed), Is.EqualTo((true, 3, (bool?)true)));
            Assert.That(dc.Datacenter.Arming.ArmedByDefault, Is.True, "datacenter de l'appelant posé sur l'instantané");
        });
    }

    [Test]
    public async Task Datacenter_ShouldGiveTheSameNodesAsTheList()
    {
        var dc = await GetAsync<DatacenterNodesDto>($"/api/datacenters/{_Datacenter.Id}/nodes");

        Assert.Multiple(() =>
        {
            Assert.That(dc.Datacenter.Name, Is.EqualTo(_Datacenter.Name));
            Assert.That(dc.Nodes.Select(n => n.Summary.Name), Is.EqualTo(new[] { "pve-node-01", "pve-node-02", "pve-node-03" }));
        });
    }

    [Test]
    public async Task Node_ShouldGiveDetailedStatusVersionsUpdatesSubscriptionCertificatesAndGuests()
    {
        var detail = await GetAsync<NodeDetailDto>($"/api/datacenters/{_Datacenter.Id}/nodes/pve-node-01");
        var status = detail.Status!;

        Assert.Multiple(() =>
        {
            Assert.That(detail.StatusError, Is.Null);
            Assert.That(status.CpuModel, Is.EqualTo("AMD EPYC 7313P 16-Core Processor"));
            Assert.That((status.Sockets, status.Cores, status.Threads), Is.EqualTo((1, 16, 32)));
            Assert.That(status.LoadAverage, Has.Count.EqualTo(3));
            Assert.That(status.MemTotal, Is.EqualTo(64L << 30));
            Assert.That(status.MemUsed, Is.GreaterThan(0).And.LessThan(status.MemTotal));
            Assert.That((status.SwapTotal, status.RootTotal), Is.EqualTo((8L << 30, 100L << 30)));
            Assert.That(status.BootMode, Is.EqualTo("EFI (Secure Boot)"));
            Assert.That(status.UptimeSeconds, Is.GreaterThan(30 * 86400), "uptime réel du nœud");
            Assert.That((detail.Node.PveVersion, detail.Node.RunningKernel), Is.EqualTo(("9.0.10", "6.14.8-2-pve")));
            Assert.That(detail.Updates.Select(u => u.Package), Does.Contain("proxmox-kernel-6.14.11-2-pve-signed"));
            Assert.That(detail.Node.KernelUpdatePending, Is.True);
            Assert.That((detail.Subscription?.Status, detail.Subscription?.Level), Is.EqualTo(("active", "Community")));
            Assert.That(detail.Certificates[0].Filename, Is.EqualTo("pve-ssl.pem"));
            Assert.That(detail.Certificates[0].Served, Is.True);
            Assert.That(detail.Certificates.Select(c => c.Severity), Has.All.Null);
            Assert.That(detail.Guests, Is.Not.Empty);
            Assert.That(detail.Guests, Has.All.Matches<GuestSummary>(g => g is not null && g.Node == "pve-node-01"));
            Assert.That(detail.Storages, Has.All.Matches<StorageSummary>(s => s is not null && s.Node == "pve-node-01"));
            Assert.That(detail.Storages.Select(s => s.Storage), Does.Contain("zfs-fast"));
            Assert.That(detail.ClusterNodes, Is.EqualTo(new[] { "pve-node-01", "pve-node-02", "pve-node-03" }));
            Assert.That(detail.Datacenter.ActiveUrl, Is.EqualTo(Live));
        });
    }

    [Test]
    public async Task Node_ShouldNeverReturnTheSubscriptionKey()
    {
        var raw = await _Client.GetStringAsync($"/api/datacenters/{_Datacenter.Id}/nodes/pve-node-02");

        Assert.Multiple(() =>
        {
            Assert.That(raw, Does.Contain("Community"));
            Assert.That(raw, Does.Not.Contain(FakePveState.FakeSubscriptionKey));
        });
    }

    [Test]
    public async Task Node_WhenCertificateExpiresSoon_ShouldFlagItWithTheThresholdsOfTheSettings()
    {
        var before = await GetAsync<NodeDetailDto>($"/api/datacenters/{_Datacenter.Id}/nodes/pve-node-03");
        // Thresholds of the Health page, the same for the node page: critical never above warning (refused on save).
        await PutSettingAsync(HealthSettings.CertificateWarningDays.Key, "10");
        await PutSettingAsync(HealthSettings.CertificateCriticalDays.Key, "5");
        try
        {
            var after = await GetAsync<NodeDetailDto>($"/api/datacenters/{_Datacenter.Id}/nodes/pve-node-03");

            Assert.Multiple(() =>
            {
                Assert.That(before.Certificates.Single(c => c.Served).Severity, Is.EqualTo(HealthSeverity.Warning), "expire dans 12 jours");
                Assert.That(after.Certificates.Single(c => c.Served).Severity, Is.Null, "avertissement de la Santé abaissé à 10 jours, critique à 5");
                Assert.That(before.Node.RebootRequired, Is.True);
            });
        }
        finally
        {
            await _Client.DeleteAsync($"/api/settings/{HealthSettings.CertificateWarningDays.Key}");
            await _Client.DeleteAsync($"/api/settings/{HealthSettings.CertificateCriticalDays.Key}");
        }
    }

    [Test]
    public async Task Rrd_ShouldGiveCpuIoWaitLoadMemoryNetworkAndRootDisk()
    {
        var points = await GetAsync<IReadOnlyList<NodeRrdPointDto>>($"/api/datacenters/{_Datacenter.Id}/nodes/pve-node-01/rrd?timeframe=day");

        Assert.Multiple(() =>
        {
            Assert.That(points, Has.Count.EqualTo(70));
            Assert.That(points.Select(p => p.Time), Is.Ordered);
            Assert.That(points, Has.All.Matches<NodeRrdPointDto>(p => p is not null && p.Cpu is >= 0 and <= 1 && p.IoWait is not null && p.LoadAverage is not null));
            Assert.That(points, Has.All.Matches<NodeRrdPointDto>(p => p is not null && p.MemUsed > 0 && p.MemTotal == 64L << 30 && p.NetIn > 0 && p.NetOut > 0));
            Assert.That(points, Has.All.Matches<NodeRrdPointDto>(p => p is not null && p.RootTotal == 100L << 30 && p.SwapTotal == 8L << 30));
        });
    }

    [Test]
    public async Task Network_ShouldGiveBridgesBondsVlansAndCards()
    {
        var interfaces = await GetAsync<IReadOnlyList<NodeInterfaceDto>>($"/api/datacenters/{_Datacenter.Id}/nodes/pve-node-02/network");
        var byName = interfaces.ToDictionary(i => i.Name);

        Assert.Multiple(() =>
        {
            Assert.That(interfaces.Select(i => i.Name), Is.EqualTo(new[] { "vmbr0", "vmbr1", "bond0", "vmbr0.20", "eno1", "eno2", "eno3", "eno4", "vnet20", "vnet30" }));
            Assert.That((byName["vmbr0"].Cidr, byName["vmbr0"].Gateway, byName["vmbr0"].VlanAware), Is.EqualTo(("10.0.100.12/24", "10.0.100.1", true)));
            Assert.That(byName["vmbr0"].BridgePorts, Is.EqualTo(new[] { "bond0" }));
            Assert.That(byName["bond0"].Slaves, Is.EqualTo(new[] { "eno1", "eno2" }));
            Assert.That(byName["bond0"].BondMode, Is.EqualTo("802.3ad"));
            Assert.That((byName["vmbr0.20"].VlanId, byName["vmbr0.20"].VlanRawDevice), Is.EqualTo(((int?)20, "vmbr0")));
            Assert.That(byName["vmbr1"].Mtu, Is.EqualTo(9000));
            Assert.That((byName["eno4"].Active, byName["eno4"].Exists), Is.EqualTo((false, (bool?)true)), "carte libre, débranchée");
        });
    }

    [Test]
    public async Task Services_ShouldFlagTheStoppedServiceAndGiveTheLocalHaAgent()
    {
        var second = await GetAsync<NodeServicesDto>($"/api/datacenters/{_Datacenter.Id}/nodes/pve-node-02/services");
        var first = await GetAsync<NodeServicesDto>($"/api/datacenters/{_Datacenter.Id}/nodes/pve-node-01/services");

        Assert.Multiple(() =>
        {
            Assert.That(second.Services.Select(s => s.Name).Take(3), Is.EqualTo(new[] { "pve-cluster", "corosync", "pveproxy" }), "services de Proxmox d'abord");
            Assert.That(second.Services.Where(s => s.Severity is not null).Select(s => (s.Name, s.Severity)),
                Is.EqualTo(new[] { ("chrony", (HealthSeverity?)HealthSeverity.Warning) }));
            Assert.That(first.Services.Where(s => s.Severity is not null), Is.Empty, "systemd-timesyncd et syslog absents : normal");
            Assert.That((second.LrmState, second.HaMaster, second.Clustered), Is.EqualTo(("active", false, true)));
            Assert.That((first.LrmState, first.HaMaster), Is.EqualTo(("idle", true)));
        });
    }

    [Test]
    public async Task Disks_ShouldGivePhysicalDisksZfsLvmThinAndCephOfTheNode()
    {
        var first = await GetAsync<NodeDisksDto>($"/api/datacenters/{_Datacenter.Id}/nodes/pve-node-01/disks");
        var second = await GetAsync<NodeDisksDto>($"/api/datacenters/{_Datacenter.Id}/nodes/pve-node-02/disks");
        var third = await GetAsync<NodeDisksDto>($"/api/datacenters/{_Datacenter.Id}/nodes/pve-node-03/disks");

        Assert.Multiple(() =>
        {
            Assert.That((first.DisksError, first.ZfsError, first.ThinError, first.CephError), Is.EqualTo(((string?)null, (string?)null, (string?)null, (string?)null)));
            Assert.That(first.Disks.Select(d => d.DevPath), Is.EqualTo(new[]
            {
                "/dev/nvme0n1", "/dev/nvme1n1", "/dev/nvme2n1", "/dev/nvme3n1", "/dev/nvme4n1", "/dev/sda", "/dev/sdb", "/dev/sde", "/dev/sdf"
            }), "système, LVM, les 4 NVMe des OSD et le miroir de zfs-fast");
            Assert.That(first.Disks.Single(d => d.DevPath == "/dev/sda").Size, Is.EqualTo(480L << 30));
            Assert.That(first.Disks.Single(d => d.DevPath == "/dev/sda").Used, Is.EqualTo("ZFS"));
            Assert.That(first.ZfsPools.Single(p => p.Name == "zfs-fast").Severity, Is.EqualTo(HealthSeverity.Warning), "pool dégradé");
            Assert.That(second.Disks.Single(d => d.DevPath == "/dev/nvme0n1").Severity, Is.EqualTo(HealthSeverity.Warning), "NVMe usé (14 % restant)");
            Assert.That(third.ThinPools.Single().Severity, Is.EqualTo(HealthSeverity.Warning), "métadonnées LVM-thin à 82 %");
            Assert.That(third.ThinPools.Single().Name, Is.EqualTo("pve/data"));

            Assert.That(first.CephInstalled, Is.True);
            Assert.That(first.Osds, Has.Count.EqualTo(4));
            Assert.That(first.Osds, Has.All.Matches<CephOsdDto>(o => o is not null && o.Host == "pve-node-01"));
            Assert.That(first.Monitor?.InQuorum, Is.True);
            Assert.That((first.ManagerRole, second.ManagerRole), Is.EqualTo(("actif", "en attente")));
        });
    }

    [Test]
    public async Task Tasks_ShouldGiveRecentTasksOfTheNodeWithinTheLimitOfTheSettings()
    {
        var tasks = await GetAsync<IReadOnlyList<TaskDto>>($"/api/datacenters/{_Datacenter.Id}/nodes/pve-node-01/tasks");
        await PutSettingAsync(NoeudsSettings.NodeTaskCount.Key, "5");
        try
        {
            var limited = await GetAsync<IReadOnlyList<TaskDto>>($"/api/datacenters/{_Datacenter.Id}/nodes/pve-node-01/tasks");

            Assert.Multiple(() =>
            {
                Assert.That(tasks.Select(t => t.Type), Does.Contain("vzdump"), "sauvegarde en échec de la démo");
                Assert.That(tasks, Has.All.Matches<TaskDto>(t => t is not null && t.Node == "pve-node-01" && t.DatacenterId == _Datacenter.Id));
                Assert.That(limited, Has.Count.LessThanOrEqualTo(5));
            });
        }
        finally
        {
            await _Client.DeleteAsync($"/api/settings/{NoeudsSettings.NodeTaskCount.Key}");
        }
    }

    [Test]
    public async Task Node_WhenUnknown_ShouldAnswer404WithAClearMessage()
    {
        var (status, error) = await GetErrorAsync($"/api/datacenters/{_Datacenter.Id}/nodes/pve-node-09");

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(error?.Code, Is.EqualTo(ApiErrorCodes.NotFound));
            Assert.That(error?.Message, Does.Contain("pve-node-09").And.Contain(_Datacenter.Name));
        });
    }

    [TestCase("/nodes/pve-node-09/network")]
    [TestCase("/nodes/pve-node-09/services")]
    [TestCase("/nodes/pve-node-09/disks")]
    [TestCase("/nodes/pve-node-09/rrd")]
    [TestCase("/nodes/pve-node-09/tasks")]
    public async Task Parts_WhenNodeUnknown_ShouldAnswer404(string path) =>
        Assert.That((await GetErrorAsync($"/api/datacenters/{_Datacenter.Id}{path}")).Status, Is.EqualTo(HttpStatusCode.NotFound));

    [Test]
    public async Task Node_WhenNameInvalidOrPeriodUnknown_ShouldAnswer400()
    {
        var (badName, nameError) = await GetErrorAsync($"/api/datacenters/{_Datacenter.Id}/nodes/pve_node");
        var (badPeriod, periodError) = await GetErrorAsync($"/api/datacenters/{_Datacenter.Id}/nodes/pve-node-01/rrd?timeframe=decade");

        Assert.Multiple(() =>
        {
            Assert.That((badName, nameError?.Code), Is.EqualTo((HttpStatusCode.BadRequest, ApiErrorCodes.ValidationError)));
            Assert.That((badPeriod, periodError?.Code), Is.EqualTo((HttpStatusCode.BadRequest, ApiErrorCodes.ValidationError)));
        });
    }

    [Test]
    public async Task Node_WhenDatacenterUnknown_ShouldAnswer404() =>
        Assert.That((await GetErrorAsync("/api/datacenters/inconnu/nodes/pve-node-01")).Status, Is.EqualTo(HttpStatusCode.NotFound));

    [Test]
    public async Task Node_WhenTheDatacenterHasItsOwnRamThreshold_ShouldMarkTheRamAtIt()
    {
        var response = await _Client.PostAsJsonAsync("/api/datacenters",
            ApiFactory.FakeDatacenter("DC " + Guid.NewGuid().ToString("N")[..6], DatacenterProtection.Test) with
            {
                ApiUrl = Live, HealthThresholds = new HealthThresholdsDto { RamWarningPercent = 60, RamCriticalPercent = 90 }
            });
        var dc = (await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!;

        var detail = await GetAsync<NodeDetailDto>($"/api/datacenters/{dc.Id}/nodes/pve-node-01");

        Assert.That(detail.Marks.RamPercent, Is.EqualTo(60), "même seuil que la Santé et les placements de ce datacenter");
    }

    [Test]
    public async Task Capacity_WhenTheDatacenterRamThresholdChanges_ShouldNotServeTheReadMadeWithTheOldOne()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var before = await GetAsync<CapacityReportDto>($"/api/datacenters/{dc.Id}/capacity");
        var save = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}", ApiFactory.FakeDatacenter(dc.Name, DatacenterProtection.Test) with
        {
            TokenSecret = null, HealthThresholds = new HealthThresholdsDto { RamWarningPercent = 60, RamCriticalPercent = 90 }
        });
        var after = await GetAsync<CapacityReportDto>($"/api/datacenters/{dc.Id}/capacity");

        Assert.Multiple(() =>
        {
            Assert.That(save.IsSuccessStatusCode, Is.True);
            Assert.That(before.ReservePercent, Is.Not.EqualTo(40), "seuil des Paramètres au départ");
            Assert.That(after.ReservePercent, Is.EqualTo(40), "réserve au-delà du nouvel avertissement (60 %)");
        });
    }

    [Test]
    public async Task Links_WhenMainUrlDown_ShouldUseTheActiveFallbackUrl()
    {
        var response = await _Client.PostAsJsonAsync("/api/datacenters",
            ApiFactory.FakeDatacenter("DC " + Guid.NewGuid().ToString("N")[..6], DatacenterProtection.Test) with { ApiUrl = Dead, FallbackUrls = [Live] });
        var dc = (await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!;

        var detail = await GetAsync<NodeDetailDto>($"/api/datacenters/{dc.Id}/nodes/pve-node-01");
        var guest = await GetAsync<GuestDetailDto>($"/api/datacenters/{dc.Id}/guests/100");
        var list = await GetAsync<IReadOnlyList<DatacenterNodesDto>>("/api/nodes");

        Assert.Multiple(() =>
        {
            Assert.That(detail.Datacenter.ActiveUrl, Is.EqualTo(Live));
            Assert.That(guest.ConsoleUrl, Does.StartWith(Live + "/?console=kvm"), "console web sur l'URL qui répond");
            Assert.That(list.Single(d => d.Datacenter.Id == dc.Id).Datacenter.ActiveUrl, Is.EqualTo(Live));
        });
    }

    [Test]
    public async Task Node_WhenTokenLacksAPrivilege_ShouldShowTheRestAndSayWhatIsUnreadable()
    {
        // Token without Sys.Audit: as on a real Proxmox, state, updates, certificates and subscription of the node are refused (403); the
        // page is displayed anyway (node read from the inventory), each unreadable part says why.
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(o => o with { DeniedPrivileges = ["Sys.Audit"] });
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);

        var body = await client.GetFromJsonAsync<ApiResponse<NodeDetailDto>>($"/api/datacenters/{dc.Id}/nodes/pve-node-01", ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(body?.Success, Is.True, body?.Error?.Message);
            Assert.That(body!.Data!.Node.Summary.Name, Is.EqualTo("pve-node-01"));
            Assert.That(body.Data.Subscription, Is.Null);
            Assert.That(new[] { body.Data.SubscriptionError, body.Data.StatusError, body.Data.CertificatesError, body.Data.UpdatesError },
                Has.All.Contains("Sys.Audit"));
            Assert.That(body.Data.Status, Is.Null);
            Assert.That(body.Data.Certificates, Is.Empty);
        });
    }

    [Test]
    public async Task Nodes_WhenLaboProfileOnly_ShouldBeForbidden()
    {
        await using var labo = new ApiFactory(roles: UserRoles.WilcoLabo, settings: new Dictionary<string, string>
        {
            ["ConnectionStrings:Wilco"] = _Factory.ConnectionString, ["Authentication:DevUser"] = "dev@example.com"
        });
        using var client = labo.CreateClient();
        var node = $"/api/datacenters/{_Datacenter.Id}/nodes/pve-node-01";

        var statuses = new List<HttpStatusCode>();
        foreach (var url in new[] { "/api/nodes", $"/api/datacenters/{_Datacenter.Id}/nodes", node, $"{node}/rrd", $"{node}/network", $"{node}/disks",
                     $"{node}/services", $"{node}/tasks" })
            statuses.Add((await client.GetAsync(url)).StatusCode);

        Assert.That(statuses, Has.All.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task Nodes_WhenAdminViewsAsSomeone_ShouldApplyTheirRightsReadOnly()
    {
        var infra = await CreateUserAsync(Profiles.AdminInfra, ScopeType.All);
        var developer = await CreateUserAsync(Profiles.Developpeur, ScopeType.Labo);

        var asInfra = await SendAsAsync(infra, HttpMethod.Get, $"/api/datacenters/{_Datacenter.Id}/nodes/pve-node-01");
        var asDeveloper = await SendAsAsync(developer, HttpMethod.Get, "/api/nodes");
        // The actions of a node page (starting, stopping a VM) stay refused in "view as", even with the person's rights.
        var power = await SendAsAsync(infra, HttpMethod.Post, $"/api/datacenters/{_Datacenter.Id}/guests/100/power",
            new PowerRequest { Action = PowerAction.Start });

        Assert.Multiple(() =>
        {
            Assert.That(asInfra, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(asDeveloper, Is.EqualTo(HttpStatusCode.Forbidden), "profil labo seul : pas d'infrastructure");
            Assert.That(power, Is.EqualTo(HttpStatusCode.Forbidden), "lecture seule");
        });
    }

    /// <summary>Account from the Permissions page with a profile; "view as" shows the rights that will apply.</summary>
    private async Task<string> CreateUserAsync(string profile, ScopeType scope)
    {
        var login = "noeuds." + Guid.NewGuid().ToString("N")[..8];
        var created = await (await _Client.PostAsJsonAsync("/api/rights/users", new UserUpsertRequest { Login = login, DisplayName = login }))
            .Content.ReadFromJsonAsync<ApiResponse<TemporaryPasswordDto>>(ApiFactory.Json);
        Assert.That(created?.Success, Is.True, created?.Error?.Message);
        var grant = await _Client.PostAsJsonAsync("/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = created!.Data!.User.Id, Profile = profile, ScopeType = scope
        });
        Assert.That(grant.IsSuccessStatusCode, Is.True, await grant.Content.ReadAsStringAsync());
        return created.Data.User.Id;
    }

    private async Task<HttpStatusCode> SendAsAsync(string userId, HttpMethod method, string url, object? payload = null)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Add("X-Wilco-View-As", "user:" + userId);
        if (payload is not null)
            request.Content = JsonContent.Create(payload);
        return (await _Client.SendAsync(request)).StatusCode;
    }

    private async Task PutSettingAsync(string key, string value)
    {
        var response = await _Client.PutAsJsonAsync($"/api/settings/{key}", new SettingUpdateRequest { Value = value });
        Assert.That(response.IsSuccessStatusCode, Is.True, await response.Content.ReadAsStringAsync());
    }

    private async Task<T> GetAsync<T>(string url)
    {
        var response = await _Client.GetAsync(url);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, $"{url} : {body?.Error?.Message} {body?.Error?.TechnicalDetails}");
        return body!.Data!;
    }

    private async Task<(HttpStatusCode Status, ErrorDetail? Error)> GetErrorAsync(string url)
    {
        var response = await _Client.GetAsync(url);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json);
        return (response.StatusCode, body?.Error);
    }
}
