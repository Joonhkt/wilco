using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>Ceph actions of Health (family 1): choice of the action, redundancy before taking an OSD out, "out" chain, slow OSD, capacity.</summary>
[TestFixture]
public sealed class CephHealthFixTests
{
    private static CephOsdDto Osd(int id, string status = "up", bool @in = true, double? latency = null) =>
        new() { Id = id, Name = $"osd.{id}", Host = "pve1", Status = status, In = @in, ApplyLatencyMs = latency };

    private static CephPoolDto Pool(string name, int size = 3, int minSize = 2, string? rule = "replicated_rule", bool? spreads = false) =>
        new() { Name = name, Size = size, MinSize = minSize, CrushRule = rule, SpreadsSites = spreads };

    private static CephOverviewDto Overview(IReadOnlyList<CephOsdDto> osds, params CephPoolDto[] pools) => new()
    {
        Datacenter = new DatacenterRef("dc", "DC", default), Hosts = [new CephOsdHostDto { Name = "pve1", Osds = osds }], Pools = pools
    };

    private static JobDto Job() => new() { Id = "job1", Tool = ToolIds.CephOsd, Title = "t", DatacenterId = "dc", DatacenterName = "DC", RequestedBy = "alice" };

    private static HealthFixContext Context(string dc, string check, string? detail = null, string? subject = null) =>
        new(AppUser.System, dc, new HealthFindingDto { Category = "Ceph", Title = "t", Detail = detail, Check = check, Subject = subject });

    private static (ICephService Ceph, ICephSetupService Setup, ISettingsService Settings) Services(CephOverviewDto overview, params CephFailureDto[] failures)
    {
        var ceph = Substitute.For<ICephService>();
        ceph.GetOverviewAsync(Arg.Any<string>(), true, Arg.Any<CancellationToken>()).Returns(overview);
        var setup = Substitute.For<ICephSetupService>();
        setup.FailuresAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new CephFailuresDto { Items = failures });
        setup.TakeOutOsdAsync(default!, default, default!, default).ReturnsForAnyArgs(Job());
        setup.RestartOsdAsync(default!, default, default!, default, default).ReturnsForAnyArgs(Job());
        setup.UnblockAsync(default!, default!, default!, default, default).ReturnsForAnyArgs(Job());
        setup.BackInOsdAsync(default!, default, default!, default).ReturnsForAnyArgs(Job());
        setup.AddOsdsAsync(default!, default!, default!, default).ReturnsForAnyArgs(Job());
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(FicheDatacenterSettings.CephSlowOsdMs).Returns(50);
        settings.GetInteger(HealthSettings.SafeFixesWindowHours).Returns(24);
        return (ceph, setup, settings);
    }

    private static CephFailureDto Failure(string service, CephFailureCause cause, bool canFix) =>
        new() { Service = service, Kind = service.StartsWith("mon", StringComparison.Ordinal) ? "mon" : "osd", Node = "pve1", Cause = cause, Diagnosed = true, CanFix = canFix };

    [Test]
    public async Task MonDiskLow_WhenTheAlertNamesMonitors_ShouldCleanOnlyTheirKnownNodesOneByOneAndStopAtTheFirstFailure()
    {
        var check = new CephCheckDto { Code = "MON_DISK_LOW", Message = "x", Details = ["mon.pve2 has 9% avail", "mon.ghost has 8% avail", "mon.pve3 has 7% avail"] };
        var targets = CephMonDiskLowFix.Targets(check, ["pve1", "pve2", "pve3", "ghost"], ["pve1", "pve2", "pve3"]);
        Assert.That(targets.Select(t => (t.Monitor, t.FreePercent, t.Node)),
            Is.EqualTo(new (string, int?, string?)[] { ("pve2", 9, "pve2"), ("ghost", 8, null), ("pve3", 7, "pve3") }), "pve1 jamais visé ; ghost sans nœud");

        var touched = new List<string>();
        var ready = targets.Where(t => t.Node is not null).ToList();
        var versions = new Dictionary<string, int?> { ["pve2"] = 71, ["pve3"] = 72 };
        var done = await CephMonDiskLowFix.CleanEachAsync(ready, versions, node => { touched.Add(node); return Task.FromResult(1024L); },
            (node, mon) => { touched.Add("compact " + mon); return Task.FromResult(100L); });
        Assert.That(done.Select(d => d.FreedKb), Is.EqualTo(new[] { 1024L, 1124L }));
        Assert.That(touched, Is.EqualTo(new[] { "pve2", "pve3", "compact pve3" }), "compactage seulement avec un script qui le connaît");
        touched.Clear();
        Assert.That(async () => await CephMonDiskLowFix.CleanEachAsync(ready, versions, node =>
        {
            touched.Add(node);
            return node == "pve2" ? throw ApiException.InvalidState("Arrêté sur pve2") : Task.FromResult(1L);
        }, (_, _) => Task.FromResult(0L)), Throws.InstanceOf<ApiException>().With.Message.Contains("pve2"));
        Assert.That(touched, Is.EqualTo(new[] { "pve2" }), "pve3 pas touché après l'échec");
    }

    [Test]
    public async Task MonDiskLow_WhenCephIsUnreadableOrTheNodesChanged_ShouldBlockOrRefuseInsteadOfActing()
    {
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetDatacenterAsync("dc", Arg.Any<CancellationToken>()).Returns(new DatacenterRecord { Id = "dc", Name = "DC", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" });
        inventory.GetNodesAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([]);
        var ceph = Substitute.For<ICephService>();
        ceph.GetOverviewAsync("dc", true, Arg.Any<CancellationToken>()).Returns(Overview([]) with { Installed = true, Error = "Ceph ne répond pas" });
        var diagnosis = await new CephMonDiskLowFix(ceph, inventory, null!, Substitute.For<ISettingsService>()).DiagnoseAsync(Context("dc", "ceph.mon_disk_low"), CancellationToken.None);
        Assert.That(diagnosis.Blocker, Is.EqualTo("Ceph ne répond pas"), "Ceph illisible : jamais « plus rien à régler »");

        var ready = new CephMonDiskLowFix.Target[] { new("pve2", 9, "pve2"), new("pve3", 7, "pve3") };
        Assert.That(() => CephMonDiskLowFix.EnsureShown("pve2", ready), Throws.InstanceOf<ApiException>().With.Matches<ApiException>(e => e!.StatusCode == 409),
            "pve3 nommé par l'alerte après l'ouverture : refusé, la fenêtre ne le montrait pas");
        Assert.That(() => CephMonDiskLowFix.EnsureShown(CephMonDiskLowFix.Shown(ready), ready), Throws.Nothing);
    }

    [Test]
    public async Task MonDiskLow_WhenCephLagsAfterTheCleanup_ShouldRereadUntilTheMonitorsClearBeforeWarning()
    {
        var low = Overview([]) with { Checks = [new CephCheckDto { Code = "MON_DISK_LOW", Message = "mon pve2 is low on available space", Details = ["mon.pve2 has 22% avail"] }] };
        var clear = Overview([]);
        var unread = Overview([]) with { Error = "Ceph ne répond pas" };
        var waits = new List<TimeSpan>();

        Task<CephMonDiskLowFix.Reread> Run(TimeSpan wait, params CephOverviewDto[] reads)
        {
            var next = 0;
            waits.Clear();
            return CephMonDiskLowFix.RereadAsync(() => Task.FromResult(reads[Math.Min(next++, reads.Length - 1)]), ["pve2"], wait, TimeSpan.FromSeconds(10),
                delay => { waits.Add(delay); return Task.CompletedTask; });
        }

        var cleared = await Run(TimeSpan.FromSeconds(60), low, low, clear);
        Assert.That(cleared.StillLow, Is.Empty, "levé au 3e passage : pas de faux « encore sous le seuil »");
        Assert.That(waits, Has.Count.EqualTo(2), "arrêt dès que Ceph ne cite plus le moniteur");

        var stuck = await Run(TimeSpan.FromSeconds(25), low);
        Assert.That(stuck.StillLow, Is.EqualTo(new[] { "pve2" }), "encore bas au bout du délai : avertir");
        Assert.That(waits, Is.EqualTo(new[] { TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(5) }), "pas de 10 s, le dernier rogné au délai");

        var single = await Run(TimeSpan.Zero, low);
        Assert.That(single.StillLow, Is.EqualTo(new[] { "pve2" }));
        Assert.That(waits, Is.Empty, "délai 0 : une seule lecture");

        var recovered = await Run(TimeSpan.FromSeconds(60), unread, clear);
        Assert.That(recovered.Unreadable, Is.Null, "illisible puis lisible : la relecture continue");
        Assert.That(recovered.StillLow, Is.Empty);
        var never = await Run(TimeSpan.FromSeconds(20), unread);
        Assert.That(never.Unreadable, Is.EqualTo("Ceph ne répond pas"), "Ceph jamais lisible : le dire, pas avertir du seuil");
        Assert.That(never.StillLow, Is.Empty);
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("Registry_WhenBuiltWithTheCephGestures_ShouldRouteEachPointAndRunNoneAlone", () => { Registry_WhenBuiltWithTheCephGestures_ShouldRouteEachPointAndRunNoneAlone(); return Task.CompletedTask; }),
            ("CapacityFix_WhenACephNodeHasAFreeDisk_ShouldAddIt", CapacityFix_WhenACephNodeHasAFreeDisk_ShouldAddIt),
            ("OsdFix_WhenAnotherOsdIsAlreadyOutAndRedundancyForbidsIt_ShouldBlockAndNotWrite", OsdFix_WhenAnotherOsdIsAlreadyOutAndRedundancyForbidsIt_ShouldBlockAndNotWrite),
            ("CapacityFix_WhenADiskAppearedSinceTheWindowOpened_ShouldRefuseAndEraseNothing", CapacityFix_WhenADiskAppearedSinceTheWindowOpened_ShouldRefuseAndEraseNothing),
            ("SlowFix_WhenStillSlowAfterARestart_ShouldTakeTheOsdOut", SlowFix_WhenStillSlowAfterARestart_ShouldTakeTheOsdOut),
            ("OsdFix_WhenTheDiskIsMissing_ShouldTakeTheOsdOutAndNeverDestroyIt", OsdFix_WhenTheDiskIsMissing_ShouldTakeTheOsdOutAndNeverDestroyIt),
            ("ChooseStopped_WhenStateAndCauseVary_ShouldPickTheGesture", () => { ChooseStopped_WhenStateAndCauseVary_ShouldPickTheGesture(); return Task.CompletedTask; }),
            ("SlowFix_WhenWilcoRestartedAfterTheRestart_ShouldStillTakeTheOsdOut", SlowFix_WhenWilcoRestartedAfterTheRestart_ShouldStillTakeTheOsdOut),
            ("OutRefusal_WhenOtherOsdsAreAlreadyOut_ShouldRefuseBelowMinSize (3, 2, 0, false)", () => { OutRefusal_WhenOtherOsdsAreAlreadyOut_ShouldRefuseBelowMinSize(3, 2, 0, false); return Task.CompletedTask; }),
            ("OutRefusal_WhenOtherOsdsAreAlreadyOut_ShouldRefuseBelowMinSize (3, 2, 1, true)", () => { OutRefusal_WhenOtherOsdsAreAlreadyOut_ShouldRefuseBelowMinSize(3, 2, 1, true); return Task.CompletedTask; }),
            ("OutRefusal_WhenOtherOsdsAreAlreadyOut_ShouldRefuseBelowMinSize (2, 1, 0, false)", () => { OutRefusal_WhenOtherOsdsAreAlreadyOut_ShouldRefuseBelowMinSize(2, 1, 0, false); return Task.CompletedTask; }),
            ("OutRefusal_WhenOtherOsdsAreAlreadyOut_ShouldRefuseBelowMinSize (2, 1, 1, true)", () => { OutRefusal_WhenOtherOsdsAreAlreadyOut_ShouldRefuseBelowMinSize(2, 1, 1, true); return Task.CompletedTask; }),
            ("OutRefusal_WhenOtherOsdsAreAlreadyOut_ShouldRefuseBelowMinSize (4, 2, 1, false)", () => { OutRefusal_WhenOtherOsdsAreAlreadyOut_ShouldRefuseBelowMinSize(4, 2, 1, false); return Task.CompletedTask; }),
            ("SlowFix_WhenBlueStoreCitesAnOsd_ShouldTargetIt", SlowFix_WhenBlueStoreCitesAnOsd_ShouldTargetIt),
            ("PoolRedundancy_WhenAPoolHasOneCopy_ShouldOfferThreeCopiesOnlyWithThreeHosts", PoolRedundancy_WhenAPoolHasOneCopy_ShouldOfferThreeCopiesOnlyWithThreeHosts),
            ("SlowFix_WhenTheDiskIsWorn_ShouldTakeTheOsdOutWithoutRestarting", SlowFix_WhenTheDiskIsWorn_ShouldTakeTheOsdOutWithoutRestarting),
            ("PoolSitesFix_WhenPoolsDoNotSpread_ShouldListThemAllInOneWindowAndPassThePace", PoolSitesFix_WhenPoolsDoNotSpread_ShouldListThemAllInOneWindowAndPassThePace),
            ("OsdFix_WhenTheServiceIsBlocked_ShouldUnblockIt", OsdFix_WhenTheServiceIsBlocked_ShouldUnblockIt),
            ("OsdIdsIn_WhenCephCitesOsds_ShouldReadThemOnce", () => { OsdIdsIn_WhenCephCitesOsds_ShouldReadThemOnce(); return Task.CompletedTask; }));

        void Registry_WhenBuiltWithTheCephGestures_ShouldRouteEachPointAndRunNoneAlone()
        {
            var (ceph, setup, settings) = Services(Overview([]));
            IHealthFix[] fixes =
            [
                new CephOsdHealthFix(ceph, setup, settings, TimeProvider.System, new MemoryRestartLog()), new CephSlowOsdHealthFix(ceph, setup, settings, TimeProvider.System, new MemoryRestartLog()),
                new CephMonitorHealthFix(ceph, setup, settings, TimeProvider.System, new MemoryRestartLog()), new CephStatusHealthFix(ceph, setup, settings, TimeProvider.System, new MemoryRestartLog()),
                new CephCapacityHealthFix(setup), new CephPoolSitesHealthFix(ceph, setup)
            ];
            var registry = new HealthFixRegistry(fixes.Prepend(new ExistingHealthGestures()));
            foreach (var check in new[] { "ceph-osd", "ceph-slow-osd", "ceph.bluestore_slow_op_alert", "ceph-status", "ceph-capacity", "ceph-pool-sites", "ceph.mon_down" })
            {
                Assert.That(registry.Find(check), Is.Not.Null.And.Not.InstanceOf<ExistingHealthGestures>(), check);
                Assert.That(registry.Find(check)!.IsSafeAuto || registry.Find(check)!.IsDeletion, Is.False, check);
                Assert.That(HealthSolutionRules.For(check), Is.Null, $"{check} : « Régler »");
            }
        }

        async Task CapacityFix_WhenACephNodeHasAFreeDisk_ShouldAddIt()
        {
            var (_, setup, _) = Services(Overview([Osd(0)]));
            setup.PlanAsync("dc", Arg.Any<CancellationToken>()).Returns(new CephSetupPlanDto
            {
                Datacenter = new DatacenterRef("dc", "DC", default),
                Nodes = [new CephSetupNodeDto { Name = "pve1", Osds = 2, FreeDisks = [new CephFreeDiskDto { DevPath = "/dev/sdc" }] }, new CephSetupNodeDto { Name = "pve9", FreeDisks = [new CephFreeDiskDto { DevPath = "/dev/sdb" }] }]
            });
            var fix = new CephCapacityHealthFix(setup);
            var shown = (await fix.DiagnoseAsync(Context("dc", HealthCheckIds.CephCapacity), CancellationToken.None)).Shown;
            Assert.That(shown, Is.EqualTo("pve1 /dev/sdc"));
            await fix.ApplyAsync(Context("dc", HealthCheckIds.CephCapacity) with { Shown = shown }, CancellationToken.None);
            await setup.Received(1).AddOsdsAsync("dc", Arg.Is<CephOsdBatchRequest>(r => r.Disks.Count == 1 && r.Disks[0].Node == "pve1" && r.Disks[0].DevPath == "/dev/sdc"),
                AppUser.System, Arg.Any<CancellationToken>());
        }

        async Task OsdFix_WhenAnotherOsdIsAlreadyOutAndRedundancyForbidsIt_ShouldBlockAndNotWrite()
        {
            var (ceph, setup, settings) = Services(Overview([Osd(0, "down", false), Osd(1, "down"), Osd(2)], Pool("vm")),
                Failure("osd.1", CephFailureCause.DiskMissing, false));
            var fix = new CephOsdHealthFix(ceph, setup, settings, TimeProvider.System, new MemoryRestartLog());
            // osd.0 is handled first (smallest number): we target osd.1 through a view where osd.0 is only "out" and running.
            ceph.GetOverviewAsync("dc-block", true, Arg.Any<CancellationToken>()).Returns(Overview([Osd(0, "up", false), Osd(1, "down"), Osd(2)], Pool("vm")));

            var diagnosis = await fix.DiagnoseAsync(Context("dc-block", HealthCheckIds.CephOsd), CancellationToken.None);

            Assert.That(diagnosis.Gesture, Is.EqualTo(Messages.CephFix_Gesture_TakeOut));
            Assert.That(diagnosis.Blocker, Is.Not.Null);
            await Assert.ThatAsync(() => fix.ApplyAsync(Context("dc-block", HealthCheckIds.CephOsd), CancellationToken.None), Throws.InstanceOf<ApiException>());
            await setup.DidNotReceiveWithAnyArgs().TakeOutOsdAsync(default!, default, default!, default);
        }

        async Task CapacityFix_WhenADiskAppearedSinceTheWindowOpened_ShouldRefuseAndEraseNothing()
        {
            var (_, setup, _) = Services(Overview([Osd(0)]));
            setup.PlanAsync("dc", Arg.Any<CancellationToken>()).Returns(new CephSetupPlanDto
            {
                Datacenter = new DatacenterRef("dc", "DC", default),
                Nodes = [new CephSetupNodeDto { Name = "pve1", Osds = 2, FreeDisks = [new CephFreeDiskDto { DevPath = "/dev/sdc" }, new CephFreeDiskDto { DevPath = "/dev/sdd" }] }]
            });

            var refused = await Assert.ThrowsAsync<ApiException>(() =>
                new CephCapacityHealthFix(setup).ApplyAsync(Context("dc", HealthCheckIds.CephCapacity) with { Shown = "pve1 /dev/sdc" }, CancellationToken.None));
            Assert.That(refused!.StatusCode, Is.EqualTo(409));
            await setup.DidNotReceiveWithAnyArgs().AddOsdsAsync(default!, default!, default!, default);
        }

        async Task SlowFix_WhenStillSlowAfterARestart_ShouldTakeTheOsdOut()
        {
            var (ceph, setup, settings) = Services(Overview([Osd(0, latency: 5), Osd(1, latency: 80), Osd(2, latency: 3)], Pool("vm")));
            var fix = new CephSlowOsdHealthFix(ceph, setup, settings, TimeProvider.System, new MemoryRestartLog());
            var context = Context("dc-slow", HealthCheckIds.CephSlowOsd);

            Assert.That((await fix.DiagnoseAsync(context, CancellationToken.None)).Gesture, Is.EqualTo(Messages.CephFix_Gesture_Restart));
            await fix.ApplyShownAsync(context);
            Assert.That((await fix.DiagnoseAsync(context, CancellationToken.None)).Gesture, Is.EqualTo(Messages.CephFix_Gesture_TakeOut));
            await fix.ApplyShownAsync(context);

            await setup.Received(1).RestartOsdAsync("dc-slow", 1, AppUser.System, false, Arg.Any<CancellationToken>());
            await setup.Received(1).TakeOutOsdAsync("dc-slow", 1, AppUser.System, Arg.Any<CancellationToken>());
        }

        async Task OsdFix_WhenTheDiskIsMissing_ShouldTakeTheOsdOutAndNeverDestroyIt()
        {
            var (ceph, setup, settings) = Services(Overview([Osd(0), Osd(1, "down"), Osd(2)], Pool("vm")), Failure("osd.1", CephFailureCause.DiskMissing, false));
            var fix = new CephOsdHealthFix(ceph, setup, settings, TimeProvider.System, new MemoryRestartLog());

            var diagnosis = await fix.DiagnoseAsync(Context("dc-out", HealthCheckIds.CephOsd), CancellationToken.None);
            await fix.ApplyShownAsync(Context("dc-out", HealthCheckIds.CephOsd));

            Assert.That((diagnosis.Gesture, diagnosis.Blocker), Is.EqualTo((Messages.CephFix_Gesture_TakeOut, (string?)null)));
            await setup.Received(1).TakeOutOsdAsync("dc-out", 1, AppUser.System, Arg.Any<CancellationToken>());
            await setup.DidNotReceiveWithAnyArgs().RemoveOsdAsync(default!, default, default!, default!, default);
        }

        void ChooseStopped_WhenStateAndCauseVary_ShouldPickTheGesture()
        {
            Assert.That(CephHealthFixRules.ChooseStopped(Osd(1, "destroyed", false), null), Is.EqualTo(CephOsdGesture.None));
            Assert.That(CephHealthFixRules.ChooseStopped(Osd(1, "up", false), null), Is.EqualTo(CephOsdGesture.BackIn));
            Assert.That(CephHealthFixRules.ChooseStopped(Osd(1, "down"), null), Is.EqualTo(CephOsdGesture.Restart));
            Assert.That(CephHealthFixRules.ChooseStopped(Osd(1, "down"), Failure("osd.1", CephFailureCause.DiskMissing, false)), Is.EqualTo(CephOsdGesture.TakeOut));
            Assert.That(CephHealthFixRules.ChooseStopped(Osd(1, "down"), Failure("osd.1", CephFailureCause.SystemdBlocked, true)), Is.EqualTo(CephOsdGesture.Unblock));
            Assert.That(CephHealthFixRules.ChooseStopped(Osd(1, "down"), Failure("osd.1", CephFailureCause.KeyRefused, false)), Is.EqualTo(CephOsdGesture.None));
        }

        async Task SlowFix_WhenWilcoRestartedAfterTheRestart_ShouldStillTakeTheOsdOut()
        {
            var (ceph, setup, settings) = Services(Overview([Osd(0, latency: 5), Osd(1, latency: 80), Osd(2, latency: 3)], Pool("vm")));
            var log = new MemoryRestartLog();
            await new CephSlowOsdHealthFix(ceph, setup, settings, TimeProvider.System, log).ApplyShownAsync(Context("dc-slow2", HealthCheckIds.CephSlowOsd));

            var afterRestart = new CephSlowOsdHealthFix(ceph, setup, settings, TimeProvider.System, log);

            Assert.That((await afterRestart.DiagnoseAsync(Context("dc-slow2", HealthCheckIds.CephSlowOsd), CancellationToken.None)).Gesture, Is.EqualTo(Messages.CephFix_Gesture_TakeOut));
        }

        void OutRefusal_WhenOtherOsdsAreAlreadyOut_ShouldRefuseBelowMinSize(int size, int minSize, int othersOut, bool refused)
        {
            var osds = new List<CephOsdDto> { Osd(0), Osd(1), Osd(2), Osd(3) };
            for (var i = 0; i < othersOut; i++)
                osds[i + 1] = Osd(i + 1, "down", false);
            Assert.That(CephHealthFixRules.OutRefusal([Pool("vm", size, minSize)], osds, 0) is not null, Is.EqualTo(refused));
        }

        async Task PoolRedundancy_WhenAPoolHasOneCopy_ShouldOfferThreeCopiesOnlyWithThreeHosts()
        {
            const long tib = 1L << 40;
            var solo = Pool("solo", 1, 1) with { BytesUsed = tib };
            var (ceph, setup, _) = Services(Overview([Osd(0)], solo, Pool("vm")));
            var fix = new CephPoolRedundancyHealthFix(ceph, setup);
            var context = Context("dc-red", "ceph.pool_no_redundancy") with { Shown = "solo" };
            var oneHost = await fix.DiagnoseAsync(context, CancellationToken.None);
            Assert.That(oneHost.Blocker, Is.Not.Null, "un seul nœud : trois copies impossibles");

            CephOverviewDto Hosts(long? used, string last = "up") => Overview([Osd(0)], solo, Pool("vm")) with
            {
                Installed = true,
                Hosts = [.. new[] { "pve1", "pve2", "pve3" }.Select(h => new CephOsdHostDto
                {
                    Name = h, Osds = [Osd(0, h == "pve3" ? last : "up") with { Host = h, Total = 4 * tib, Used = used }]
                })]
            };
            var threeHosts = Hosts(tib);
            Assert.Multiple(() =>
            {
                Assert.That(CephHealthFixRules.RedundancyRefusal(threeHosts, [solo]), Is.Null);
                Assert.That(CephHealthFixRules.RedundancyRefusal(Hosts(3 * tib), [solo]), Does.Contain("place"), "les deux copies de plus ne tiennent pas sous le seuil");
                Assert.That(CephHealthFixRules.RedundancyRefusal(Hosts(null), [solo]), Is.EqualTo(Messages.CephFix_RedundancyUnread));
                Assert.That(CephHealthFixRules.RedundancyRefusal(Hosts(tib, "down"), [solo]), Is.Not.Null, "un nœud sans OSD en service ne reçoit pas de copie");
            });
            ceph.GetOverviewAsync("dc-red", true, Arg.Any<CancellationToken>()).Returns(threeHosts);
            setup.SetRedundancyAsync(default!, default!, default!, default).ReturnsForAnyArgs(Job());
            var diagnosis = await fix.DiagnoseAsync(context, CancellationToken.None);
            await fix.ApplyShownAsync(context);

            Assert.That((diagnosis.Gesture, diagnosis.Blocker), Is.EqualTo((Messages.CephFix_Gesture_Redundancy, (string?)null)));
            await setup.Received(1).SetRedundancyAsync("dc-red", Arg.Is<IReadOnlyList<string>>(p => p.Count == 1 && p[0] == "solo"), AppUser.System, Arg.Any<CancellationToken>());
            Assert.That(CephHealthFixRules.MonitorNames(["mon.pve2 clock skew 0.3s", "mon.pve3 clock skew"]), Is.EqualTo(new[] { "pve2", "pve3" }));
        }

        async Task SlowFix_WhenTheDiskIsWorn_ShouldTakeTheOsdOutWithoutRestarting()
        {
            var (ceph, setup, settings) = Services(Overview([Osd(0, latency: 5), Osd(1, latency: 80), Osd(2, latency: 3)], Pool("vm")));
            var gestures = new CephHealthGestures(ceph, setup, settings, TimeProvider.System, new MemoryRestartLog());
            var healthy = await gestures.SlowAsync("dc-worn", [], CancellationToken.None, (_, _) => Task.FromResult<string?>(null));
            var worn = await gestures.SlowAsync("dc-worn", [], CancellationToken.None, (_, _) => Task.FromResult<string?>("SMART : FAILED"));
            var thresholds = DiskHealthThresholds.Default;
            Assert.Multiple(() =>
            {
                Assert.That(healthy!.Gesture, Is.EqualTo(CephOsdGesture.Restart));
                Assert.That(worn!.Gesture, Is.EqualTo(CephOsdGesture.TakeOut));
                Assert.That(worn.Cause, Does.Contain("FAILED"));
                Assert.That(CephSlowOsdHealthFix.WornReason("FAILED", 90, thresholds), Does.Contain("FAILED"));
                Assert.That(CephSlowOsdHealthFix.WornReason("PASSED", 3, thresholds), Does.Contain("3"));
                Assert.That(CephSlowOsdHealthFix.WornReason("PASSED", 95, thresholds), Is.Null);
            });
        }

        async Task SlowFix_WhenBlueStoreCitesAnOsd_ShouldTargetIt()
        {
            var (ceph, setup, settings) = Services(Overview([Osd(0, latency: 90), Osd(2, latency: 3)], Pool("vm")));
            await new CephSlowOsdHealthFix(ceph, setup, settings, TimeProvider.System, new MemoryRestartLog())
                .ApplyShownAsync(Context("dc-blue", "ceph.bluestore_slow_op_alert", "osd.2 observed slow operation indications in BlueStore"));
            await setup.Received(1).RestartOsdAsync("dc-blue", 2, AppUser.System, false, Arg.Any<CancellationToken>());
        }

        async Task PoolSitesFix_WhenPoolsDoNotSpread_ShouldListThemAllInOneWindowAndPassThePace()
        {
            var pools = new[] { Pool("vm"), Pool("bulk", rule: "two_sites", spreads: true) };
            Assert.That(CephHealthFixRules.SpreadRule(pools, "vm"), Is.EqualTo("two_sites"));
            Assert.That(CephHealthFixRules.SpreadRule([Pool("vm")], "vm"), Is.Null);
            Assert.That(CephHealthFixRules.SpreadRule([Pool("vm"), Pool("bulk", size: 2, rule: "two_sites", spreads: true)], "vm"), Is.Null,
                "règle d'un pool à 2 copies : elle ne placerait peut-être pas la 3e (pool sous-dimensionné), ou deux copies dans un site");

            CephOsdHostDto Host(string name, string site) => new() { Name = name, Site = site, Osds = [Osd(name[^1] - '0') with { Host = name }] };
            var overview = Overview([]) with
            {
                Installed = true, Health = "HEALTH_OK", Hosts = [Host("pve1", "dc1"), Host("pve2", "dc2"), Host("pve3", "dc3")],
                Pools = [Pool("vm") with { BytesUsed = 3 }, Pool("data") with { BytesUsed = 4 }, Pool("ok", rule: "wilco_sites_1", spreads: true) with { DeviceClass = "ssd" }]
            };
            var (ceph, setup, _) = Services(overview);
            setup.SpreadPoolsAsync(default!, default, default!, default).ReturnsForAnyArgs(Job());
            var fix = new CephPoolSitesHealthFix(ceph, setup);

            var diagnosis = await fix.DiagnoseAsync(Context("dc", HealthCheckIds.CephPoolSites, subject: "vm"), CancellationToken.None);
            await fix.ApplyAsync(Context("dc", HealthCheckIds.CephPoolSites, subject: "vm") with { Shown = CephHealthFixRules.SpreadAll }, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(diagnosis.PoolSites!.Pools.Select(p => (p.Pool, p.Rule)), Is.EqualTo(new[] { ("data", "wilco_sites_1"), ("vm", "wilco_sites_1") }));
                Assert.That(diagnosis.PoolSites.Create, Is.Empty, "règle déjà dans la carte (un pool s'en sert)");
                Assert.That(diagnosis.PoolSites.Bytes, Is.EqualTo(7));
                Assert.That((diagnosis.Gesture, diagnosis.Blocker, diagnosis.Shown), Is.EqualTo((Messages.CephFix_Gesture_SpreadAll, (string?)null, CephHealthFixRules.SpreadOneByOne)));
            });
            await setup.Received(1).SpreadPoolsAsync("dc", false, AppUser.System, Arg.Any<CancellationToken>());
        }

        async Task OsdFix_WhenTheServiceIsBlocked_ShouldUnblockIt()
        {
            var (ceph, setup, settings) = Services(Overview([Osd(0), Osd(1, "down")], Pool("vm")), Failure("osd.1", CephFailureCause.SystemdBlocked, true));
            await new CephOsdHealthFix(ceph, setup, settings, TimeProvider.System, new MemoryRestartLog()).ApplyShownAsync(Context("dc-unblock", HealthCheckIds.CephOsd));
            await setup.Received(1).UnblockAsync("dc-unblock", "osd.1", AppUser.System, false, Arg.Any<CancellationToken>());
        }

        void OsdIdsIn_WhenCephCitesOsds_ShouldReadThemOnce() =>
            Assert.That(CephHealthFixRules.OsdIdsIn("osd.3 observed slow operation indications in BlueStore · osd.12 · osd.3"), Is.EqualTo(new[] { 3, 12 }));
    }
}

/// <summary>Log of restarted OSDs kept in memory (the real one is in the database, <see cref="CephRestartLog" />).</summary>
internal sealed class MemoryRestartLog : ICephRestartLog
{
    private readonly Dictionary<(string, int), DateTimeOffset> _At = [];

    public Task<DateTimeOffset?> LastAsync(string datacenterId, int osdId, CancellationToken ct) =>
        Task.FromResult<DateTimeOffset?>(_At.TryGetValue((datacenterId, osdId), out var at) ? at : null);

    public Task MarkAsync(string datacenterId, int osdId, DateTimeOffset at, CancellationToken ct)
    {
        _At[(datacenterId, osdId)] = at;
        return Task.CompletedTask;
    }
}
