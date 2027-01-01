using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Mcp;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Load report: one block per datacenter read, rights, errors; controller: rights and ApiResponse.</summary>
[TestFixture]
public sealed class LoadReportServiceTests
{
    private sealed class ParisTime : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "Romance Standard Time" : "Europe/Paris");
    }

    /// <summary>The shared analysis (internal: no substitute possible); keeps the calls received and can fail for one datacenter.</summary>
    private sealed class FakeAnalysis : ILoadAnalysisService
    {
        public List<(string Datacenter, string? Node, string Timeframe, string Cf, double Saturation)> Calls { get; } = [];
        public HashSet<string> Failing { get; } = [];

        /// <summary>Current inventory (null: none, the snapshot is served as is); also the one read with the histories.</summary>
        public DashboardDto? Dashboard { get; set; }

        /// <summary>Rights of the current caller (null: those of the test): several people on the same service, hence the same
        /// snapshot.</summary>
        public AccessScope? Caller { get; set; }

        public Task<LoadAnalysis> AnalyzeAsync(string datacenterId, string? node, string timeframe, string cf, double saturation, int maxGuests, TimeZoneInfo zone,
            CancellationToken ct)
        {
            Calls.Add((datacenterId, node, timeframe, cf, saturation));
            return Failing.Contains(datacenterId) ? throw ApiException.NotFound("injoignable") : Task.FromResult(Analysis(Dashboard));
        }

        public Task<IReadOnlyList<RrdRow>> ReadAsync(DatacenterRecord record, string path, string timeframe, string cf, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<RrdRow>?> TryReadAsync(DatacenterRecord record, string path, string timeframe, string cf, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<RrdRow>?>(null);

        public Task<double?> TryReadKsmAsync(DatacenterRecord record, string node, CancellationToken ct) => Task.FromResult<double?>(node == "pve1" ? 1024 : null);

        public Task<List<(GuestSummary Guest, IReadOnlyList<RrdRow>? Rows)>> ReadGuestsAsync(DatacenterRecord record, IEnumerable<GuestSummary> guests, string timeframe,
            string cf, CancellationToken ct) => throw new NotSupportedException();
    }

    private static DatacenterRecord Dc(string id, string name) => new() { Id = id, Name = name, ApiUrl = "https://" + id + ":8006", TokenId = "t@pve!x", TokenSecret = "SECRET-" + id };

    private static LoadAnalysis Analysis(DashboardDto? dashboard = null)
    {
        var rows = new[] { new RrdRow(0, new Dictionary<string, double> { ["cpu"] = 0.5, ["maxcpu"] = 4 }), new RrdRow(60, new Dictionary<string, double> { ["cpu"] = 0.25, ["maxcpu"] = 4 }) };
        var guest = new PeakGuest(101, "web", "pve1", 2, 1L << 30, rows, "running");
        var nodes = new[] { new PeakNode("pve1", rows) };
        return new LoadAnalysis(LoadAnalysisRules.Peaks(nodes, [guest], 0.95, TimeZoneInfo.Utc), 1, 0, 1, nodes, [guest], dashboard?.Nodes ?? [], dashboard?.Guests ?? []);
    }

    private static (LoadReportService Service, FakeAnalysis Analysis) Create(AccessScope scope, params DatacenterRecord[] datacenters)
    {
        var (service, analysis, _) = CreateWithSpecs(scope, datacenters);
        return (service, analysis);
    }

    private static (LoadReportService Service, FakeAnalysis Analysis, INodeSpecsCache Specs) CreateWithSpecs(AccessScope scope, params DatacenterRecord[] datacenters)
    {
        var analysis = new FakeAnalysis();
        var repository = Substitute.For<IDatacenterRepository>();
        repository.GetAllAsync(Arg.Any<CancellationToken>()).Returns(datacenters);
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetDatacenterAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(ci => datacenters.First(d => d.Id == ci.Arg<string>()));
        inventory.GetDashboardAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(_ => analysis.Dashboard!);
        inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>())
            .Returns(ci => (IReadOnlyList<GuestSummary>)[.. analysis.Dashboard?.Guests.Where(g => g.DatacenterId == ci.Arg<DatacenterRecord>().Id) ?? []]);
        var access = Substitute.For<IAccessContext>();
        access.Scope(Capabilities.Infrastructure).Returns(_ => analysis.Caller ?? scope);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(ci => ci.Arg<SettingDefinition>() == ChargeSettings.RamAboveAllocated ? 105 : 95);
        var ceph = Substitute.For<ICephService>();
        ceph.GetOverviewAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(ci => new CephOverviewDto
        {
            Datacenter = new DatacenterRef(ci.Arg<string>(), "x", DatacenterProtection.Test), Installed = false
        });
        ceph.GetOverviewAsync("ceph-down", Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns<Task<CephOverviewDto>>(_ => throw ApiException.InvalidState("got timeout"));
        var specs = Substitute.For<INodeSpecsCache>();
        specs.GetKsmAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Func<Task<double?>>>()).Returns(ci => ci.Arg<Func<Task<double?>>>()());
        specs.GetAsync("a", "pve1", Arg.Any<CancellationToken>()).Returns(new NodeHardwareSpecs { Ram = new NodeRamSpecs { TotalBytes = 1, Type = "DDR4" } });
        specs.GetAsync("b", "pve1", Arg.Any<CancellationToken>()).Returns<Task<NodeHardwareSpecs>>(_ => throw new InvalidOperationException("carte injoignable"));
        var plans = Substitute.For<ILoadCapacityPlanStore>();
        plans.ApplyAsync(Arg.Any<LoadReportDto>(), Arg.Any<CancellationToken>()).Returns(ci => ci.Arg<LoadReportDto>());
        return (new LoadReportService(analysis, inventory, repository, ceph, specs, new CephLatencyCache(settings), access, settings, new ParisTime(),
            NullLogger<LoadReportService>.Instance, plans, new LoadReportProgressStore(TimeProvider.System)), analysis, specs);
    }

    private static AccessScope Only(params string[] datacenterIds) =>
        AccessScope.Of(datacenterIds.Select(d => new AccessGrant(Capabilities.Infrastructure, ScopeType.Datacenter, d, null)), Capabilities.Infrastructure);

    [Test]
    public async Task GetAsync_WhenTheNodeIsUnknown_ShouldRefuseWithoutReadingTheDatacenter()
    {
        var (service, analysis) = Create(AccessScope.Everything, Dc("a", "Alpha"));
        analysis.Dashboard = new DashboardDto { Nodes = [new NodeSummary { Name = "pve1", DatacenterId = "a", DatacenterName = "Alpha" }] };

        await Assert.ThatAsync(() => service.GetAsync("a", "inconnu", "week", "AVERAGE", false, CancellationToken.None), Throws.InstanceOf<ApiException>());

        Assert.That(analysis.Calls, Is.Empty);
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("ExportAsync_WhenTheDatacenterHasASecret_ShouldNotWriteItInTheZip", ExportAsync_WhenTheDatacenterHasASecret_ShouldNotWriteItInTheZip),
            ("GetAsync_WhenAllDatacentersAreRead_ShouldGiveOneBlockEachAndNeverSumThem", GetAsync_WhenAllDatacentersAreRead_ShouldGiveOneBlockEachAndNeverSumThem),
            ("GetAsync_WhenProxmoxFailsForOneDatacenter_ShouldKeepTheOthersAndNameTheError", GetAsync_WhenProxmoxFailsForOneDatacenter_ShouldKeepTheOthersAndNameTheError),
            ("Controller_ShouldRequireInventoryReadersAndAnswerWithApiResponse", () => { Controller_ShouldRequireInventoryReadersAndAnswerWithApiResponse(); return Task.CompletedTask; }),
            ("GetAsync_WhenCephCannotBeRead_ShouldSayItIsUnreadableWithTheReasonNotThatThereIsNoCeph", GetAsync_WhenCephCannotBeRead_ShouldSayItIsUnreadableWithTheReasonNotThatThereIsNoCeph),
            ("GetAsync_WhenTheCallerReadsOneDatacenterOnly_ShouldLeaveTheOthersOut", GetAsync_WhenTheCallerReadsOneDatacenterOnly_ShouldLeaveTheOthersOut),
            ("GetAsync_WhenRefreshing_ShouldForgetTheHardwareCacheBeforeReading", GetAsync_WhenRefreshing_ShouldForgetTheHardwareCacheBeforeReading),
            ("GetAsync_WhenTheDatacenterIsNotReadByTheCaller_ShouldBeNotFound", GetAsync_WhenTheDatacenterIsNotReadByTheCaller_ShouldBeNotFound),
            ("GetAsync_WhenNotRefreshing_ShouldKeepTheHardwareCache", GetAsync_WhenNotRefreshing_ShouldKeepTheHardwareCache),
            ("GetAsync_WhenOpenedAgainOrAVmIsResizedThroughWilco_ShouldServeTheSnapshotWithTheInventoryOfNow",
                GetAsync_WhenOpenedAgainOrAVmIsResizedThroughWilco_ShouldServeTheSnapshotWithTheInventoryOfNow),
            ("GetAsync_WhenTheCallerSeesAPoolOrVmsOnly_ShouldServeHisVmsAndNeverTheNodesOrAnotherVm",
                GetAsync_WhenTheCallerSeesAPoolOrVmsOnly_ShouldServeHisVmsAndNeverTheNodesOrAnotherVm),
            ("GetAsync_WhenTheDatacenterIsRenamedAfterTheSnapshot_ShouldServeTheNewName", GetAsync_WhenTheDatacenterIsRenamedAfterTheSnapshot_ShouldServeTheNewName),
            ("WarmAsync_WhenNoDatacenterWasLaunchedYet_ShouldReadNothingThenKeepOnlyTheChosenOne",
                WarmAsync_WhenNoDatacenterWasLaunchedYet_ShouldReadNothingThenKeepOnlyTheChosenOne));

        // The datacenter is asked before launching: nothing is read automatically, only the launched datacenter stays kept warm.
        async Task WarmAsync_WhenNoDatacenterWasLaunchedYet_ShouldReadNothingThenKeepOnlyTheChosenOne()
        {
            var (service, analysis) = Create(AccessScope.Everything, Dc("a", "Alpha"), Dc("b", "Bravo"));

            await service.WarmAsync(CancellationToken.None);
            var before = analysis.Calls.Count;
            await service.GetAsync("b", null, "month", "MAX", CancellationToken.None);
            await service.WarmAsync(CancellationToken.None);

            Assert.That((before, analysis.Calls.Select(c => c.Datacenter).ToArray()), Is.EqualTo((0, new[] { "b" })),
                "aucune lecture avant le choix ; ensuite, le seul datacenter lancé, gardé (la relecture en fond ne relit pas une vue fraîche)");
        }

        // The kept view takes the current name.
        async Task GetAsync_WhenTheDatacenterIsRenamedAfterTheSnapshot_ShouldServeTheNewName()
        {
            var current = new[] { Dc("a", "Alpha") };
            var (service, analysis) = Create(AccessScope.Everything, current);
            await service.GetAsync(null, null, "month", "MAX", CancellationToken.None);
            current[0] = Dc("a", "Alpha 2");

            var renamed = await service.GetAsync(null, null, "month", "MAX", CancellationToken.None);

            Assert.That((renamed.Datacenters.Single().DatacenterName, analysis.Calls.Count), Is.EqualTo(("Alpha 2", 1)), "servi de l'instantané, sous son nouveau nom");
        }

        // Security of the snapshot: the caller's rights applied to each service, never those of whoever filled it; account limited to
        // pools or VMs (reports only on its resources): its VMs only.
        async Task GetAsync_WhenTheCallerSeesAPoolOrVmsOnly_ShouldServeHisVmsAndNeverTheNodesOrAnotherVm()
        {
            var (service, analysis) = Create(AccessScope.Everything, Dc("a", "Alpha"), Dc("b", "Bravo"));
            analysis.Dashboard = new DashboardDto
            {
                Nodes = [new NodeSummary { DatacenterId = "a", DatacenterName = "Alpha", Name = "pve1", Status = "online" }],
                Guests = [new GuestSummary { VmId = 101, Name = "web", Node = "pve1", CpuCores = 2, Pool = "acme", Status = "running", DatacenterId = "a", DatacenterName = "Alpha" }]
            };
            var full = await service.GetAsync(null, null, "month", "MAX", CancellationToken.None);
            var calls = analysis.Calls.Count;
            AccessScope Scope(params AccessGrant[] grants) => AccessScope.Of(grants, Capabilities.Infrastructure);
            var partial = new[]
            {
                ("pool", Scope(new AccessGrant(Capabilities.Infrastructure, ScopeType.Pool, "a/acme", null))),
                ("vm", Scope(new AccessGrant(Capabilities.Infrastructure, ScopeType.Vm, "a/101", null))),
                ("autre vm", Scope(new AccessGrant(Capabilities.Infrastructure, ScopeType.Vm, "a/202", null))),
                ("autre datacenter", Only("b"))
            };
            var served = new Dictionary<string, LoadReportDto>();
            foreach (var (who, scope) in partial)
            {
                analysis.Caller = scope;
                served[who] = await service.GetAsync(null, null, "month", "MAX", CancellationToken.None);
            }
            analysis.Caller = Scope(new AccessGrant(Capabilities.Infrastructure, ScopeType.Pool, "a/acme", null));
            var asked = await service.GetAsync("a", null, "month", "MAX", CancellationToken.None);
            var byNode = await Assert.ThrowsAsync<ApiException>(() => service.GetAsync("a", "pve1", "month", "MAX", CancellationToken.None));
            var raw = await Assert.ThrowsAsync<ApiException>(() => service.ExportAsync("a", null, "month", "MAX", CancellationToken.None));
            var rawAll = await Assert.ThrowsAsync<ApiException>(() => service.ExportAsync(null, null, "month", "MAX", CancellationToken.None));
            analysis.Caller = null;
            var again = await service.GetAsync(null, null, "month", "MAX", CancellationToken.None);

            static IEnumerable<int> Vms(LoadDatacenterDto d) => d.CpuGuests.Select(g => g.VmId).Concat(d.MemoryGuests.Select(g => g.VmId)).Concat(d.Saturated.Select(g => g.VmId));
            Assert.Multiple(() =>
            {
                Assert.That(full.Datacenters.Select(d => d.DatacenterId), Is.EqualTo(new[] { "a", "b" }), "l'instantané est rempli par un lecteur de tout");
                Assert.That(Vms(full.Datacenters[0]), Does.Contain(101));
                foreach (var who in new[] { "pool", "vm" })
                {
                    var alpha = served[who].Datacenters.Single(d => d.DatacenterId == "a");
                    Assert.That(alpha.Partial, Is.True, who);
                    Assert.That(Vms(alpha).Distinct(), Is.EqualTo(new[] { 101 }), who + " : sa VM seulement");
                    Assert.That((alpha.Nodes.Count, alpha.MemoryNodes.Count, alpha.Hosts.Count, alpha.Heatmap.Count, alpha.Cluster.PeakVcpu, alpha.GuestsTotal, alpha.Capacity),
                        Is.EqualTo((0, 0, 0, 0, 0d, 0, (LoadCapacityDto?)null)), who + " : ni nœud, ni cluster, ni compteur d'Alpha");
                }
                Assert.That(Vms(served["autre vm"].Datacenters.Single()), Is.Empty, "une VM d'ailleurs : jamais");
                Assert.That(served["autre datacenter"].Datacenters.Select(d => (d.DatacenterId, d.Partial)), Is.EqualTo(new[] { ("b", false) }));
                Assert.That(asked.Datacenters.Single().Partial, Is.True, "Alpha demandé par son nom : ses VM");
                Assert.That(byNode!.StatusCode, Is.EqualTo(404), "nœud : comme un datacenter inconnu");
                Assert.That((raw!.StatusCode, rawAll!.StatusCode), Is.EqualTo((403, 403)), "données brutes : le datacenter entier manque, dit comme tel");
                Assert.That(raw.Message, Does.Not.Contain("introuvable"));
                static object Shape(LoadReportDto r) => r.Datacenters.Select(d => (d.DatacenterId, d.Partial, d.Nodes.Count, d.MemoryNodes.Count, Vms(d).Count())).ToList();
                Assert.That(Shape(again), Is.EqualTo(Shape(full)), "lecteur de tout inchangé");
                Assert.That(analysis.Calls.Count, Is.EqualTo(calls), "servi depuis l'instantané : la relecture n'est jamais forcée");
            });
        }

        // Instant load: histories read once; the allocation (VM modified by Wilco) reread from the inventory at each opening.
        async Task GetAsync_WhenOpenedAgainOrAVmIsResizedThroughWilco_ShouldServeTheSnapshotWithTheInventoryOfNow()
        {
            var (service, analysis) = Create(AccessScope.Everything, Dc("a", "Alpha"));
            DashboardDto Inventory(int cores) => new()
            {
                Nodes = [new NodeSummary { DatacenterId = "a", DatacenterName = "Alpha", Name = "pve1", Status = "online" }],
                Guests = [new GuestSummary { VmId = 101, Name = "web", Node = "pve1", CpuCores = cores, MemTotal = 1L << 30, Status = "running", DatacenterId = "a", DatacenterName = "Alpha" }]
            };
            analysis.Dashboard = Inventory(2);

            var first = await service.GetAsync(null, null, "month", "MAX", CancellationToken.None);
            analysis.Dashboard = Inventory(4);
            var resized = await service.GetAsync(null, null, "month", "MAX", CancellationToken.None);
            var callsBeforeRefresh = analysis.Calls.Count;
            await service.GetAsync(null, null, "month", "MAX", true, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(first.Datacenters.Single().Cluster.AllocatedAll, Is.EqualTo(2));
                Assert.That(resized.Datacenters.Single().Cluster.AllocatedAll, Is.EqualTo(4), "VM passée à 4 vCPU par Wilco : vue aussitôt");
                Assert.That(callsBeforeRefresh, Is.EqualTo(1), "historiques lus une seule fois : la page n'attend plus Proxmox");
                Assert.That(analysis.Calls, Has.Count.EqualTo(2), "bouton Rafraîchir : relu");
                Assert.That(resized.GeneratedAt, Is.EqualTo(first.GeneratedAt), "« lu il y a X » : l'heure de la lecture servie");
            });
        }

        async Task ExportAsync_WhenTheDatacenterHasASecret_ShouldNotWriteItInTheZip()
        {
            var (service, _) = Create(AccessScope.Everything, Dc("a", "Alpha"));

            var export = await service.ExportAsync(null, null, "month", "MAX", CancellationToken.None);
            using var stream = new MemoryStream();
            await export.WriteToAsync(stream, CancellationToken.None);

            using var archive = new System.IO.Compression.ZipArchive(new MemoryStream(stream.ToArray()));
            var all = string.Concat(archive.Entries.Select(e =>
            {
                using var reader = new StreamReader(e.Open());
                return reader.ReadToEnd();
            }));
            Assert.Multiple(() =>
            {
                Assert.That(all, Does.Not.Contain("SECRET-a").And.Not.Contain("t@pve!x"));
                Assert.That(archive.Entries.Select(e => e.FullName), Does.Contain("vm-metrics.csv"));
            });
        }

        async Task GetAsync_WhenAllDatacentersAreRead_ShouldGiveOneBlockEachAndNeverSumThem()
        {
            var (service, analysis) = Create(AccessScope.Everything, Dc("a", "Alpha"), Dc("b", "Bravo"));

            var report = await service.GetAsync(null, null, "week", "AVERAGE", CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(report.Datacenters.Select(d => d.DatacenterName), Is.EqualTo(new[] { "Alpha", "Bravo" }));
                Assert.That(report.Datacenters.Select(d => d.Cluster.AllocatedAll), Is.All.EqualTo(2), "2 vCPU chacun, pas 4");
                Assert.That(report.Timeframe, Is.EqualTo("week"));
                Assert.That(report.Cf, Is.EqualTo("AVERAGE"));
                Assert.That(report.SaturationPercent, Is.EqualTo(95));
                Assert.That(report.Datacenters[0].MemoryNodes.Single().KsmSharedBytes, Is.EqualTo(1024), "KSM lue à l'instant");
                Assert.That(report.Datacenters[0].Hosts.Single().Specs?.Ram?.Type, Is.EqualTo("DDR4"), "matériel lu par INodeSpecsService");
                Assert.That(report.Datacenters[1].Hosts.Single().Specs, Is.Null, "lecture ratée : null, le rapport reste entier");
            });
            Assert.That(analysis.Calls[0], Is.EqualTo(("a", (string?)null, "week", "AVERAGE", 0.95)), "même analyse que get_peaks, seuil du paramètre");
        }

        async Task GetAsync_WhenProxmoxFailsForOneDatacenter_ShouldKeepTheOthersAndNameTheError()
        {
            var (service, analysis) = Create(AccessScope.Everything, Dc("a", "Alpha"), Dc("b", "Bravo"));
            analysis.Failing.Add("a");

            var report = await service.GetAsync(null, null, "month", "MAX", CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(report.Datacenters[0].Error, Is.EqualTo("injoignable"));
                Assert.That(report.Datacenters[1].Error, Is.Null);
                Assert.That(report.Datacenters[1].Cluster.AllocatedAll, Is.EqualTo(2));
            });
        }

        void Controller_ShouldRequireInventoryReadersAndAnswerWithApiResponse()
        {
            var type = typeof(LoadReportController);
            var get = type.GetMethod(nameof(LoadReportController.GetAsync))!;

            Assert.Multiple(() =>
            {
                Assert.That(type.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>().Single().Roles, Is.EqualTo(UserRoles.ReadInventory));
                Assert.That(type.GetCustomAttributes(typeof(FunctionAttribute), true).Cast<FunctionAttribute>().Single().Function, Is.EqualTo(Capabilities.Infrastructure));
                Assert.That(get.ReturnType.GetGenericArguments()[0].GetGenericArguments()[0].GetGenericTypeDefinition(), Is.EqualTo(typeof(ApiResponse<>)));
            });
        }

        async Task GetAsync_WhenCephCannotBeRead_ShouldSayItIsUnreadableWithTheReasonNotThatThereIsNoCeph()
        {
            var (service, _) = Create(AccessScope.Everything, Dc("ceph-down", "Labo"));

            var report = await service.GetAsync(null, null, "week", "AVERAGE", CancellationToken.None);

            var ceph = report.Datacenters.Single().Ceph;
            Assert.Multiple(() =>
            {
                Assert.That(ceph.Error, Does.Contain("got timeout"));
                Assert.That(ceph.Installed, Is.False, "la page lit Error avant « Pas de Ceph »");
            });
        }

        async Task GetAsync_WhenTheCallerReadsOneDatacenterOnly_ShouldLeaveTheOthersOut()
        {
            var (service, analysis) = Create(Only("b"), Dc("a", "Alpha"), Dc("b", "Bravo"));

            var report = await service.GetAsync(null, "pve1", "month", "MAX", CancellationToken.None);

            Assert.That(report.Datacenters.Select(d => d.DatacenterId), Is.EqualTo(new[] { "b" }));
            Assert.That(analysis.Calls, Is.EqualTo(new[] { ("b", (string?)"pve1", "month", "MAX", 0.95) }), "a n'est jamais lu");
        }

        async Task GetAsync_WhenRefreshing_ShouldForgetTheHardwareCacheBeforeReading()
        {
            var (service, _, specs) = CreateWithSpecs(AccessScope.Everything, Dc("a", "Alpha"), Dc("b", "Bravo"));

            await service.GetAsync("a", null, "week", "AVERAGE", true, CancellationToken.None);

            specs.Received(1).Forget("a");
            specs.DidNotReceive().Forget("b");
        }

        async Task GetAsync_WhenTheDatacenterIsNotReadByTheCaller_ShouldBeNotFound()
        {
            var (service, _) = Create(Only("b"), Dc("a", "Alpha"), Dc("b", "Bravo"));

            var thrown = await Assert.ThrowsAsync<ApiException>(() => service.GetAsync("a", null, "month", "MAX", CancellationToken.None));

            Assert.That(thrown!.StatusCode, Is.EqualTo(404));
        }

        async Task GetAsync_WhenNotRefreshing_ShouldKeepTheHardwareCache()
        {
            var (service, _, specs) = CreateWithSpecs(AccessScope.Everything, Dc("a", "Alpha"));

            await service.GetAsync("a", null, "week", "AVERAGE", false, CancellationToken.None);

            specs.DidNotReceive().Forget(Arg.Any<string>());
        }
    }
}
