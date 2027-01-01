using Wilco.Connecteur.Proxmox;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Auth;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>"Node and host" actions of Health: pure core, then diagnosis and application of each action.</summary>
[TestFixture]
public sealed class HealthFixNoeudTests
{
    private static HealthFixContext Context(string check, string? subject, IReadOnlyList<HealthItemDto>? items = null) =>
        new(AppUser.System, "dc1", new HealthFindingDto { Category = "c", Title = "t", Detail = "d", Check = check, Subject = subject, Items = items ?? [] });

    private static GuestSummary Guest(int id, string node, double cpu, long mem, bool running = true, string? lockName = null) => new()
    {
        DatacenterId = "dc1", DatacenterName = "dc", VmId = id, Name = $"vm{id}", Node = node, Status = running ? "running" : "stopped", CpuUsage = cpu, CpuCores = 2, MemUsed = mem,
        Lock = lockName
    };

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("EntryPointFix_WhenTheDeadFallbackUrlIsAPbsServer_ShouldPauseItAndKeepItInTheList", EntryPointFix_WhenTheDeadFallbackUrlIsAPbsServer_ShouldPauseItAndKeepItInTheList),
            ("EntryPointFix_WhenNoUrlAnswersAndTheIpmiSaysOff_ShouldNameTheNodesVerdictAndPowerTheOffOneOn", EntryPointFix_WhenNoUrlAnswersAndTheIpmiSaysOff_ShouldNameTheNodesVerdictAndPowerTheOffOneOn),
            ("NodeIoWait_WhenTheBusiestGuestHasOnlySharedDisks_ShouldSayMigratingWontHelpAndNeverMigrate", NodeIoWait_WhenTheBusiestGuestHasOnlySharedDisks_ShouldSayMigratingWontHelpAndNeverMigrate),
            ("NodeIoWait_WhenAGuestDoesTheMostIo_ShouldMigrateItToTheRecommendedNode", NodeIoWait_WhenAGuestDoesTheMostIo_ShouldMigrateItToTheRecommendedNode),
            ("NodeLoadMigrate_WhenATargetIsRecommended_ShouldMigrateTheHeaviestGuestThere", NodeLoadMigrate_WhenATargetIsRecommended_ShouldMigrateTheHeaviestGuestThere),
            ("NodeLoadMigrate_WhenTheOnlyTargetHasAnotherCpu_ShouldBlockAndSayColdOnly", NodeLoadMigrate_WhenTheOnlyTargetHasAnotherCpu_ShouldBlockAndSayColdOnly),
            ("NodeIoWait_WhenTheOnlyTargetHasAnotherCpu_ShouldBlockAndSayColdOnly", NodeIoWait_WhenTheOnlyTargetHasAnotherCpu_ShouldBlockAndSayColdOnly),
            ("NodeOffline_WhenTheIpmiSaysOnAndTheNodeIsMute_ShouldPowerCycleAndSayTheVmsGoDown", NodeOffline_WhenTheIpmiSaysOnAndTheNodeIsMute_ShouldPowerCycleAndSayTheVmsGoDown),
            ("NodeOffline_WhenTheMuteNodeHoldsVmsOfUnknownStatus_ShouldRefuseThePowerCycleNamingThem", NodeOffline_WhenTheMuteNodeHoldsVmsOfUnknownStatus_ShouldRefuseThePowerCycleNamingThem),
            ("NodeOffline_WhenTheNodeStillAnswersOrShowsRunningVms_ShouldRefuseThePowerCycle", NodeOffline_WhenTheNodeStillAnswersOrShowsRunningVms_ShouldRefuseThePowerCycle),
            ("NodeIoWait_WhenNoGuestDoesIo_ShouldDiagnoseTheHostWithoutGesture", NodeIoWait_WhenNoGuestDoesIo_ShouldDiagnoseTheHostWithoutGesture),
            ("NodeOffline_WhenTheNodeIsMissingFromTheProxmoxList_ShouldRefuseThePowerCycle", NodeOffline_WhenTheNodeIsMissingFromTheProxmoxList_ShouldRefuseThePowerCycle),
            ("SystemDiskClean_WhenTheNodeIsMute_ShouldBlockAndNeverRunAlone", SystemDiskClean_WhenTheNodeIsMute_ShouldBlockAndNeverRunAlone),
            ("NodeOffline_WhenThePowerCanBeSwitchedOn_ShouldPowerOnThroughTheService", NodeOffline_WhenThePowerCanBeSwitchedOn_ShouldPowerOnThroughTheService),
            ("NodeOffline_WhenTheNodeIsInMaintenance_ShouldNotOfferToPowerItOn", NodeOffline_WhenTheNodeIsInMaintenance_ShouldNotOfferToPowerItOn),
            ("NodeLoadMigrate_WhenNoTargetHasRoom_ShouldBlockAndNeverMigrate", NodeLoadMigrate_WhenNoTargetHasRoom_ShouldBlockAndNeverMigrate),
            ("NodeLoadMigrate_WhenTheHeaviestHasNoRoom_ShouldOfferTheNextGuestThatFits", async () =>
            {
                var inventory = Substitute.For<IInventoryService>();
                var guests = Substitute.For<IGuestOperationsService>();
                inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Guest(1, "n1", 0.5, 20), Guest(2, "n1", 0.5, 10)]);
                guests.GetMigrationPlanAsync("dc1", 1, Arg.Any<CancellationToken>()).Returns(new MigrationPlanDto { SourceNode = "n1", Candidates = [new MigrationCandidate { Node = "n2" }] });
                guests.GetMigrationPlanAsync("dc1", 2, Arg.Any<CancellationToken>()).Returns(new MigrationPlanDto { SourceNode = "n1", Candidates = [new MigrationCandidate { Node = "n3", Recommended = true }] });
                var diagnosis = await new NodeLoadMigrateFix(inventory, guests).DiagnoseAsync(Context("node-ram", "n1"), CancellationToken.None);
                Assert.That(diagnosis.Blocker, Is.Null);
                Assert.That(diagnosis.TargetLabel, Does.EndWith("→ n3"));
            }),
            ("Migrate_WhenALocalDiskIsOnAStorageMissingOnTheTarget_ShouldAskTheArrivalStorageAndPassTheChoice", Migrate_WhenALocalDiskIsOnAStorageMissingOnTheTarget_ShouldAskTheArrivalStorageAndPassTheChoice),
            ("Migrate_WhenNoStorageOfTheTargetCanTakeTheLocalDisks_ShouldBlockAndNeverMigrate", Migrate_WhenNoStorageOfTheTargetCanTakeTheLocalDisks_ShouldBlockAndNeverMigrate),
            ("NodeLoadMigrate_WhenThePeakIsPast_ShouldPickTheGuestHeaviestAtThatMoment", NodeLoadMigrate_WhenThePeakIsPast_ShouldPickTheGuestHeaviestAtThatMoment),
            ("NodeLoadMigrate_WhenAVmLeftTheNodeAfterThePeak_ShouldSayHandledUntilANewPeakIsMeasured", NodeLoadMigrate_WhenAVmLeftTheNodeAfterThePeak_ShouldSayHandledUntilANewPeakIsMeasured),
            ("HostTimezones_WhenTwoZonesAreTied_ShouldLetThePersonChooseTheTarget", HostTimezones_WhenTwoZonesAreTied_ShouldLetThePersonChooseTheTarget),
            ("NodeOffline_WhenCardIsMissingUnreadOrOn_ShouldBlockWithoutGesture", NodeOffline_WhenCardIsMissingUnreadOrOn_ShouldBlockWithoutGesture),
            ("HostTimezones_WhenTheItemsDiffer_ShouldNameTheNodesToAlign", HostTimezones_WhenTheItemsDiffer_ShouldNameTheNodesToAlign),
            ("PowerCycleRefusal_WhenTheNodeIsMissingOnlineOrOffline_ShouldRefuseOnlyAnOfflineListedNodeNever", () => { PowerCycleRefusal_WhenTheNodeIsMissingOnlineOrOffline_ShouldRefuseOnlyAnOfflineListedNodeNever(); return Task.CompletedTask; }),
            ("BusiestDiskAndDu_WhenRead_ShouldGiveTheBusiestDiskAndTheSizeInBytes", () => { BusiestDiskAndDu_WhenRead_ShouldGiveTheBusiestDiskAndTheSizeInBytes(); return Task.CompletedTask; }),
            ("HeaviestIo_WhenGuestsReadAndWrite_ShouldPickTheHighestRecentRateAndSkipUnreadOrIdle", () => { HeaviestIo_WhenGuestsReadAndWrite_ShouldPickTheHighestRecentRateAndSkipUnreadOrIdle(); return Task.CompletedTask; }),
            ("ColdRestartType_WhenRedfishOffersPowerCycleOrOnlyForceRestart_ShouldPickTheColdestAndNeverAGracefulOne", () => { ColdRestartType_WhenRedfishOffersPowerCycleOrOnlyForceRestart_ShouldPickTheColdestAndNeverAGracefulOne(); return Task.CompletedTask; }),
            ("Heaviest_WhenCpuOrRam_ShouldSkipStoppedLockedAndOtherNodes", () => { Heaviest_WhenCpuOrRam_ShouldSkipStoppedLockedAndOtherNodes(); return Task.CompletedTask; }),
            ("Promote_WhenThePrimaryIsDead_ShouldPutTheFirstAnsweringFallbackFirstAndKeepTheOldOne", () => { Promote_WhenThePrimaryIsDead_ShouldPutTheFirstAnsweringFallbackFirstAndKeepTheOldOne(); return Task.CompletedTask; }),
            ("Registry_WhenTheNodeFixesAreRegistered_ShouldCoverTheirChecks", () => { Registry_WhenTheNodeFixesAreRegistered_ShouldCoverTheirChecks(); return Task.CompletedTask; }),
            ("MajorityTimezone_WhenOneNodeDiffers_ShouldPickTheMostFrequentAndListTheOthers", () => { MajorityTimezone_WhenOneNodeDiffers_ShouldPickTheMostFrequentAndListTheOthers(); return Task.CompletedTask; }),
            ("Promote_WhenThePrimaryAnswersOrNothingDoes_ShouldChangeNothing", () => { Promote_WhenThePrimaryAnswersOrNothingDoes_ShouldChangeNothing(); return Task.CompletedTask; }),
            ("MajorityTimezone_WhenTied_ShouldPickTheFirstAlphabetically", () => { MajorityTimezone_WhenTied_ShouldPickTheFirstAlphabetically(); return Task.CompletedTask; }));

        async Task EntryPointFix_WhenTheDeadFallbackUrlIsAPbsServer_ShouldPauseItAndKeepItInTheList()
        {
            var pbs = new DatacenterRecord
            {
                Id = "dc1", Name = "pbs1", Kind = EndpointKind.Pbs, ApiUrl = "http://a.test:8007", FallbackUrls = ["http://b.test:8007"], TokenId = "t@pbs!x", TokenSecret = "s"
            };
            var datacenters = Substitute.For<IDatacenterRepository>();
            var pbsServers = Substitute.For<IPbsServerRepository>();
            pbsServers.GetAsync("dc1", Arg.Any<CancellationToken>()).Returns(pbs);
            var client = DirectProxmox.Client(new ProxmoxConnection
                {
                    DatacenterId = "dc1", DatacenterName = "pbs1", ApiUrl = pbs.ApiUrl, TokenId = pbs.TokenId, TokenSecret = "s", VerifyTls = true
                }, new HttpClient(new DeadHost("b.test")) { Timeout = Timeout.InfiniteTimeSpan },
                new EntryFailover([pbs.ApiUrl, "http://b.test:8007"], TimeProvider.System), (_, _) => Task.CompletedTask, NullLogger.Instance, TimeSpan.FromSeconds(5));
            var clients = Substitute.For<IProxmoxClientFactory>();
            clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(client);
            var settings = Substitute.For<ISettingsService>();
            settings.GetInteger(HealthSettings.EntryPointProbeSeconds).Returns(5);
            settings.GetInteger(HealthSettings.EntryPointPauseHours).Returns(48);
            var health = Substitute.For<IHealthService>();
            var fix = new EntryPointFix(datacenters, pbsServers, clients, Substitute.For<IInventoryService>(), settings, Substitute.For<IAuditService>(), TimeProvider.System, health);
            var context = Context(HealthCheckIds.EntryPoint, "http://b.test:8007");
            context = context with { Finding = context.Finding with { Key = "pbs1|entry-point|b" } };

            var diagnosis = await fix.DiagnoseAsync(context, CancellationToken.None);
            await fix.ApplyShownAsync(context);

            Assert.That(diagnosis.Blocker, Is.Null);
            Assert.That(diagnosis.Gesture, Is.EqualTo("Mettre en pause l'URL"));
            await health.Received(1).PauseAsync(AppUser.System, "pbs1|entry-point|b", TimeSpan.FromHours(48), Arg.Any<CancellationToken>());
            await pbsServers.DidNotReceiveWithAnyArgs().UpdateAsync(default!, default);
            await datacenters.DidNotReceiveWithAnyArgs().UpdateAsync(default!, default);
        }

        async Task EntryPointFix_WhenNoUrlAnswersAndTheIpmiSaysOff_ShouldNameTheNodesVerdictAndPowerTheOffOneOn()
        {
            var dc = new DatacenterRecord
            {
                Id = "dc1", Name = "dc", ApiUrl = "https://n1.test:8006", FallbackUrls = ["https://n2.test:8006"], TokenId = "t@pam!x", TokenSecret = "s"
            };
            var datacenters = Substitute.For<IDatacenterRepository>();
            datacenters.GetAsync("dc1", Arg.Any<CancellationToken>()).Returns(dc);
            var client = DirectProxmox.Client(new ProxmoxConnection
                {
                    DatacenterId = "dc1", DatacenterName = "dc", ApiUrl = dc.ApiUrl, TokenId = dc.TokenId, TokenSecret = "s", VerifyTls = true
                }, new HttpClient(new DeadHost("n1.test", "n2.test")) { Timeout = Timeout.InfiniteTimeSpan },
                new EntryFailover([dc.ApiUrl, "https://n2.test:8006"], TimeProvider.System), (_, _) => Task.CompletedTask, NullLogger.Instance, TimeSpan.FromSeconds(5));
            var clients = Substitute.For<IProxmoxClientFactory>();
            clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(client);
            var settings = Substitute.For<ISettingsService>();
            settings.GetInteger(HealthSettings.EntryPointProbeSeconds).Returns(5);
            var hardware = Substitute.For<INodeHardwareService>();
            hardware.NodesWithCardAsync("dc1", Arg.Any<CancellationToken>()).Returns(new HashSet<string> { "n1", "n2" });
            var card = new ManagementCardDto { DatacenterId = "dc1", Node = "n1", Address = "10.0.0.1", Username = "u" };
            hardware.GetAsync("dc1", "n1", Arg.Any<CancellationToken>()).Returns(new NodeHardwareDto { Card = card, Read = true, Power = HostPowerState.Off, CanPowerOn = true });
            hardware.GetAsync("dc1", "n2", Arg.Any<CancellationToken>()).Returns(new NodeHardwareDto { Card = card with { Node = "n2" }, Read = true, Power = HostPowerState.On });
            var reach = new PingOnly("n2.test");
            var fix = new EntryPointFix(datacenters, Substitute.For<IPbsServerRepository>(), clients, Substitute.For<IInventoryService>(), settings, Substitute.For<IAuditService>(),
                TimeProvider.System, null, hardware, reach);
            var context = Context(HealthCheckIds.DatacenterUnreachable, null);

            var diagnosis = await fix.DiagnoseAsync(context, CancellationToken.None);
            await fix.ApplyAsync(context with { Shown = diagnosis.Shown }, CancellationToken.None);

            Assert.That(diagnosis.Cause, Does.Contain("n1 (n1.test) est éteint").And.Contain("n2 (n2.test) répond au ping mais pas sur le port 8006"));
            Assert.That(diagnosis.Gesture, Is.EqualTo("Allumer"));
            Assert.That(diagnosis.TargetLabel, Is.EqualTo("n1"));
            await hardware.Received(1).PowerOnAsync("dc1", "n1", AppUser.System, Arg.Any<CancellationToken>());
            await hardware.DidNotReceive().PowerOnAsync("dc1", "n2", Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
        }

        async Task NodeIoWait_WhenTheBusiestGuestHasOnlySharedDisks_ShouldSayMigratingWontHelpAndNeverMigrate()
        {
            var inventory = Substitute.For<IInventoryService>();
            var guests = Substitute.For<IGuestOperationsService>();
            inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Guest(2, "n1", 0.9, 10)]);
            guests.GetRrdAsync("dc1", 2, "hour", Arg.Any<CancellationToken>()).Returns([Io(0, 3e7, 1e7)]);
            guests.GetMigrationPlanAsync("dc1", 2, Arg.Any<CancellationToken>()).Returns(new MigrationPlanDto { SourceNode = "n1", Candidates = [new MigrationCandidate { Node = "n3", Recommended = true }] });
            var fix = new NodeIoWaitFix(inventory, guests, new FixedStorage(new StorageIoReading([], false)), Substitute.For<ISettingsService>());

            var diagnosis = await fix.DiagnoseAsync(Context("node-iowait", "n1"), CancellationToken.None);

            Assert.That(diagnosis.Gesture, Is.Null);
            Assert.That(diagnosis.Blocker, Does.Contain("vm2").And.Contain("stockage partagé"));
            Assert.That(async () => await fix.ApplyAsync(Context("node-iowait", "n1"), CancellationToken.None), Throws.InstanceOf<Wilco.Api.Exceptions.ApiException>());
            await guests.DidNotReceiveWithAnyArgs().MigrateAsync(default!, default, default!, default!, default);
        }

        async Task NodeIoWait_WhenAGuestDoesTheMostIo_ShouldMigrateItToTheRecommendedNode()
        {
            var inventory = Substitute.For<IInventoryService>();
            var guests = Substitute.For<IGuestOperationsService>();
            inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Guest(1, "n1", 0.9, 10), Guest(2, "n1", 0.1, 10)]);
            guests.GetRrdAsync("dc1", 1, "hour", Arg.Any<CancellationToken>()).Returns([Io(0, 1e5, 0)]);
            guests.GetRrdAsync("dc1", 2, "hour", Arg.Any<CancellationToken>()).Returns([Io(0, 3e7, 1e7)]);
            var storage = new FixedStorage(new StorageIoReading([new LiveStorageMeasures { Name = "sdb", WriteBytes = 4e7 }], false));
            guests.GetMigrationPlanAsync("dc1", 2, Arg.Any<CancellationToken>()).Returns(new MigrationPlanDto { SourceNode = "n1", LocalDisks = ["scsi0"], Candidates = [new MigrationCandidate { Node = "n3", Recommended = true }] });
            var fix = new NodeIoWaitFix(inventory, guests, storage, Substitute.For<ISettingsService>());

            var diagnosis = await fix.DiagnoseAsync(Context("node-iowait", "n1"), CancellationToken.None);
            Assert.That(diagnosis.TargetLabel, Is.EqualTo("vm2 → n3"));
            Assert.That(diagnosis.Cause, Does.Contain("sdb").And.Contain("vm2"));
            await fix.ApplyAsync(Context("node-iowait", "n1") with { Shown = diagnosis.Shown }, CancellationToken.None);
            await guests.Received(1).MigrateAsync("dc1", 2, Arg.Is<MigrateRequest>(r => r.TargetNode == "n3" && r.Online), AppUser.System, Arg.Any<CancellationToken>());
        }

        // Running "host" VM, processor of another model on the advised node: Health only migrates live, so not there.
        async Task NodeLoadMigrate_WhenTheOnlyTargetHasAnotherCpu_ShouldBlockAndSayColdOnly()
        {
            var inventory = Substitute.For<IInventoryService>();
            var guests = Substitute.For<IGuestOperationsService>();
            inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Guest(2, "n1", 0.9, 10)]);
            guests.GetMigrationPlanAsync("dc1", 2, Arg.Any<CancellationToken>()).Returns(new MigrationPlanDto
            {
                SourceNode = "n1", Candidates = [new MigrationCandidate { Node = "n3", Recommended = true, CpuDiffers = true }]
            });
            var fix = new NodeLoadMigrateFix(inventory, guests);

            var diagnosis = await fix.DiagnoseAsync(Context("node-ram", "n1"), CancellationToken.None);
            Assert.That(diagnosis.Blocker, Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Sante_Fix_Migrate_ColdOnly, "vm2")));
            Assert.That(async () => await fix.ApplyAsync(Context("node-ram", "n1"), CancellationToken.None), Throws.InstanceOf<Wilco.Api.Exceptions.ApiException>());
            await guests.DidNotReceiveWithAnyArgs().MigrateAsync(default!, default, default!, default!, default);
        }

        async Task NodeIoWait_WhenTheOnlyTargetHasAnotherCpu_ShouldBlockAndSayColdOnly()
        {
            var inventory = Substitute.For<IInventoryService>();
            var guests = Substitute.For<IGuestOperationsService>();
            inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Guest(2, "n1", 0.1, 10)]);
            guests.GetRrdAsync("dc1", 2, "hour", Arg.Any<CancellationToken>()).Returns([Io(0, 3e7, 1e7)]);
            var storage = new FixedStorage(new StorageIoReading([new LiveStorageMeasures { Name = "sdb", WriteBytes = 4e7 }], false));
            guests.GetMigrationPlanAsync("dc1", 2, Arg.Any<CancellationToken>()).Returns(new MigrationPlanDto
            {
                SourceNode = "n1", LocalDisks = ["scsi0"], Candidates = [new MigrationCandidate { Node = "n3", Recommended = true, CpuDiffers = true }]
            });
            var fix = new NodeIoWaitFix(inventory, guests, storage, Substitute.For<ISettingsService>());

            var diagnosis = await fix.DiagnoseAsync(Context("node-iowait", "n1"), CancellationToken.None);
            Assert.That(diagnosis.Blocker, Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Sante_Fix_Migrate_ColdOnly, "vm2")));
            Assert.That(async () => await fix.ApplyAsync(Context("node-iowait", "n1"), CancellationToken.None), Throws.InstanceOf<Wilco.Api.Exceptions.ApiException>());
            await guests.DidNotReceiveWithAnyArgs().MigrateAsync(default!, default, default!, default!, default);
        }

        // Local disk on data-n1, absent from n3: the dialog asks for the destination storage, the choice goes into the migration
        // (validated again by MigrateAsync: none or an unknown one, refused); present on the target (shared): nothing to choose.
        async Task Migrate_WhenALocalDiskIsOnAStorageMissingOnTheTarget_ShouldAskTheArrivalStorageAndPassTheChoice()
        {
            foreach (var shared in new[] { false, true })
            {
                var (inventory, guests) = LocalDiskOnN1(["ceph-vm", "local-n3"], shared);
                var load = new NodeLoadMigrateFix(inventory, guests);
                var io = new NodeIoWaitFix(inventory, guests, new FixedStorage(new StorageIoReading([], false)), Substitute.For<ISettingsService>());
                foreach (var (fix, check) in new (IHealthFix, string)[] { (load, "node-ram"), (io, "node-iowait") })
                {
                    guests.ClearReceivedCalls();
                    var diagnosis = await fix.DiagnoseAsync(Context(check, "n1"), CancellationToken.None);
                    if (shared)
                    {
                        Assert.That(diagnosis.Arrival, Is.Null, check);
                        await fix.ApplyAsync(Context(check, "n1") with { Shown = HealthFixArrival.With(diagnosis.Shown, "ceph-vm") }, CancellationToken.None);
                        await guests.Received(1).MigrateAsync("dc1", 2, Arg.Is<MigrateRequest>(r => r.TargetStorage == null), AppUser.System, Arg.Any<CancellationToken>());
                        continue;
                    }

                    Assert.That(diagnosis.Blocker, Is.Null, check);
                    Assert.That(diagnosis.Arrival!.Node, Is.EqualTo("n3"));
                    Assert.That(diagnosis.Arrival.Missing, Is.EqualTo(new[] { "data-n1" }));
                    Assert.That(diagnosis.Arrival.Storages.Select(x => x.Storage), Is.EqualTo(new[] { "ceph-vm", "local-n3" }));
                    Assert.That(async () => await fix.ApplyAsync(Context(check, "n1") with { Shown = HealthFixArrival.With("1>n3", "ceph-vm") }, CancellationToken.None),
                        Throws.InstanceOf<ApiException>(), "autre plan que celui montré");
                    await fix.ApplyAsync(Context(check, "n1") with { Shown = HealthFixArrival.With(diagnosis.Shown, "ceph-vm") }, CancellationToken.None);
                    await guests.Received(1).MigrateAsync("dc1", 2, Arg.Is<MigrateRequest>(r => r.TargetNode == "n3" && r.TargetStorage == "ceph-vm"), AppUser.System,
                        Arg.Any<CancellationToken>());
                }
            }
        }

        async Task Migrate_WhenNoStorageOfTheTargetCanTakeTheLocalDisks_ShouldBlockAndNeverMigrate()
        {
            var (inventory, guests) = LocalDiskOnN1([], false);
            var fix = new NodeLoadMigrateFix(inventory, guests);

            var diagnosis = await fix.DiagnoseAsync(Context("node-ram", "n1"), CancellationToken.None);
            Assert.That(diagnosis.Blocker, Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Sante_Fix_Migrate_NoArrival, "n3", "vm2")));
            Assert.That(async () => await fix.ApplyAsync(Context("node-ram", "n1") with { Shown = diagnosis.Shown }, CancellationToken.None), Throws.InstanceOf<ApiException>());
            await guests.DidNotReceiveWithAnyArgs().MigrateAsync(default!, default, default!, default!, default);
        }

        async Task NodeLoadMigrate_WhenATargetIsRecommended_ShouldMigrateTheHeaviestGuestThere()
        {
            var inventory = Substitute.For<IInventoryService>();
            var guests = Substitute.For<IGuestOperationsService>();
            inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Guest(1, "n1", 0.1, 10), Guest(2, "n1", 0.9, 10)]);
            guests.GetMigrationPlanAsync("dc1", 2, Arg.Any<CancellationToken>()).Returns(new MigrationPlanDto
            {
                SourceNode = "n1", Candidates = [new MigrationCandidate { Node = "n2", Recommended = false }, new MigrationCandidate { Node = "n3", Recommended = true }]
            });
            guests.MigrateAsync("dc1", 2, Arg.Any<MigrateRequest>(), AppUser.System, Arg.Any<CancellationToken>()).Returns(new OperationResult());
            var fix = new NodeLoadMigrateFix(inventory, guests);

            var diagnosis = await fix.DiagnoseAsync(Context("node-cpu", "n1"), CancellationToken.None);
            Assert.That(diagnosis.TargetLabel, Is.EqualTo("vm2 → n3"));
            // Without what the dialog showed (or with another plan), the migration is refused.
            Assert.That(async () => await fix.ApplyAsync(Context("node-cpu", "n1") with { Shown = "1>n2" }, CancellationToken.None), Throws.InstanceOf<ApiException>());
            await fix.ApplyAsync(Context("node-cpu", "n1") with { Shown = diagnosis.Shown }, CancellationToken.None);
            await guests.Received(1).MigrateAsync("dc1", 2, Arg.Is<MigrateRequest>(r => r.TargetNode == "n3" && r.Online), AppUser.System, Arg.Any<CancellationToken>());
        }

        async Task NodeOffline_WhenTheIpmiSaysOnAndTheNodeIsMute_ShouldPowerCycleAndSayTheVmsGoDown()
        {
            var hardware = Substitute.For<INodeHardwareService>();
            hardware.GetAsync("dc1", "n1", Arg.Any<CancellationToken>()).Returns(CardOn());
            var inventory = Substitute.For<IInventoryService>();
            inventory.GetNodesAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([new NodeSummary { DatacenterId = "dc1", DatacenterName = "dc", Name = "n1", Status = "offline" }]);
            inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Guest(1, "n1", 0, 0, running: false), Guest(2, "n2", 0.5, 10)]);
            var fix = new NodeOfflineFix(hardware, inventory);

            var diagnosis = await fix.DiagnoseAsync(Context("node-offline", "n1"), CancellationToken.None);
            Assert.That(diagnosis.Gesture, Is.EqualTo("Redémarrer par l'IPMI"));
            Assert.That(diagnosis.Cause, Does.Contain("tombent"));
            // Dialog opened on "Power on", node powered on in the meantime → never a cold restart.
            Assert.That(async () => await fix.ApplyAsync(Context("node-offline", "n1") with { Shown = "on" }, CancellationToken.None), Throws.InstanceOf<ApiException>());
            await hardware.DidNotReceiveWithAnyArgs().PowerCycleAsync(default!, default!, default!, default);
            await fix.ApplyAsync(Context("node-offline", "n1") with { Shown = diagnosis.Shown }, CancellationToken.None);
            await hardware.Received(1).PowerCycleAsync("dc1", "n1", AppUser.System, Arg.Any<CancellationToken>());
            await hardware.DidNotReceiveWithAnyArgs().PowerOnAsync(default!, default!, default!, default);
        }

        async Task NodeOffline_WhenTheMuteNodeHoldsVmsOfUnknownStatus_ShouldRefuseThePowerCycleNamingThem()
        {
            // A node cut off from the cluster but powered on shows its VMs as "unknown"; they may be running, a cold restart would cut them dead.
            var hardware = Substitute.For<INodeHardwareService>();
            hardware.GetAsync("dc1", "n1", Arg.Any<CancellationToken>()).Returns(CardOn());
            var inventory = Substitute.For<IInventoryService>();
            inventory.GetNodesAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([new NodeSummary { DatacenterId = "dc1", DatacenterName = "dc", Name = "n1", Status = "offline" }]);
            inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>())
                .Returns([Guest(8, "n1", 0, 0) with { Status = "unknown" }, Guest(9, "n1", 0, 0, running: false)]);
            var fix = new NodeOfflineFix(hardware, inventory);

            var blocker = (await fix.DiagnoseAsync(Context("node-offline", "n1"), CancellationToken.None)).Blocker;
            Assert.That(blocker, Does.Contain("vm8").And.Not.Contain("vm9"));
            Assert.That(async () => await fix.ApplyAsync(Context("node-offline", "n1"), CancellationToken.None), Throws.InstanceOf<ApiException>());
            await hardware.DidNotReceiveWithAnyArgs().PowerCycleAsync(default!, default!, default!, default);
        }

        async Task NodeOffline_WhenTheNodeStillAnswersOrShowsRunningVms_ShouldRefuseThePowerCycle()
        {
            var hardware = Substitute.For<INodeHardwareService>();
            hardware.GetAsync("dc1", "n1", Arg.Any<CancellationToken>()).Returns(CardOn());
            var inventory = Substitute.For<IInventoryService>();
            inventory.GetNodesAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([new NodeSummary { DatacenterId = "dc1", DatacenterName = "dc", Name = "n1", Status = "online" }]);
            var fix = new NodeOfflineFix(hardware, inventory);
            Assert.That((await fix.DiagnoseAsync(Context("node-offline", "n1"), CancellationToken.None)).Blocker, Does.Contain("répond encore"));

            inventory.GetNodesAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([new NodeSummary { DatacenterId = "dc1", DatacenterName = "dc", Name = "n1", Status = "offline" }]);
            inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Guest(7, "n1", 0.5, 10)]);
            Assert.That((await fix.DiagnoseAsync(Context("node-offline", "n1"), CancellationToken.None)).Blocker, Does.Contain("vm7"));
            Assert.That(async () => await fix.ApplyAsync(Context("node-offline", "n1"), CancellationToken.None), Throws.InstanceOf<ApiException>());
            await hardware.DidNotReceiveWithAnyArgs().PowerCycleAsync(default!, default!, default!, default);
        }

        async Task NodeIoWait_WhenNoGuestDoesIo_ShouldDiagnoseTheHostWithoutGesture()
        {
            var inventory = Substitute.For<IInventoryService>();
            var guests = Substitute.For<IGuestOperationsService>();
            inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Guest(1, "n1", 0.9, 10)]);
            guests.GetRrdAsync("dc1", 1, "hour", Arg.Any<CancellationToken>()).Returns([Io(0, 0, 0)]);
            var fix = new NodeIoWaitFix(inventory, guests, new FixedStorage(null), Substitute.For<ISettingsService>());
            var diagnosis = await fix.DiagnoseAsync(Context("node-iowait", "n1"), CancellationToken.None);
            Assert.That(diagnosis.Gesture, Is.Null);
            Assert.That(diagnosis.Blocker, Does.Contain("hôte"));
            Assert.That(async () => await fix.ApplyAsync(Context("node-iowait", "n1"), CancellationToken.None), Throws.InstanceOf<ApiException>());
            await guests.DidNotReceiveWithAnyArgs().MigrateAsync(default!, default, default!, default!, default);
        }

        async Task NodeOffline_WhenTheNodeIsMissingFromTheProxmoxList_ShouldRefuseThePowerCycle()
        {
            var hardware = Substitute.For<INodeHardwareService>();
            hardware.GetAsync("dc1", "n1", Arg.Any<CancellationToken>()).Returns(CardOn());
            var inventory = Substitute.For<IInventoryService>();
            inventory.GetNodesAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([new NodeSummary { DatacenterId = "dc1", DatacenterName = "dc", Name = "n2", Status = "online" }]);
            inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([]);
            var fix = new NodeOfflineFix(hardware, inventory);

            Assert.That((await fix.DiagnoseAsync(Context("node-offline", "n1"), CancellationToken.None)).Blocker, Does.Contain("n1"));
            Assert.That(async () => await fix.ApplyAsync(Context("node-offline", "n1"), CancellationToken.None), Throws.InstanceOf<ApiException>());
            await hardware.DidNotReceiveWithAnyArgs().PowerCycleAsync(default!, default!, default!, default);
        }

        async Task SystemDiskClean_WhenTheNodeIsMute_ShouldBlockAndNeverRunAlone()
        {
            var inventory = Substitute.For<IInventoryService>();
            inventory.GetDatacenterAsync("dc1", Arg.Any<CancellationToken>()).Returns<DatacenterRecord>(_ => throw ApiException.InvalidState("muet"));
            var settings = Substitute.For<ISettingsService>();
            settings.GetInteger(global::Entities.Settings.HealthSettings.SysCleanJournalMb).Returns(200);
            var fix = new SystemDiskCleanFix(inventory, null!, settings);
            Assert.That((await fix.DiagnoseAsync(Context("node-peak-disk", "n1"), CancellationToken.None)).Blocker, Is.Not.Null);
            Assert.That(fix.IsSafeAuto, Is.False);
            Assert.That(async () => await fix.ApplyAsync(Context("node-peak-disk", "n1"), CancellationToken.None), Throws.InstanceOf<Wilco.Api.Exceptions.ApiException>());
        }

        async Task NodeOffline_WhenTheNodeIsInMaintenance_ShouldNotOfferToPowerItOn()
        {
            var hardware = Substitute.For<INodeHardwareService>();
            hardware.GetAsync("dc1", "n1", Arg.Any<CancellationToken>()).Returns(new NodeHardwareDto
            {
                Card = new ManagementCardDto { DatacenterId = "dc1", Node = "n1", Address = "10.0.0.1", Username = "u" }, Read = true, CanPowerOn = true, Maintenance = "Maintenance of n1"
            });
            var fix = new NodeOfflineFix(hardware, Substitute.For<IInventoryService>());
            var diagnosis = await fix.DiagnoseAsync(Context("node-offline", "n1"), CancellationToken.None);
            Assert.That(diagnosis.Gesture, Is.Null);
            Assert.That(diagnosis.Blocker, Does.Contain("Maintenance of n1"));
            Assert.That(async () => await fix.ApplyAsync(Context("node-offline", "n1"), CancellationToken.None), Throws.InstanceOf<ApiException>());
            await hardware.DidNotReceiveWithAnyArgs().PowerOnAsync(default!, default!, default!, default);
        }

        async Task NodeOffline_WhenThePowerCanBeSwitchedOn_ShouldPowerOnThroughTheService()
        {
            var hardware = Substitute.For<INodeHardwareService>();
            hardware.GetAsync("dc1", "n1", Arg.Any<CancellationToken>()).Returns(new NodeHardwareDto { Card = new ManagementCardDto { DatacenterId = "dc1", Node = "n1", Address = "10.0.0.1", Username = "u" }, Read = true, CanPowerOn = true });
            var fix = new NodeOfflineFix(hardware, Substitute.For<IInventoryService>());
            var diagnosis = await fix.DiagnoseAsync(Context("node-offline", "n1"), CancellationToken.None);
            Assert.That(diagnosis.Gesture, Is.EqualTo("Allumer").And.Not.Null);
            Assert.That(fix.IsSafeAuto, Is.False, "un nœud peut être éteint exprès");
            await fix.ApplyAsync(Context("node-offline", "n1") with { Shown = diagnosis.Shown }, CancellationToken.None);
            await hardware.Received(1).PowerOnAsync("dc1", "n1", AppUser.System, Arg.Any<CancellationToken>());
        }

        async Task NodeLoadMigrate_WhenNoTargetHasRoom_ShouldBlockAndNeverMigrate()
        {
            var inventory = Substitute.For<IInventoryService>();
            var guests = Substitute.For<IGuestOperationsService>();
            inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Guest(1, "n1", 0.5, 10)]);
            guests.GetMigrationPlanAsync("dc1", 1, Arg.Any<CancellationToken>()).Returns(new MigrationPlanDto { SourceNode = "n1", Candidates = [new MigrationCandidate { Node = "n2" }] });
            var fix = new NodeLoadMigrateFix(inventory, guests);
            var blocked = await fix.DiagnoseAsync(Context("node-peak-ram", "n1"), CancellationToken.None);
            Assert.That(blocked.Blocker, Is.Not.Null);
            Assert.That(blocked.Gesture, Is.Not.Null, "la ligne montre le geste grisé (ou « Libérer la RAM »), pas un lien seul");
            Assert.That(async () => await fix.ApplyAsync(Context("node-peak-ram", "n1"), CancellationToken.None), Throws.InstanceOf<Wilco.Api.Exceptions.ApiException>());
            await guests.DidNotReceiveWithAnyArgs().MigrateAsync(default!, default, default!, default!, default);
        }

        async Task NodeLoadMigrate_WhenThePeakIsPast_ShouldPickTheGuestHeaviestAtThatMoment()
        {
            var inventory = Substitute.For<IInventoryService>();
            var guests = Substitute.For<IGuestOperationsService>();
            var settings = Substitute.For<ISettingsService>();
            settings.GetInteger(HealthSettings.NodePeakHours).Returns(24);
            // vm1 is the most demanding now, but it was vm2 that loaded the node at the time of the peak.
            inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Guest(1, "n1", 0.9, 10), Guest(2, "n1", 0.1, 10)]);
            guests.GetMigrationPlanAsync("dc1", Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(new MigrationPlanDto
            {
                SourceNode = "n1", Candidates = [new MigrationCandidate { Node = "n3", Recommended = true }]
            });
            guests.MigrateAsync("dc1", 2, Arg.Any<MigrateRequest>(), AppUser.System, Arg.Any<CancellationToken>()).Returns(new OperationResult());
            var peaks = new UsagePeakCache(settings, TimeProvider.System);
            var peakAt = DateTimeOffset.UtcNow.AddHours(-3).ToUnixTimeSeconds();
            UsageSample[] Series(double atPeak, double later) => [new(peakAt, atPeak, 4), new(peakAt + 3600, later, 4)];
            peaks.Set("dc1", new DatacenterHistory(DateTimeOffset.UtcNow, new Dictionary<string, NodeHistory> { ["n1"] = new(Series(3.8, 0.4), Series(1, 1), Series(1, 1)) },
                new Dictionary<string, IReadOnlyList<UsageSample>>(), new Dictionary<int, GuestHistory>
                {
                    [1] = new(Series(0.1, 3), Series(1, 1)),
                    [2] = new(Series(3.5, 0.2), Series(1, 1))
                }));
            var fix = new NodeLoadMigrateFix(inventory, guests, peaks, settings);

            Assert.That(fix.Checks, Does.Contain("node-ram"));
            Assert.That((await fix.DiagnoseAsync(Context("node-peak-cpu", "n1"), CancellationToken.None)).TargetLabel, Is.EqualTo("vm2 → n3"));
            Assert.That((await fix.DiagnoseAsync(Context("node-cpu", "n1"), CancellationToken.None)).TargetLabel, Is.EqualTo("vm1 → n3"), "un point de l'instant garde la plus gourmande du moment");
            await fix.ApplyAsync(Context("node-peak-cpu", "n1") with { Shown = "2>n3" }, CancellationToken.None);
            await guests.Received(1).MigrateAsync("dc1", 2, Arg.Is<MigrateRequest>(r => r.TargetNode == "n3"), AppUser.System, Arg.Any<CancellationToken>());
        }

        async Task NodeLoadMigrate_WhenAVmLeftTheNodeAfterThePeak_ShouldSayHandledUntilANewPeakIsMeasured()
        {
            var inventory = Substitute.For<IInventoryService>();
            var guests = Substitute.For<IGuestOperationsService>();
            var settings = Substitute.For<ISettingsService>();
            settings.GetInteger(HealthSettings.NodePeakHours).Returns(24);
            settings.GetInteger(HealthSettings.NodePeakRamPercent).Returns(90);
            inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Guest(1, "n1", 0.2, 20), Guest(2, "n1", 0.1, 10)]);
            guests.GetMigrationPlanAsync("dc1", Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(new MigrationPlanDto
            {
                SourceNode = "n1", Candidates = [new MigrationCandidate { Node = "n3", Recommended = true }]
            });
            var peakAt = DateTimeOffset.UtcNow.AddHours(-5).ToUnixTimeSeconds();
            var movedAt = peakAt + 600;
            var audits = Substitute.For<IAuditRepository>();
            audits.QueryAsync(Arg.Is<AuditQuery>(q => q.Action == AuditActions.Migrate && q.DatacenterId == "dc1"), Arg.Any<CancellationToken>()).Returns(new AuditPage
            {
                Items = [new AuditEntryDto { Action = AuditActions.Migrate, Timestamp = DateTimeOffset.FromUnixTimeSeconds(movedAt), Success = true, TaskStatus = "OK", Details = "n1 → n3; online=True" }]
            });
            var peaks = new UsagePeakCache(settings, TimeProvider.System);
            void Mem(params (long At, double Used)[] points) => peaks.Set("dc1", new DatacenterHistory(DateTimeOffset.UtcNow,
                new Dictionary<string, NodeHistory> { ["n1"] = new([], [.. points.Select(p => new UsageSample(p.At, p.Used, 4))], []) },
                new Dictionary<string, IReadOnlyList<UsageSample>>(), new Dictionary<int, GuestHistory>()));
            var fix = new NodeLoadMigrateFix(inventory, guests, peaks, settings, audits);

            // Peak at 97%, a VM gone 10 min later, nothing above the threshold since: settled, waiting for a new measurement.
            Mem((peakAt, 3.9), (peakAt + 1800, 3.0), (movedAt + 3600, 2.0));
            var handled = await fix.DiagnoseAsync(Context("node-peak-ram", "n1"), CancellationToken.None);
            Assert.Multiple(() =>
            {
                Assert.That(handled.Gesture, Is.Null, "plus rien de proposé");
                Assert.That(handled.Blocker, Does.Contain("n1"));
                Assert.That(handled.Cause, Is.EqualTo(handled.Blocker));
            });
            Assert.That(async () => await fix.ApplyAsync(Context("node-peak-ram", "n1"), CancellationToken.None), Throws.InstanceOf<ApiException>());
            await guests.DidNotReceiveWithAnyArgs().MigrateAsync(default!, default, default!, default!, default);
            Assert.That((await fix.DiagnoseAsync(Context("node-ram", "n1"), CancellationToken.None)).Gesture, Is.Not.Null, "un point de l'instant n'est pas concerné");

            // New peak measured after the action: the action comes back.
            Mem((peakAt, 3.9), (peakAt + 1800, 3.0), (movedAt + 3600, 3.8));
            Assert.That((await fix.DiagnoseAsync(Context("node-peak-ram", "n1"), CancellationToken.None)).Gesture, Is.EqualTo(Messages.Sante_Fix_Migrate_Gesture));
        }

        async Task HostTimezones_WhenTwoZonesAreTied_ShouldLetThePersonChooseTheTarget()
        {
            var items = new[] { "n1:Europe/Paris", "n2:Europe/Paris", "n3:UTC", "n4:UTC" }
                .Select(x => new HealthItemDto { Label = x.Split(':')[0], Note = x.Split(':')[1] }).ToList();
            var fix = new HostTimezonesFix(null!, null!, null!);
            var byDefault = await fix.DiagnoseAsync(Context("host-timezones", null, items), CancellationToken.None);
            var chosen = await fix.DiagnoseAsync(Context("host-timezones", null, items) with { Shown = "UTC" }, CancellationToken.None);
            Assert.Multiple(() =>
            {
                Assert.That(byDefault.Zones, Is.EqualTo(new[] { "Europe/Paris", "UTC" }));
                Assert.That((byDefault.Shown, byDefault.TargetLabel), Is.EqualTo(("Europe/Paris", "n3\nn4")), "à égalité : le premier par ordre alphabétique, dit et modifiable");
                Assert.That((chosen.Shown, chosen.TargetLabel), Is.EqualTo(("UTC", "n1\nn2")));
                Assert.That(NodeFixRules.TargetTimezone(new Dictionary<string, string> { ["n1"] = "UTC", ["n2"] = "UTC", ["n3"] = "Europe/Paris" }, "Europe/Paris", out var stale), Is.EqualTo("UTC"));
                Assert.That(stale, Is.True, "un choix qui n'est plus à égalité est refusé");
            });
            Assert.That(async () => await new HostTimezonesFix(null!, null!, null!).ApplyAsync(Context("host-timezones", null, items) with { Shown = "Asia/Tokyo" }, CancellationToken.None),
                Throws.InstanceOf<Wilco.Api.Exceptions.ApiException>());
        }

        async Task NodeOffline_WhenCardIsMissingUnreadOrOn_ShouldBlockWithoutGesture()
        {
            var hardware = Substitute.For<INodeHardwareService>();
            var fix = new NodeOfflineFix(hardware, Substitute.For<IInventoryService>());
            hardware.GetAsync("dc1", "n1", Arg.Any<CancellationToken>()).Returns(new NodeHardwareDto());
            Assert.That((await fix.DiagnoseAsync(Context("node-offline", "n1"), CancellationToken.None)).Gesture, Is.Null);
            Assert.That((await fix.DiagnoseAsync(Context("node-offline", "n1"), CancellationToken.None)).Blocker, Is.Not.Null);
            Assert.That(async () => await fix.ApplyAsync(Context("node-offline", "n1"), CancellationToken.None), Throws.InstanceOf<Wilco.Api.Exceptions.ApiException>());
            await hardware.DidNotReceiveWithAnyArgs().PowerOnAsync(default!, default!, default!, default);
        }

        async Task HostTimezones_WhenTheItemsDiffer_ShouldNameTheNodesToAlign()
        {
            var fix = new HostTimezonesFix(Substitute.For<IInventoryService>(), null!, null!);
            var items = new[] { new HealthItemDto { Label = "a", Note = "UTC" }, new HealthItemDto { Label = "b", Note = "Europe/Paris" }, new HealthItemDto { Label = "c", Note = "Europe/Paris" } };
            var diagnosis = await fix.DiagnoseAsync(Context("host-timezones", null, items), CancellationToken.None);
            Assert.That(diagnosis.Gesture, Is.Not.Null);
            Assert.That(diagnosis.TargetLabel, Is.EqualTo("a"));
            Assert.That(diagnosis.Cause, Does.Contain("Europe/Paris"));
        }

        void PowerCycleRefusal_WhenTheNodeIsMissingOnlineOrOffline_ShouldRefuseOnlyAnOfflineListedNodeNever()
        {
            NodeSummary[] nodes = [new() { DatacenterId = "dc1", DatacenterName = "dc", Name = "n1", Status = "offline" }, new() { DatacenterId = "dc1", DatacenterName = "dc", Name = "n2", Status = "online" }];
            Assert.That(NodeHardwareRules.PowerCycleRefusal(nodes, "n1"), Is.Null);
            Assert.That(NodeHardwareRules.PowerCycleRefusal(nodes, "n2"), Does.Contain("répond encore"));
            Assert.That(NodeHardwareRules.PowerCycleRefusal(nodes, "n3"), Does.Contain("n3"));
            Assert.That(NodeHardwareRules.PowerCycleRefusal([], "n1"), Is.Not.Null);
        }

        void BusiestDiskAndDu_WhenRead_ShouldGiveTheBusiestDiskAndTheSizeInBytes()
        {
            var reading = new StorageIoReading([new LiveStorageMeasures { Name = "sda", ReadBytes = 1e6 }, new LiveStorageMeasures { Name = "nvme0n1", WriteBytes = 5e6 }], false);
            Assert.That(NodeFixRules.BusiestDisk(reading)?.Name, Is.EqualTo("nvme0n1"));
            Assert.That(NodeFixRules.BusiestDisk(null), Is.Null);
        }

        void HeaviestIo_WhenGuestsReadAndWrite_ShouldPickTheHighestRecentRateAndSkipUnreadOrIdle()
        {
            var result = NodeFixRules.HeaviestIo([(Guest(1, "n1", 0, 0), [Io(0, 9e9, 0), Io(1, 1e6, 0)]), (Guest(2, "n1", 0, 0), [Io(0, 0, 0), Io(1, 2e6, 2e6)]),
                (Guest(3, "n1", 0, 0), null), (Guest(4, "n1", 0, 0), [Io(0, 0, 0)])], lastPoints: 1);
            Assert.That(result?.Guest.VmId, Is.EqualTo(2));
            Assert.That(result?.BytesPerSecond, Is.EqualTo(4e6));
            Assert.That(NodeFixRules.HeaviestIo([(Guest(4, "n1", 0, 0), [Io(0, 0, 0)])], 10), Is.Null);
        }

        void ColdRestartType_WhenRedfishOffersPowerCycleOrOnlyForceRestart_ShouldPickTheColdestAndNeverAGracefulOne()
        {
            Assert.That(NodeHardwareRules.ColdRestartType(["GracefulRestart", "ForceRestart", "PowerCycle"]), Is.EqualTo("PowerCycle"));
            Assert.That(NodeHardwareRules.ColdRestartType(["On", "ForceRestart"]), Is.EqualTo("ForceRestart"));
            Assert.That(NodeHardwareRules.ColdRestartType(["On", "GracefulRestart"]), Is.Null);
            Assert.That(NodeHardwareRules.ColdRestartType([]), Is.EqualTo("PowerCycle"));
        }

        void Heaviest_WhenCpuOrRam_ShouldSkipStoppedLockedAndOtherNodes()
        {
            GuestSummary[] guests = [Guest(1, "n1", 0.2, 900), Guest(2, "n1", 0.9, 100), Guest(3, "n1", 1.0, 100, running: false), Guest(4, "n1", 1.0, 100, lockName: "backup"), Guest(5, "n2", 1.0, 5000)];
            Assert.That(NodeFixRules.Heaviest(guests, "n1", NodeLoadKind.Cpu)!.VmId, Is.EqualTo(2));
            Assert.That(NodeFixRules.Heaviest(guests, "n1", NodeLoadKind.Ram)!.VmId, Is.EqualTo(1));
            Assert.That(NodeFixRules.Heaviest(guests, "n3", NodeLoadKind.Cpu), Is.Null);
        }

        void Promote_WhenThePrimaryIsDead_ShouldPutTheFirstAnsweringFallbackFirstAndKeepTheOldOne()
        {
            EntryPointProbe[] probes = [new("https://a", 0, "refused"), new("https://b", 1, "timeout"), new("https://c", 2, null)];
            var result = NodeFixRules.Promote("https://a", ["https://b", "https://c"], probes);
            Assert.That(result!.Value.Api, Is.EqualTo("https://c"));
            Assert.That(result.Value.Fallbacks, Is.EqualTo(new[] { "https://a", "https://b" }));
        }

        void Registry_WhenTheNodeFixesAreRegistered_ShouldCoverTheirChecks()
        {
            foreach (var check in new[] { "node-offline", "node-cpu", "node-iowait", "node-peak-cpu", "node-peak-ram", "node-peak-disk", "host-timezones", "entry-point", "dc-unreachable" })
                Assert.That(new[] { new NodeOfflineFix(null!, null!).Checks, new NodeLoadMigrateFix(null!, null!).Checks, new NodeIoWaitFix(null!, null!, null!, null!).Checks,
                    new SystemDiskCleanFix(null!, null!, null!).Checks, new HostTimezonesFix(null!, null!, null!).Checks,
                    new EntryPointFix(null!, null!, null!, null!, null!, null!, TimeProvider.System).Checks }.SelectMany(c => c), Does.Contain(check));
        }

        void MajorityTimezone_WhenOneNodeDiffers_ShouldPickTheMostFrequentAndListTheOthers()
        {
            var zones = new Dictionary<string, string> { ["a"] = "Europe/Paris", ["b"] = "UTC", ["c"] = "Europe/Paris" };
            Assert.That(NodeFixRules.MajorityTimezone(zones), Is.EqualTo("Europe/Paris"));
            Assert.That(NodeFixRules.NodesToAlign(zones, "Europe/Paris"), Is.EqualTo(new[] { "b" }));
        }

        void Promote_WhenThePrimaryAnswersOrNothingDoes_ShouldChangeNothing()
        {
            Assert.That(NodeFixRules.Promote("https://a", ["https://b"], [new("https://a", 0, null), new("https://b", 1, "x")]), Is.Null);
            Assert.That(NodeFixRules.Promote("https://a", ["https://b"], [new("https://a", 0, "x"), new("https://b", 1, "x")]), Is.Null);
        }

        void MajorityTimezone_WhenTied_ShouldPickTheFirstAlphabetically() =>
            Assert.That(NodeFixRules.MajorityTimezone(new Dictionary<string, string> { ["a"] = "UTC", ["b"] = "Europe/Paris" }), Is.EqualTo("Europe/Paris"));
    }

    /// <summary>VM 2 (the most demanding, the only one reading and writing) of n1, local disk on data-n1; n3 advised with these possible
    /// storages.</summary>
    private static (IInventoryService Inventory, IGuestOperationsService Guests) LocalDiskOnN1(string[] choices, bool onTarget)
    {
        var inventory = Substitute.For<IInventoryService>();
        var guests = Substitute.For<IGuestOperationsService>();
        inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Guest(2, "n1", 0.9, 10)]);
        inventory.GetStoragesAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns(
            [.. new[] { "n1", "n3" }.Where(n => onTarget || n == "n1").Select(n => new StorageSummary { DatacenterId = "dc1", Storage = "data-n1", Node = n, Active = true })]);
        guests.GetRrdAsync("dc1", 2, "hour", Arg.Any<CancellationToken>()).Returns([Io(0, 3e7, 1e7)]);
        guests.GetMigrationPlanAsync("dc1", 2, Arg.Any<CancellationToken>()).Returns(new MigrationPlanDto
        {
            SourceNode = "n1", LocalDisks = ["scsi0"], LocalStorages = ["data-n1"],
            Candidates = [new MigrationCandidate
            {
                Node = "n3", Recommended = true, TargetStorages = choices,
                StorageChoices = [.. choices.Select(c => new StorageSummary { DatacenterId = "dc1", Storage = c, Node = "n3", Active = true })]
            }]
        });
        return (inventory, guests);
    }

    private static NodeHardwareDto CardOn() => new()
    {
        Card = new ManagementCardDto { DatacenterId = "dc1", Node = "n1", Address = "10.0.0.1", Username = "u" }, Read = true, Power = HostPowerState.On
    };

    /// <summary>Fixed "disk-io" reading (the interface is internal: no NSubstitute substitute).</summary>
    private sealed class FixedStorage(StorageIoReading? reading) : IStorageIoReader
    {
        public Task<StorageIoReading?> ReadAsync(DatacenterRecord datacenter, string node, int seconds, CancellationToken ct) => Task.FromResult(reading);
    }

    private static RrdPoint Io(int minute, double read, double write) => new() { Time = DateTimeOffset.UnixEpoch.AddMinutes(minute), DiskRead = read, DiskWrite = write };

    /// <summary>Only the given host answers ping; no port answers.</summary>
    private sealed class PingOnly(string host) : INodeReachability
    {
        public Task<ReachResult> PingAsync(string address, TimeSpan timeout, CancellationToken ct) => Task.FromResult(new ReachResult(address == host));

        public Task<ReachResult> ConnectAsync(string address, int port, TimeSpan timeout, CancellationToken ct) => Task.FromResult(new ReachResult(false));
    }

    private sealed class DeadHost(params string[] hosts) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            hosts.Contains(request.RequestUri!.Host)
                ? throw new HttpRequestException("refused")
                : Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("{\"data\":{\"version\":\"3.2\"}}") });
    }

    [Test]
    public async Task AllumerRefuseSiLePlanAChange()
    {
        // The dialog showed "n1" to be powered on; at click time, the reread plan is different (a URL answers again, another node is off): refusal,
        // nothing is powered on.
        var dc = new DatacenterRecord { Id = "dc1", Name = "dc", ApiUrl = "https://n1.test:8006", FallbackUrls = ["https://n2.test:8006"], TokenId = "t@pam!x", TokenSecret = "s" };
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAsync("dc1", Arg.Any<CancellationToken>()).Returns(dc);
        var client = DirectProxmox.Client(new ProxmoxConnection
            {
                DatacenterId = "dc1", DatacenterName = "dc", ApiUrl = dc.ApiUrl, TokenId = dc.TokenId, TokenSecret = "s", VerifyTls = true
            }, new HttpClient(new DeadHost("n1.test", "n2.test")) { Timeout = Timeout.InfiniteTimeSpan },
            new EntryFailover([dc.ApiUrl, "https://n2.test:8006"], TimeProvider.System), (_, _) => Task.CompletedTask, NullLogger.Instance, TimeSpan.FromSeconds(5));
        var clients = Substitute.For<IProxmoxClientFactory>();
        clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(client);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(HealthSettings.EntryPointProbeSeconds).Returns(5);
        var hardware = Substitute.For<INodeHardwareService>();
        hardware.NodesWithCardAsync("dc1", Arg.Any<CancellationToken>()).Returns(new HashSet<string> { "n1", "n2" });
        var card = new ManagementCardDto { DatacenterId = "dc1", Node = "n1", Address = "10.0.0.1", Username = "u" };
        hardware.GetAsync("dc1", "n1", Arg.Any<CancellationToken>()).Returns(new NodeHardwareDto { Card = card, Read = true, Power = HostPowerState.Off, CanPowerOn = true });
        hardware.GetAsync("dc1", "n2", Arg.Any<CancellationToken>()).Returns(new NodeHardwareDto { Card = card with { Node = "n2" }, Read = true, Power = HostPowerState.On });
        var fix = new EntryPointFix(datacenters, Substitute.For<IPbsServerRepository>(), clients, Substitute.For<IInventoryService>(), settings, Substitute.For<IAuditService>(),
            TimeProvider.System, null, hardware, new PingOnly("n2.test"));
        var context = Context(HealthCheckIds.DatacenterUnreachable, null);

        var diagnosis = await fix.DiagnoseAsync(context, CancellationToken.None);

        Assert.That(diagnosis.Shown, Is.EqualTo("n1"), "la fenêtre garde ce qu'elle a montré");
        Assert.That(async () => await fix.ApplyAsync(context with { Shown = "n2" }, CancellationToken.None), Throws.InstanceOf<Wilco.Api.Exceptions.ApiException>(),
            "le plan relu n'est pas celui qui a été montré");
        Assert.That(async () => await fix.ApplyAsync(context with { Shown = null }, CancellationToken.None), Throws.InstanceOf<Wilco.Api.Exceptions.ApiException>());
        await hardware.DidNotReceiveWithAnyArgs().PowerOnAsync(default!, default!, default!, default);
        await fix.ApplyAsync(context with { Shown = diagnosis.Shown }, CancellationToken.None);
        await hardware.Received(1).PowerOnAsync("dc1", "n1", AppUser.System, Arg.Any<CancellationToken>());
    }
}
