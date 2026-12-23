using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Configuring Ceph and actions on an OSD: state of a node read from the Proxmox response, free, orphan or shared disks, choices
///     suggested by default, validation, order of operations and commands, disk of an OSD, health required to recreate it.
/// </summary>
[TestFixture]
public sealed class CephSetupRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("RecreateReasons_WhenSomethingIsNotSafe_ShouldGiveEveryReasonBeforeAnyGesture", RecreateReasons_WhenSomethingIsNotSafe_ShouldGiveEveryReasonBeforeAnyGesture),
            ("Actions_ShouldInstallThenInitOnTheFirstMonitorThenMonitorsManagersAndOsdsNodeByNode", Actions_ShouldInstallThenInitOnTheFirstMonitorThenMonitorsManagersAndOsdsNodeByNode),
            ("HealthIssues_WhenPgsAreNotSaneOrAnotherOsdIsDown_ShouldSayIt", HealthIssues_WhenPgsAreNotSaneOrAnotherOsdIsDown_ShouldSayIt),
            ("Actions_WhenThePoolIsWanted_ShouldCreateItLastOnAMonitor", Actions_WhenThePoolIsWanted_ShouldCreateItLastOnAMonitor),
            ("RunningCephJob_WhenAnOsdActionSetupOrNodeMaintenanceRuns_ShouldBlockEveryOtherCephOperation", RunningCephJob_WhenAnOsdActionSetupOrNodeMaintenanceRuns_ShouldBlockEveryOtherCephOperation),
            ("Validate_WhenAnOrphanDiskIsSafeToWipe_ShouldAcceptItAndWipeItBeforeTheOsd", Validate_WhenAnOrphanDiskIsSafeToWipe_ShouldAcceptItAndWipeItBeforeTheOsd),
            ("Validate_WhenSomethingNoLongerFits_ShouldSayWhy", Validate_WhenSomethingNoLongerFits_ShouldSayWhy),
            ("SharedDiskIds_WhenTheSameDiskIsSeenOnTwoNodes_ShouldExcludeIt", SharedDiskIds_WhenTheSameDiskIsSeenOnTwoNodes_ShouldExcludeIt),
            ("OsdBySsh_ShouldNeedTheKeyAJoinedNodeAndAScriptThatCanUpdateItself", OsdBySsh_ShouldNeedTheKeyAJoinedNodeAndAScriptThatCanUpdateItself),
            ("NeedsBackIn_ShouldPutTheOsdBackOnlyIfItIsStillThere", NeedsBackIn_ShouldPutTheOsdBackOnlyIfItIsStillThere),
            ("IsNewOsd_ShouldOnlySeeAnOsdThatIsNotTheDestroyedOne", IsNewOsd_ShouldOnlySeeAnOsdThatIsNotTheDestroyedOne),
            ("Actions_WhenCephIsPartlyInPlace_ShouldNotRedoWhatExists", Actions_WhenCephIsPartlyInPlace_ShouldNotRedoWhatExists),
            ("FillAfterOut_WhenTheOsdLeaves_ShouldSpreadAllTheUsedSpaceOnTheOthers", FillAfterOut_WhenTheOsdLeaves_ShouldSpreadAllTheUsedSpaceOnTheOthers),
            ("OsdWayNote_ShouldSayBeforeLaunchHowOsdsAreCreated", OsdWayNote_ShouldSayBeforeLaunchHowOsdsAreCreated),
            ("WithProposals_WhenSomeRolesExist_ShouldOnlyCompleteUpToTheWantedCount", WithProposals_WhenSomeRolesExist_ShouldOnlyCompleteUpToTheWantedCount),
            ("Validate_WhenManagersOrAPoolComeWithoutAnyMonitor_ShouldRefuse", Validate_WhenManagersOrAPoolComeWithoutAnyMonitor_ShouldRefuse),
            ("WithProposals_WhenNoRoleExists_ShouldProposeInstallEverywhereAndThreeMonitorsAndManagers", WithProposals_WhenNoRoleExists_ShouldProposeInstallEverywhereAndThreeMonitorsAndManagers),
            ("PoolSize_WhenFewHostsCarryOsds_ShouldNotAskForMoreCopiesThanHosts", PoolSize_WhenFewHostsCarryOsds_ShouldNotAskForMoreCopiesThanHosts),
            ("Commands_WhenRestartingOrRecreating_ShouldUseNooutAndWaitForTheOsdToBeEmptied", Commands_WhenRestartingOrRecreating_ShouldUseNooutAndWaitForTheOsdToBeEmptied),
            ("IsBack_WhenTheRestartTaskSucceededButTheOsdIsDown_ShouldWaitForUpAndIn", IsBack_WhenTheRestartTaskSucceededButTheOsdIsDown_ShouldWaitForUpAndIn),
            ("OrphanOsd_WhenTheDiskNamesAnOsdTheClusterDoesNotHave_ShouldReportIt", OrphanOsd_WhenTheDiskNamesAnOsdTheClusterDoesNotHave_ShouldReportIt),
            ("Validate_WhenDisksAreChecked_ShouldNotAskForAName", Validate_WhenDisksAreChecked_ShouldNotAskForAName),
            ("Validate_WhenTheRequestFitsThePlan_ShouldAcceptIt", Validate_WhenTheRequestFitsThePlan_ShouldAcceptIt),
            ("RestartReasons_WhenCephSaysTheStopIsNotSafe_ShouldRefuseUnlessTheOsdIsAlreadyDown", RestartReasons_WhenCephSaysTheStopIsNotSafe_ShouldRefuseUnlessTheOsdIsAlreadyDown),
            ("StopReasons_WhenTheOsdIsDownOrTheStopIsNotSafe_ShouldRefuse", StopReasons_WhenTheOsdIsDownOrTheStopIsNotSafe_ShouldRefuse),
            ("StartReasons_WhenTheOsdIsRunning_ShouldRefuse", StartReasons_WhenTheOsdIsRunning_ShouldRefuse),
            ("Commands_WhenStoppingOrStarting_ShouldOnlyStopOrUnblockThenStart", Commands_WhenStoppingOrStarting_ShouldOnlyStopOrUnblockThenStart),
            ("IsFinal_WhenAStepFails_ShouldStillTryToUnsetNooutPutTheOsdBackInAndStartIt", IsFinal_WhenAStepFails_ShouldStillTryToUnsetNooutPutTheOsdBackInAndStartIt),
            ("OsdsOn_WhenProxmoxGivesOsdidAndItsList_ShouldPreferTheListAndDropMinusOne", OsdsOn_WhenProxmoxGivesOsdidAndItsList_ShouldPreferTheListAndDropMinusOne),
            ("IsInitialized_WhenOneNodeIsInitialized_ShouldSayTheClusterIs", IsInitialized_WhenOneNodeIsInitialized_ShouldSayTheClusterIs),
            ("OsdDisk_WhenTheDiskListNamesTheOsd_ShouldTakeItsDisk", OsdDisk_WhenTheDiskListNamesTheOsd_ShouldTakeItsDisk),
            ("Readiness_WhenThereAreReasons_ShouldListThemAll", Readiness_WhenThereAreReasons_ShouldListThemAll),
            ("StateOf_WhenProxmoxAnswersTheStatus_ShouldTellWhereCephStands (null, CephNodeState.Ready)", () => StateOf_WhenProxmoxAnswersTheStatus_ShouldTellWhereCephStands(null, CephNodeState.Ready)),
            ("""StateOf_WhenProxmoxAnswersTheStatus_ShouldTellWhereCephStands ("binary not installed: /usr/bin/ceph-mon", CephNodeState.NotInstalled)""", () => StateOf_WhenProxmoxAnswersTheStatus_ShouldTellWhereCephStands("binary not installed: /usr/bin/ceph-mon", CephNodeState.NotInstalled)),
            ("""StateOf_WhenProxmoxAnswersTheStatus_ShouldTellWhereCephStands ("pveceph configuration not initialized - missing '/etc/pve/ceph.conf'", CephNodeState.Installed)""", () => StateOf_WhenProxmoxAnswersTheStatus_ShouldTellWhereCephStands("pveceph configuration not initialized - missing '/etc/pve/ceph.conf'", CephNodeState.Installed)),
            ("""StateOf_WhenProxmoxAnswersTheStatus_ShouldTellWhereCephStands ("ceph not fully configured - missing '/etc/pve/priv/ceph.client.admin.keyring'", CephNodeState.Initialized)""", () => StateOf_WhenProxmoxAnswersTheStatus_ShouldTellWhereCephStands("ceph not fully configured - missing '/etc/pve/priv/ceph.client.admin.keyring'", CephNodeState.Initialized)),
            ("""StateOf_WhenProxmoxAnswersTheStatus_ShouldTellWhereCephStands ("Permission check failed (/, Sys.Audit)", CephNodeState.Unknown)""", () => StateOf_WhenProxmoxAnswersTheStatus_ShouldTellWhereCephStands("Permission check failed (/, Sys.Audit)", CephNodeState.Unknown)),
            ("IsFreeDisk_WhenProxmoxListsTheDisk_ShouldKeepOnlyUnusedOnes (null, null, true)", () => IsFreeDisk_WhenProxmoxListsTheDisk_ShouldKeepOnlyUnusedOnes(null, null, true)),
            ("""IsFreeDisk_WhenProxmoxListsTheDisk_ShouldKeepOnlyUnusedOnes ("", -1, true)""", () => IsFreeDisk_WhenProxmoxListsTheDisk_ShouldKeepOnlyUnusedOnes("", -1, true)),
            ("""IsFreeDisk_WhenProxmoxListsTheDisk_ShouldKeepOnlyUnusedOnes ("LVM", null, false)""", () => IsFreeDisk_WhenProxmoxListsTheDisk_ShouldKeepOnlyUnusedOnes("LVM", null, false)),
            ("""IsFreeDisk_WhenProxmoxListsTheDisk_ShouldKeepOnlyUnusedOnes ("partitions", -1, false)""", () => IsFreeDisk_WhenProxmoxListsTheDisk_ShouldKeepOnlyUnusedOnes("partitions", -1, false)),
            ("IsFreeDisk_WhenProxmoxListsTheDisk_ShouldKeepOnlyUnusedOnes (null, 3, false)", () => IsFreeDisk_WhenProxmoxListsTheDisk_ShouldKeepOnlyUnusedOnes(null, 3, false)),
            ("""IsPoolName_WhenANameIsGiven_ShouldAcceptOnlyWhatCephAccepts ("ceph-vm", true)""", () => IsPoolName_WhenANameIsGiven_ShouldAcceptOnlyWhatCephAccepts("ceph-vm", true)),
            ("""IsPoolName_WhenANameIsGiven_ShouldAcceptOnlyWhatCephAccepts ("pool_1.a", true)""", () => IsPoolName_WhenANameIsGiven_ShouldAcceptOnlyWhatCephAccepts("pool_1.a", true)),
            ("""IsPoolName_WhenANameIsGiven_ShouldAcceptOnlyWhatCephAccepts ("", false)""", () => IsPoolName_WhenANameIsGiven_ShouldAcceptOnlyWhatCephAccepts("", false)),
            ("""IsPoolName_WhenANameIsGiven_ShouldAcceptOnlyWhatCephAccepts ("-pool", false)""", () => IsPoolName_WhenANameIsGiven_ShouldAcceptOnlyWhatCephAccepts("-pool", false)),
            ("""IsPoolName_WhenANameIsGiven_ShouldAcceptOnlyWhatCephAccepts ("pool vm", false)""", () => IsPoolName_WhenANameIsGiven_ShouldAcceptOnlyWhatCephAccepts("pool vm", false)),
            ("""OsdDisk_WhenOnlyTheTreeGivesTheDevice_ShouldKeepAWholeDiskOnly ("/dev/nvme2n1", "/dev/nvme2n1")""", () => OsdDisk_WhenOnlyTheTreeGivesTheDevice_ShouldKeepAWholeDiskOnly("/dev/nvme2n1", "/dev/nvme2n1")),
            ("""OsdDisk_WhenOnlyTheTreeGivesTheDevice_ShouldKeepAWholeDiskOnly ("/dev/sdf", "/dev/sdf")""", () => OsdDisk_WhenOnlyTheTreeGivesTheDevice_ShouldKeepAWholeDiskOnly("/dev/sdf", "/dev/sdf")),
            ("""OsdDisk_WhenOnlyTheTreeGivesTheDevice_ShouldKeepAWholeDiskOnly ("/dev/dm-3", null)""", () => OsdDisk_WhenOnlyTheTreeGivesTheDevice_ShouldKeepAWholeDiskOnly("/dev/dm-3", null)),
            ("""OsdDisk_WhenOnlyTheTreeGivesTheDevice_ShouldKeepAWholeDiskOnly ("/dev/sdf1", null)""", () => OsdDisk_WhenOnlyTheTreeGivesTheDevice_ShouldKeepAWholeDiskOnly("/dev/sdf1", null)),
            ("OsdDisk_WhenOnlyTheTreeGivesTheDevice_ShouldKeepAWholeDiskOnly (null, null)", () => OsdDisk_WhenOnlyTheTreeGivesTheDevice_ShouldKeepAWholeDiskOnly(null, null)),
            ("OsdName_WhenGivenAnId_ShouldBeTheNameToTypeBack", OsdName_WhenGivenAnId_ShouldBeTheNameToTypeBack));

        void RecreateReasons_WhenSomethingIsNotSafe_ShouldGiveEveryReasonBeforeAnyGesture()
        {
            static IReadOnlyList<string> Reasons(IReadOnlyList<string>? health = null, string? device = "/dev/sdc", int[]? onDisk = null, bool? separate = false,
                string[]? flags = null, double? fill = 0.6) =>
                CephSetupRules.RecreateReasons(5, health ?? [], device, onDisk ?? [5], separate, flags ?? [], fill, 0.85);

            Assert.Multiple(() =>
            {
                Assert.That(Reasons(), Is.Empty);
                Assert.That(Reasons(health: ["3 groupes de données pas sains"]), Is.EqualTo(new[] { "3 groupes de données pas sains" }));
                Assert.That(Reasons(device: null).Single(), Does.Contain("osd.5"));
                Assert.That(Reasons(device: "/dev/nvme0n1", onDisk: [4, 5]).Single(), Does.Contain("/dev/nvme0n1").And.Contain("plusieurs OSD"));
                Assert.That(Reasons(separate: true).Single(), Does.Contain("DB ou un WAL"));
                Assert.That(Reasons(separate: null).Single(), Does.Contain("illisibles"), "métadonnées illisibles : refus, jamais « pas de DB »");
                Assert.That(Reasons(flags: ["noout", "norecover", "nobackfill"]).Single(), Does.Contain("nobackfill, norecover").And.Not.Contain("noout"));
                Assert.That(Reasons(fill: 0.9).Single(), Does.Contain("90 %").And.Contain("85 %"));
                Assert.That(Reasons(health: ["Ceph illisible"], separate: null, flags: ["norebalance"]), Has.Count.EqualTo(3), "toutes les raisons");
            });
        }

        void Actions_ShouldInstallThenInitOnTheFirstMonitorThenMonitorsManagersAndOsdsNodeByNode()
        {
            var plan = Plan(Node("pve-01", disks: ["/dev/sdd", "/dev/sdc"]), Node("pve-02", disks: ["/dev/sdc"]), Node("pve-03"));
            var request = new CephSetupRequest
            {
                Install = ["pve-03", "pve-01", "pve-02"], Monitors = ["pve-02", "pve-01"], Managers = ["pve-01"],
                Disks = [Disk("pve-02", "/dev/sdc"), Disk("pve-01", "/dev/sdd"), Disk("pve-01", "/dev/sdc")]
            };

            var actions = CephSetupRules.Actions(request, plan);

            Assert.That(actions, Is.EqualTo(new[]
            {
                new CephSetupAction(CephSetupActionKind.Install, "pve-01"), new CephSetupAction(CephSetupActionKind.Install, "pve-02"),
                new CephSetupAction(CephSetupActionKind.Install, "pve-03"), new CephSetupAction(CephSetupActionKind.Init, "pve-01"),
                new CephSetupAction(CephSetupActionKind.Monitor, "pve-01"), new CephSetupAction(CephSetupActionKind.Monitor, "pve-02"),
                new CephSetupAction(CephSetupActionKind.Manager, "pve-01"), new CephSetupAction(CephSetupActionKind.Osd, "pve-01", "/dev/sdc"),
                new CephSetupAction(CephSetupActionKind.Osd, "pve-01", "/dev/sdd"), new CephSetupAction(CephSetupActionKind.Osd, "pve-02", "/dev/sdc")
            }));
        }

        void HealthIssues_WhenPgsAreNotSaneOrAnotherOsdIsDown_ShouldSayIt()
        {
            var healthy = Overview([Osd(1, true, true), Osd(5, false, true)], ("active+clean", 64));
            var degraded = Overview([Osd(1, true, true), Osd(5, false, false)], ("active+clean", 60), ("active+undersized+degraded", 4));

            Assert.Multiple(() =>
            {
                Assert.That(CephSetupRules.HealthIssues(healthy, 5), Is.Empty, "seul l'OSD visé est arrêté");
                Assert.That(CephSetupRules.HealthIssues(healthy, 1).Single(), Does.Contain("osd.5"));
                Assert.That(CephSetupRules.HealthIssues(degraded, 5), Is.Empty, "OSD visé seul hors service : ses PG dégradés sont attendus");
                Assert.That(CephSetupRules.HealthIssues(degraded, 1), Is.EqualTo(new[] { "4 groupes de données pas sains", "OSD hors service : osd.5" }),
                    "autre OSD hors service : refus, toutes les raisons");
                Assert.That(CephSetupRules.HealthIssues(Overview([Osd(5, false, false)], ("undersized+degraded+peered", 2)), 5).Single(),
                    Does.StartWith("2 groupes"), "PG non actifs : jamais acceptés");
                Assert.That(CephSetupRules.HealthIssues(new CephOverviewDto { Datacenter = Plan().Datacenter, Installed = true, Error = "timeout" }, 1),
                    Is.EqualTo(new[] { Messages.CephOsd_Health_Unreadable }));
            });
        }

        void Actions_WhenThePoolIsWanted_ShouldCreateItLastOnAMonitor()
        {
            var plan = Plan(Node("pve-01", CephNodeState.Ready), Node("pve-02", CephNodeState.Ready) with { Monitor = true }) with
            {
                Initialized = true, PoolName = "ceph-vm"
            };

            var actions = CephSetupRules.Actions(new CephSetupRequest { Managers = ["pve-01"], CreatePool = true }, plan);
            var none = CephSetupRules.Actions(new CephSetupRequest { CreatePool = true }, plan with { HasDataPool = true });

            Assert.Multiple(() =>
            {
                Assert.That(actions, Is.EqualTo(new[]
                {
                    new CephSetupAction(CephSetupActionKind.Manager, "pve-01"), new CephSetupAction(CephSetupActionKind.Pool, "pve-02", "ceph-vm")
                }));
                Assert.That(none, Is.Empty, "le cluster a déjà un pool");
            });
        }

        void RunningCephJob_WhenAnOsdActionSetupOrNodeMaintenanceRuns_ShouldBlockEveryOtherCephOperation()
        {
            static JobDto Job(string tool, string dc = "dc", JobState state = JobState.Running) =>
                new() { Id = tool, Tool = tool, Title = tool, DatacenterId = dc, DatacenterName = "DC", RequestedBy = "moi", State = state };

            Assert.Multiple(() =>
            {
                Assert.That(CephSetupRules.RunningCephJob([Job(ToolIds.CephOsd)], "dc")?.Id, Is.EqualTo(ToolIds.CephOsd));
                Assert.That(CephSetupRules.RunningCephJob([Job(ToolIds.CephSetup)], "dc")?.Id, Is.EqualTo(ToolIds.CephSetup));
                Assert.That(CephSetupRules.RunningCephJob([Job(ToolIds.Maintenance)], "dc")?.Id, Is.EqualTo(ToolIds.Maintenance));
                Assert.That(CephSetupRules.RunningCephJob([Job(ToolIds.NodeAdd)], "dc")?.Id, Is.EqualTo(ToolIds.NodeAdd), "ajout d'un nœud");
                Assert.That(CephSetupRules.RunningCephJob([Job(ToolIds.NodeRemove)], "dc")?.Id, Is.EqualTo(ToolIds.NodeRemove), "retrait d'un nœud");
                Assert.That(CephSetupRules.RunningCephJob([Job(ToolIds.Migration)], "dc"), Is.Null, "migration : pas Ceph");
                Assert.That(CephSetupRules.RunningCephJob([Job(ToolIds.CephOsd, "autre")], "dc"), Is.Null, "autre datacenter");
                Assert.That(CephSetupRules.RunningCephJob([Job(ToolIds.CephOsd, state: JobState.Ok)], "dc"), Is.Null, "terminé");
                // Base kept as long as no Ceph job of the datacenter starts or changes state; never during a Ceph job.
                // A migration (not Ceph) does not change the key.
                Assert.That(CephSetupRules.PlanCacheKey([Job(ToolIds.Migration, state: JobState.Ok)], "dc"),
                    Is.EqualTo(CephSetupRules.PlanCacheKey([Job(ToolIds.Migration, state: JobState.Ok), Job(ToolIds.CephOsd, "autre", JobState.Ok)], "dc")));
                Assert.That(CephSetupRules.PlanCacheKey([Job(ToolIds.Migration)], "dc"), Is.EqualTo(CephSetupRules.PlanCacheKey([Job(ToolIds.Migration, state: JobState.Ok)], "dc")));
                Assert.That(CephSetupRules.PlanCacheKey([Job(ToolIds.CephOsd, state: JobState.Warning)], "dc"),
                    Is.Not.EqualTo(CephSetupRules.PlanCacheKey([Job(ToolIds.CephOsd, state: JobState.Ok)], "dc")));
                Assert.That(CephSetupRules.PlanCacheKey([Job(ToolIds.CephOsd)], "dc"), Is.Null);
            });
        }

        void Validate_WhenAnOrphanDiskIsSafeToWipe_ShouldAcceptItAndWipeItBeforeTheOsd()
        {
            var safe = new CephOrphanDiskDto { DevPath = "/dev/sdd", OsdId = 7, VolumeGroup = "ceph-1a2b" };
            var unsafeOne = new CephOrphanDiskDto { DevPath = "/dev/sde", OsdId = 8, Reasons = ["Groupes LVM illisibles"] };
            var plan = Plan(Node("pve-01", CephNodeState.Ready, ["/dev/sdc"]) with { Monitor = true, OrphanDisks = [safe, unsafeOne] });
            var request = new CephSetupRequest { Disks = [Disk("pve-01", "/dev/sdc"), Disk("pve-01", "/dev/sdd")] };

            var actions = CephSetupRules.Actions(request, plan);

            Assert.Multiple(() =>
            {
                Assert.That(CephSetupRules.Validate(request, plan), Is.Null);
                Assert.That(actions.Select(a => (a.Device, a.Wipe)), Is.EqualTo(new[] { ((string?)"/dev/sdc", false), ("/dev/sdd", true) }));
                Assert.That(CephSetupRules.ErasedDisks(request), Is.EqualTo(2), "l'orphelin compte parmi les disques effacés");
                Assert.That(CephSetupRules.Validate(request with { Disks = [Disk("pve-01", "/dev/sde")] }, plan), Does.Contain("/dev/sde"),
                    "orphelin pas sûr : refusé");
            });
        }

        void Validate_WhenSomethingNoLongerFits_ShouldSayWhy()
        {
            var plan = Plan(Node("pve-01", disks: ["/dev/sdc"]), Node("pve-02", CephNodeState.Offline), Node("pve-03"));

            Assert.Multiple(() =>
            {
                Assert.That(CephSetupRules.Validate(new CephSetupRequest(), plan), Does.Contain("Rien à faire"));
                Assert.That(CephSetupRules.Validate(new CephSetupRequest { Install = ["pve-01"], Network = "172.21.10.0" }, plan), Does.Contain("CIDR"));
                Assert.That(CephSetupRules.Validate(new CephSetupRequest { Install = ["pve-02"] }, plan), Does.Contain("pve-02"));
                Assert.That(CephSetupRules.Validate(new CephSetupRequest { Install = ["pve-09"] }, plan), Does.Contain("pve-09"));
                Assert.That(CephSetupRules.Validate(new CephSetupRequest { Install = ["pve-01"], Monitors = ["pve-03"] }, plan), Does.Contain("pas installé"));
                Assert.That(CephSetupRules.Validate(new CephSetupRequest { Install = ["pve-01"], Monitors = ["pve-01"], Disks = [Disk("pve-01", "/dev/sdb")] }, plan),
                    Does.Contain("/dev/sdb").And.Contain("plus libre"));
                Assert.That(CephSetupRules.Validate(new CephSetupRequest { Install = ["pve-01"], Disks = [Disk("pve-01", "/dev/sdc")] }, plan), Does.Contain("moniteur"));
            });
        }

        void SharedDiskIds_WhenTheSameDiskIsSeenOnTwoNodes_ShouldExcludeIt()
        {
            var shared = CephSetupRules.SharedDiskIds(
            [
                ("pve-01", "LUN42", "unknown"), ("pve-02", "LUN42", "unknown"), ("pve-01", "S1", "0x5000c500a1"), ("pve-02", "S2", "0x5000c500a1"),
                ("pve-01", "S3", null), ("pve-01", "S3", null), ("pve-01", "unknown", ""), ("pve-02", "unknown", "")
            ]);

            Assert.Multiple(() =>
            {
                Assert.That(CephSetupRules.IsShared("LUN42", "unknown", shared), Is.True, "même n° de série sur deux nœuds");
                Assert.That(CephSetupRules.IsShared("S1", "0x5000c500a1", shared), Is.True, "même WWN");
                Assert.That(CephSetupRules.IsShared("S3", null, shared), Is.False, "vu deux fois sur le même nœud");
                Assert.That(CephSetupRules.IsShared("unknown", "", shared), Is.False, "« unknown » n'identifie rien");
            });
        }

        void OsdBySsh_ShouldNeedTheKeyAJoinedNodeAndAScriptThatCanUpdateItself()
        {
            var fautes = new List<string>();
            foreach (var (key, joined, version, expected) in OsdBySsh_ShouldNeedTheKeyAJoinedNodeAndAScriptThatCanUpdateItselfCases)
            {
                try { Check(key, joined, version, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({key}, {joined}, {version}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(bool key, bool joined, int? version, bool expected)
            {
                Assert.That(CephSetupRules.OsdBySsh(key, joined, version), Is.EqualTo(expected));
            }
        }

        void NeedsBackIn_ShouldPutTheOsdBackOnlyIfItIsStillThere()
        {
            var fautes = new List<string>();
            foreach (var (outAttempted, wasIn, destroyAttempted, created, stillThere, expected) in NeedsBackIn_ShouldPutTheOsdBackOnlyIfItIsStillThereCases)
            {
                try { Check(outAttempted, wasIn, destroyAttempted, created, stillThere, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({outAttempted}, {wasIn}, {destroyAttempted}, {created}, {stillThere}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(bool outAttempted, bool wasIn, bool destroyAttempted, bool created, bool? stillThere, bool expected)
            {
                Assert.That(CephSetupRules.NeedsBackIn(outAttempted, wasIn, destroyAttempted, created, stillThere), Is.EqualTo(expected));
            }
        }

        void IsNewOsd_ShouldOnlySeeAnOsdThatIsNotTheDestroyedOne()
        {
            var fautes = new List<string>();
            foreach (var (onDisk, oldGroup, group, oldGoneSeen, expected) in IsNewOsd_ShouldOnlySeeAnOsdThatIsNotTheDestroyedOneCases)
            {
                try { Check(onDisk, oldGroup, group, oldGoneSeen, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({onDisk}, {oldGroup}, {group}, {oldGoneSeen}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(int[] onDisk, string? oldGroup, string? group, bool oldGoneSeen, bool expected)
            {
                Assert.That(CephSetupRules.IsNewOsd(onDisk, 5, oldGroup, group, oldGoneSeen), Is.EqualTo(expected));
            }
        }

        void Actions_WhenCephIsPartlyInPlace_ShouldNotRedoWhatExists()
        {
            var plan = Plan(Node("pve-01", CephNodeState.Ready) with { Monitor = true, Manager = true }, Node("pve-02", CephNodeState.Ready, ["/dev/sdc"])) with
            {
                Initialized = true
            };
            var request = new CephSetupRequest { Install = ["pve-01"], Monitors = ["pve-01", "pve-02"], Managers = ["pve-01"], Disks = [Disk("pve-02", "/dev/sdc")] };

            var actions = CephSetupRules.Actions(request, plan);

            Assert.That(actions, Is.EqualTo(new[]
            {
                new CephSetupAction(CephSetupActionKind.Monitor, "pve-02"), new CephSetupAction(CephSetupActionKind.Osd, "pve-02", "/dev/sdc")
            }));
        }

        void FillAfterOut_WhenTheOsdLeaves_ShouldSpreadAllTheUsedSpaceOnTheOthers()
        {
            CephOsdDto Sized(int id, long used, bool up = true) => Osd(id, up, true) with { Total = up ? 100 : null, Used = up ? used : null };

            Assert.Multiple(() =>
            {
                Assert.That(CephSetupRules.FillAfterOut([Sized(1, 60), Sized(2, 60), Sized(3, 60)], 3), Is.EqualTo(0.9).Within(1e-9));
                Assert.That(CephSetupRules.FillAfterOut([Sized(1, 40), Sized(2, 60), Sized(3, 0, up: false)], 3), Is.EqualTo(0.75).Within(1e-9),
                    "OSD hors service : son occupé estimé à la moyenne des autres");
                Assert.That(CephSetupRules.FillAfterOut([Sized(3, 50)], 3), Is.EqualTo(double.PositiveInfinity), "aucun autre OSD");
                Assert.That(CephSetupRules.FillAfterOut([Osd(1, true, true), Osd(3, true, true)], 3), Is.Null, "tailles inconnues");
            });
        }

        void OsdWayNote_ShouldSayBeforeLaunchHowOsdsAreCreated()
        {
            var plan = Plan(Node("pve-01") with { OsdBySsh = true }, Node("pve-02"));
            CephSetupAction Osd(string node) => new(CephSetupActionKind.Osd, node, "/dev/sdc");

            Assert.Multiple(() =>
            {
                Assert.That(CephSetupRules.OsdWayNote([new CephSetupAction(CephSetupActionKind.Monitor, "pve-01")], plan), Is.Null, "aucun OSD");
                Assert.That(CephSetupRules.OsdWayNote([Osd("pve-01")], plan), Is.EqualTo(Messages.CephOsd_Way_Ssh));
                Assert.That(CephSetupRules.OsdWayNote([Osd("pve-01"), Osd("pve-02"), Osd("pve-02")], plan), Does.Contain("clé SSH absente de : pve-02"));
                Assert.That(CephSetupRules.OsdWayText(false, "pve-02"), Does.Contain("pve-02"));
            });
        }

        void WithProposals_WhenSomeRolesExist_ShouldOnlyCompleteUpToTheWantedCount()
        {
            var plan = Plan(Node("pve-01", CephNodeState.Ready) with { Monitor = true, Manager = true }, Node("pve-02", CephNodeState.Ready) with { Monitor = true },
                Node("pve-03", CephNodeState.Ready), Node("pve-04", CephNodeState.Ready));

            var proposed = CephSetupRules.WithProposals(plan, 3).Nodes;

            Assert.Multiple(() =>
            {
                Assert.That(proposed.Where(n => n.ProposeMonitor).Select(n => n.Name), Is.EqualTo(new[] { "pve-03" }));
                Assert.That(proposed.Where(n => n.ProposeManager).Select(n => n.Name), Is.EqualTo(new[] { "pve-02", "pve-03" }));
                Assert.That(proposed.Any(n => n.ProposeInstall), Is.False, "Ceph déjà installé partout");
            });
        }

        void Validate_WhenManagersOrAPoolComeWithoutAnyMonitor_ShouldRefuse()
        {
            var plan = Plan(Node("pve-01"), Node("pve-02")) with { PoolName = "ceph-vm" };

            Assert.Multiple(() =>
            {
                Assert.That(CephSetupRules.Validate(new CephSetupRequest { Install = ["pve-01"], Managers = ["pve-01"] }, plan),
                    Is.EqualTo(Messages.CephSetup_ManagerNoMonitor));
                Assert.That(CephSetupRules.Validate(new CephSetupRequest { CreatePool = true }, plan), Is.EqualTo(Messages.CephSetup_PoolNoMonitor));
                Assert.That(CephSetupRules.Validate(new CephSetupRequest { Install = ["pve-01"], Monitors = ["pve-01"], Managers = ["pve-01", "pve-02"] }, plan),
                    Does.Contain("pve-02"), "manager sur un nœud sans Ceph ni installation");
            });
        }

        void WithProposals_WhenNoRoleExists_ShouldProposeInstallEverywhereAndThreeMonitorsAndManagers()
        {
            var plan = Plan(Node("pve-04"), Node("pve-01"), Node("pve-03"), Node("pve-02"), Node("pve-05", CephNodeState.Offline));

            var proposed = CephSetupRules.WithProposals(plan, 3).Nodes;

            Assert.Multiple(() =>
            {
                Assert.That(proposed.Where(n => n.ProposeInstall).Select(n => n.Name), Is.EquivalentTo(new[] { "pve-01", "pve-02", "pve-03", "pve-04" }));
                Assert.That(proposed.Where(n => n.ProposeMonitor).Select(n => n.Name), Is.EquivalentTo(new[] { "pve-01", "pve-02", "pve-03" }));
                Assert.That(proposed.Where(n => n.ProposeManager).Select(n => n.Name), Is.EquivalentTo(new[] { "pve-01", "pve-02", "pve-03" }));
            });
        }

        void PoolSize_WhenFewHostsCarryOsds_ShouldNotAskForMoreCopiesThanHosts()
        {
            var plan = Plan(Node("a", CephNodeState.Ready) with { Osds = 2 }, Node("b", CephNodeState.Ready), Node("c", CephNodeState.Ready), Node("d", CephNodeState.Ready));

            Assert.Multiple(() =>
            {
                Assert.That(CephSetupRules.PoolSize(new CephSetupRequest(), plan), Is.EqualTo((1, 1)), "un seul hôte");
                Assert.That(CephSetupRules.PoolSize(new CephSetupRequest { Disks = [Disk("b", "/dev/sdc"), Disk("b", "/dev/sdd")] }, plan), Is.EqualTo((2, 2)));
                Assert.That(CephSetupRules.PoolSize(new CephSetupRequest { Disks = [Disk("b", "/dev/sdc"), Disk("c", "/dev/sdc"), Disk("d", "/dev/sdc")] }, plan),
                    Is.EqualTo((3, 2)), "au plus 3 copies");
            });
        }

        void Commands_WhenRestartingOrRecreating_ShouldUseNooutAndWaitForTheOsdToBeEmptied() =>
            Assert.Multiple(() =>
            {
                Assert.That(CephSetupRules.RestartCommands, Is.EqualTo(new[] { CephOsdCommand.SetNoout, CephOsdCommand.ResetFailed, CephOsdCommand.Restart, CephOsdCommand.UnsetNoout }));
                Assert.That(CephSetupRules.RecreateCommands, Is.EqualTo(new[]
                {
                    CephOsdCommand.Out, CephOsdCommand.WaitSafe, CephOsdCommand.Stop, CephOsdCommand.Destroy, CephOsdCommand.Create, CephOsdCommand.BackIn,
                    CephOsdCommand.Start
                }));
            });

        void IsBack_WhenTheRestartTaskSucceededButTheOsdIsDown_ShouldWaitForUpAndIn() =>
            Assert.Multiple(() =>
            {
                Assert.That(CephSetupRules.IsBack(Osd(5, up: false, @in: true), wantIn: true), Is.False, "srvrestart OK, processus accroché au disque");
                Assert.That(CephSetupRules.IsBack(Osd(5, up: true, @in: false), wantIn: true), Is.False);
                Assert.That(CephSetupRules.IsBack(Osd(5, up: true, @in: false), wantIn: false), Is.True, "OSD laissé sorti par un échec : up suffit");
                Assert.That(CephSetupRules.IsBack(Osd(5, up: true, @in: true), wantIn: true), Is.True);
                Assert.That(CephSetupRules.IsBack(null, wantIn: false), Is.False, "OSD absent de l'arbre");
            });

        void OrphanOsd_WhenTheDiskNamesAnOsdTheClusterDoesNotHave_ShouldReportIt() =>
            Assert.Multiple(() =>
            {
                Assert.That(CephSetupRules.OrphanOsd(3, null, new HashSet<int> { 1, 2 }), Is.EqualTo(3));
                Assert.That(CephSetupRules.OrphanOsd(2, null, new HashSet<int> { 1, 2 }), Is.Null);
                Assert.That(CephSetupRules.OrphanOsd(-1, null, new HashSet<int>()), Is.Null, "aucun OSD sur le disque");
                Assert.That(CephSetupRules.OrphanOsd(0, null, new HashSet<int>()), Is.EqualTo(0), "cluster pas initialisé : tout OSD est orphelin");
                Assert.That(CephSetupRules.OrphanOsd(3, null, null), Is.Null, "cluster illisible : rien n'est dit");
            });

        void Validate_WhenDisksAreChecked_ShouldNotAskForAName()
        {
            var plan = Plan(Node("pve-01", disks: ["/dev/sdc"]));
            var request = new CephSetupRequest { Install = ["pve-01"], Monitors = ["pve-01"], Disks = [Disk("pve-01", "/dev/sdc")] };

            Assert.Multiple(() =>
            {
                Assert.That(CephSetupRules.Validate(request, plan), Is.Null, "l'armement suffit : la saisie est réservée aux suppressions");
                Assert.That(CephSetupRules.ErasedDisks(request with { Disks = [Disk("pve-01", "/dev/sdc"), Disk("pve-01", "/dev/sdc")] }), Is.EqualTo(1));
            });
        }

        void Validate_WhenTheRequestFitsThePlan_ShouldAcceptIt()
        {
            var plan = Plan(Node("pve-01", disks: ["/dev/sdc"]), Node("pve-02")) with { PoolName = "ceph-vm" };
            var request = new CephSetupRequest
            {
                Install = ["pve-01", "pve-02"], Network = "172.21.10.0/24", Monitors = ["pve-01"], Managers = ["pve-01"], Disks = [Disk("pve-01", "/dev/sdc")],
                CreatePool = true
            };

            Assert.That(CephSetupRules.Validate(request, plan), Is.Null);
        }

        void RestartReasons_WhenCephSaysTheStopIsNotSafe_ShouldRefuseUnlessTheOsdIsAlreadyDown() =>
            Assert.Multiple(() =>
            {
                Assert.That(CephSetupRules.RestartReasons(targetDown: false, stopSafe: true, "ok"), Is.Empty);
                Assert.That(CephSetupRules.RestartReasons(false, false, "unsafe to stop osd(s)").Single(), Does.Contain("unsafe to stop"));
                Assert.That(CephSetupRules.RestartReasons(false, null, null).Single(), Is.EqualTo(Messages.CephOsd_StopSafetyUnreadable));
                Assert.That(CephSetupRules.RestartReasons(targetDown: true, stopSafe: false, "unsafe"), Is.Empty, "OSD hors service : le redémarrer est le but");
            });

        void StopReasons_WhenTheOsdIsDownOrTheStopIsNotSafe_ShouldRefuse() =>
            Assert.Multiple(() =>
            {
                Assert.That(CephSetupRules.StopReasons(targetDown: false, stopSafe: true, "ok"), Is.Empty);
                Assert.That(CephSetupRules.StopReasons(false, false, "unsafe to stop osd(s), 12 PGs are likely to be degraded").Single(), Does.Contain("degraded"));
                Assert.That(CephSetupRules.StopReasons(false, null, null).Single(), Is.EqualTo(Messages.CephOsd_StopSafetyUnreadable));
                Assert.That(CephSetupRules.StopReasons(targetDown: true, stopSafe: null, null).Single(), Is.EqualTo(Messages.CephOsd_AlreadyStopped));
            });

        void StartReasons_WhenTheOsdIsRunning_ShouldRefuse() =>
            Assert.Multiple(() =>
            {
                Assert.That(CephSetupRules.StartReasons(targetDown: true), Is.Empty);
                Assert.That(CephSetupRules.StartReasons(targetDown: false).Single(), Is.EqualTo(Messages.CephOsd_AlreadyRunning));
            });

        void Commands_WhenStoppingOrStarting_ShouldOnlyStopOrUnblockThenStart() =>
            Assert.Multiple(() =>
            {
                Assert.That(CephSetupRules.StopCommands, Is.EqualTo(new[] { CephOsdCommand.Stop }), "ni noout ni sortie : Ceph décide après son délai");
                Assert.That(CephSetupRules.StartCommands, Is.EqualTo(new[] { CephOsdCommand.ResetFailed, CephOsdCommand.Start }));
                Assert.That(CephSetupRules.IsFinal(CephOsdCommand.Start), Is.True, "démarrage tenté même si la levée du blocage échoue");
            });

        void IsFinal_WhenAStepFails_ShouldStillTryToUnsetNooutPutTheOsdBackInAndStartIt() =>
            Assert.Multiple(() =>
            {
                Assert.That(Enum.GetValues<CephOsdCommand>().Where(CephSetupRules.IsFinal),
                    Is.EquivalentTo(new[] { CephOsdCommand.UnsetNoout, CephOsdCommand.BackIn, CephOsdCommand.Start }));
                Assert.That(Enum.GetValues<CephOsdCommand>().Where(CephSetupRules.IsBoundToPrevious), Is.EqualTo(new[] { CephOsdCommand.Create }),
                    "la création ne se sépare jamais de la suppression");
            });

        void OsdsOn_WhenProxmoxGivesOsdidAndItsList_ShouldPreferTheListAndDropMinusOne() =>
            Assert.Multiple(() =>
            {
                Assert.That(CephSetupRules.OsdsOn(-1, null), Is.Empty);
                Assert.That(CephSetupRules.OsdsOn(3, null), Is.EqualTo(new[] { 3 }));
                Assert.That(CephSetupRules.OsdsOn(3, [3, 7]), Is.EqualTo(new[] { 3, 7 }));
            });

        void IsInitialized_WhenOneNodeIsInitialized_ShouldSayTheClusterIs() =>
            Assert.Multiple(() =>
            {
                Assert.That(CephSetupRules.IsInitialized([CephNodeState.NotInstalled, CephNodeState.Initialized]), Is.True);
                Assert.That(CephSetupRules.IsInitialized([CephNodeState.NotInstalled, CephNodeState.Installed, CephNodeState.Offline]), Is.False);
            });

        void OsdDisk_WhenTheDiskListNamesTheOsd_ShouldTakeItsDisk() =>
            Assert.Multiple(() =>
            {
                Assert.That(CephSetupRules.OsdDisk([("/dev/sdb", null, null), ("/dev/sdc", 5, null)], 5, "/dev/dm-3"), Is.EqualTo("/dev/sdc"));
                Assert.That(CephSetupRules.OsdDisk([("/dev/nvme0n1", -1, [4, 5])], 5, null), Is.EqualTo("/dev/nvme0n1"), "osdid-list");
            });

        void Readiness_WhenThereAreReasons_ShouldListThemAll() =>
            Assert.Multiple(() =>
            {
                Assert.That(CephSetupRules.Readiness([]), Is.EqualTo("Prêt"));
                Assert.That(CephSetupRules.Readiness(["a", "b"]), Is.EqualTo("Pas prêt : a ; b"));
            });

        void StateOf_WhenProxmoxAnswersTheStatus_ShouldTellWhereCephStands(string? error, CephNodeState expected) =>
            Assert.That(CephSetupRules.StateOf(error), Is.EqualTo(expected));

        void IsFreeDisk_WhenProxmoxListsTheDisk_ShouldKeepOnlyUnusedOnes(string? used, int? osdId, bool expected) =>
            Assert.That(CephSetupRules.IsFreeDisk(used, osdId), Is.EqualTo(expected));

        void IsPoolName_WhenANameIsGiven_ShouldAcceptOnlyWhatCephAccepts(string name, bool expected) =>
            Assert.That(CephSetupRules.IsPoolName(name), Is.EqualTo(expected));

        void OsdDisk_WhenOnlyTheTreeGivesTheDevice_ShouldKeepAWholeDiskOnly(string? blfsdev, string? expected) =>
            Assert.That(CephSetupRules.OsdDisk([("/dev/sda", null, null)], 5, blfsdev), Is.EqualTo(expected));

        void OsdName_WhenGivenAnId_ShouldBeTheNameToTypeBack() => Assert.That(CephSetupRules.OsdName(12), Is.EqualTo("osd.12"));
    }

    private static readonly (bool key, bool joined, int? version, bool expected)[] OsdBySsh_ShouldNeedTheKeyAJoinedNodeAndAScriptThatCanUpdateItselfCases =
    [
        (true, true, 6, true),
        (true, true, 2, true),
        (true, true, null, true),
        (true, true, 1, false),
        (true, false, 6, false),
        (false, true, 6, false),
    ];

    private static readonly (bool outAttempted, bool wasIn, bool destroyAttempted, bool created, bool? stillThere, bool expected)[] NeedsBackIn_ShouldPutTheOsdBackOnlyIfItIsStillThereCases =
    [
        (true, true, false, false, true, true), // NeedsBackIn_WhenOutButNeverDestroyed_ShouldPutItBack
        (true, true, false, false, null, true), // NeedsBackIn_WhenOutNeverDestroyedAndCephUnreadable_ShouldTryToPutItBack
        (true, true, true, false, false, false), // NeedsBackIn_WhenDestroyed_ShouldNotPutItBack
        (true, true, true, false, true, true), // NeedsBackIn_WhenTheDestroyFailedOrWasNeverDoneAndTheOsdIsStillThere_ShouldPutItBack
        (true, true, true, true, true, false), // NeedsBackIn_WhenRecreated_ShouldNotTouchTheNewOsd
        (true, true, true, false, null, false), // NeedsBackIn_WhenCephIsUnreadableAfterADestroyAttempt_ShouldNotPutItBack
        (true, false, false, false, true, false), // NeedsBackIn_WhenTheOsdWasOutBefore_ShouldLeaveItOut
    ];

    private static readonly (int[] onDisk, string? oldGroup, string? group, bool oldGoneSeen, bool expected)[] IsNewOsd_ShouldOnlySeeAnOsdThatIsNotTheDestroyedOneCases =
    [
        (new[] { 5 }, "ceph-a", "ceph-a", true, false), // IsNewOsd_WhenTheOldOsdIsStillOnTheDisk_ShouldNotSeeACreation
        (new[] { 5 }, "ceph-a", "ceph-b", false, true), // IsNewOsd_WhenTheSameNumberIsOnANewGroup_ShouldSeeACreation
        (new[] { 7 }, "ceph-a", "ceph-a", false, true), // IsNewOsd_WhenAnotherNumberIsOnTheDisk_ShouldSeeACreation
        (new[] { 5 }, null, "ceph-b", true, true), // IsNewOsd_WhenTheOldGroupIsUnknownButTheOldOsdWasSeenGone_ShouldSeeACreation
        (new[] { 5 }, null, null, false, false), // IsNewOsd_WhenGroupsAreUnknownAndTheOldOsdWasNeverSeenGone_ShouldNotSeeACreation
        ([], "ceph-a", "ceph-b", true, false), // IsNewOsd_WhenNoOsdIsOnTheDisk_ShouldNotSeeACreation
    ];

    private static CephSetupPlanDto Plan(params CephSetupNodeDto[] nodes) =>
        new() { Datacenter = new DatacenterRef("dc", "DC", DatacenterProtection.Test), Nodes = nodes.OrderBy(n => n.Name, StringComparer.Ordinal).ToList() };

    private static CephSetupNodeDto Node(string name, CephNodeState state = CephNodeState.NotInstalled, string[]? disks = null) =>
        new() { Name = name, State = state, FreeDisks = (disks ?? []).Select(d => new CephFreeDiskDto { DevPath = d }).ToList() };

    private static CephDiskRef Disk(string node, string dev) => new() { Node = node, DevPath = dev };

    private static CephOsdDto Osd(int id, bool up, bool @in) => new() { Id = id, Name = CephSetupRules.OsdName(id), Status = up ? "up" : "down", In = @in };

    private static CephOverviewDto Overview(CephOsdDto[] osds, params (string State, int Count)[] pgs) => new()
    {
        Datacenter = Plan().Datacenter, Installed = true, Hosts = [new CephOsdHostDto { Name = "pve-01", Osds = osds }],
        Pgs = new CephPgSummaryDto { Total = pgs.Sum(p => p.Count), States = pgs.Select(p => new CephPgStateDto { State = p.State, Count = p.Count }).ToList() }
    };
}
