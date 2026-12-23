using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Content of a PBS datastore: group ↔ VM matching (namespaces, VMID collisions between clusters, orphans), PBS
///     owner rule, alert and fix command, failures read in a vzdump log, age, maintenance.
/// </summary>
[TestFixture]
public sealed class PbsContentRulesTests
{
    private static readonly PbsWriterDto _Cobalt = Writer("cob", "Cobalt", "cobalt", "bkp@pbs");
    private static readonly PbsWriterDto _Paris = Writer("par", "Paris", "paris", "bkp@pbs");

    private static PbsWriterDto Writer(string dc, string name, string ns, string? user, bool disabled = false) => new()
    {
        DatacenterId = dc, DatacenterName = name, Storage = $"{dc}-pbs1", Datastore = "backups", Namespace = ns, Username = user, Server = "172.21.0.40",
        Disabled = disabled
    };

    private static GuestSummary Guest(string dc, string name, int vmId, GuestType type, string vmName) => new()
    {
        DatacenterId = dc, DatacenterName = name, VmId = vmId, Type = type, Name = vmName, Node = "pve1", Status = "running"
    };

    private static readonly IReadOnlyList<GuestSummary> _Guests =
    [
        Guest("cob", "Cobalt", 103049, GuestType.Lxc, "deploy1"),
        Guest("cob", "Cobalt", 150011, GuestType.Qemu, "ad1"),
        Guest("par", "Paris", 150011, GuestType.Qemu, "par-ad"),
        Guest("par", "Paris", 102109, GuestType.Qemu, "par-web")
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("VzdumpFailures_WhenContainerRefusedByPbs_ShouldTakeTheRefusalWrittenByTheClient", VzdumpFailures_WhenContainerRefusedByPbs_ShouldTakeTheRefusalWrittenByTheClient),
            ("VzdumpFailures_ShouldKeepTheLastErrorOfEachVm", VzdumpFailures_ShouldKeepTheLastErrorOfEachVm),
            ("OpenFailure_WhenABackupSucceededAfterTheFailure_ShouldNotAttachIt", OpenFailure_WhenABackupSucceededAfterTheFailure_ShouldNotAttachIt),
            ("Match_WhenWritingDatacenterInventoryUnread_ShouldNotCallItOrphan", Match_WhenWritingDatacenterInventoryUnread_ShouldNotCallItOrphan),
            ("OwnerAlert_WhenGroupOwnedByRootAndStorageWritesAsBkp_ShouldAlertWithTheFix", OwnerAlert_WhenGroupOwnedByRootAndStorageWritesAsBkp_ShouldAlertWithTheFix),
            ("OwnerAlert_WhenCollision_ShouldCheckEachCandidateWriter", OwnerAlert_WhenCollision_ShouldCheckEachCandidateWriter),
            ("OwnerCheckFailure_ShouldReadTheWriterAndTheOwner", OwnerCheckFailure_ShouldReadTheWriterAndTheOwner),
            ("OwnerAlert_WhenOrphanOrStorageDisabledOrNoUser_ShouldNotAlert", OwnerAlert_WhenOrphanOrStorageDisabledOrNoUser_ShouldNotAlert),
            ("ChangeOwnerCommand_WhenPortIsNotTheDefault_ShouldWriteItInTheRepository", ChangeOwnerCommand_WhenPortIsNotTheDefault_ShouldWriteItInTheRepository),
            ("Match_WhenNamespaceWrittenByOneDatacenter_ShouldPickItsVmDespiteTheCollision", Match_WhenNamespaceWrittenByOneDatacenter_ShouldPickItsVmDespiteTheCollision),
            ("Match_WhenTwoDatacentersWriteTheSameNamespaceWithTheSameVmId_ShouldBeAmbiguous", Match_WhenTwoDatacentersWriteTheSameNamespaceWithTheSameVmId_ShouldBeAmbiguous),
            ("Match_WhenVmGoneFromTheWritingDatacenter_ShouldBeOrphanEvenIfAnotherClusterHasThatVmId", Match_WhenVmGoneFromTheWritingDatacenter_ShouldBeOrphanEvenIfAnotherClusterHasThatVmId),
            ("Match_WhenVmIdReusedByAnotherType_ShouldBeOrphanAndSaySo", Match_WhenVmIdReusedByAnotherType_ShouldBeOrphanAndSaySo),
            ("ShownGroups_WhenTheVmWasNeverBackedUp_ShouldHideItsEmptyGroup", ShownGroups_WhenTheVmWasNeverBackedUp_ShouldHideItsEmptyGroup),
            ("Match_WhenNoKnownWriterForTheNamespace_ShouldMatchByVmIdOnly", Match_WhenNoKnownWriterForTheNamespace_ShouldMatchByVmIdOnly),
            ("GroupStates_WhenTheLastBackupShrankBeyondTheThreshold_ShouldAddSmaller", GroupStates_WhenTheLastBackupShrankBeyondTheThreshold_ShouldAddSmaller),
            ("OwnerAlert_WhenStorageUsesAnotherPort_ShouldPutItInTheCommand", OwnerAlert_WhenStorageUsesAnotherPort_ShouldPutItInTheCommand),
            ("Match_WhenTemplateHasTheVmId_ShouldMatchItAsATemplate", Match_WhenTemplateHasTheVmId_ShouldMatchItAsATemplate),
            ("OwnerAlert_WhenOwnerIsATokenOfTheWriter_ShouldNotAlert", OwnerAlert_WhenOwnerIsATokenOfTheWriter_ShouldNotAlert),
            ("""AgeLevel_ShouldFollowTheThresholds (1, "ok")""", () => AgeLevel_ShouldFollowTheThresholds(1, "ok")),
            ("""AgeLevel_ShouldFollowTheThresholds (30, "warning")""", () => AgeLevel_ShouldFollowTheThresholds(30, "warning")),
            ("""AgeLevel_ShouldFollowTheThresholds (80, "danger")""", () => AgeLevel_ShouldFollowTheThresholds(80, "danger")),
            ("GroupStates_WhenSeveralProblems_ShouldGiveThemAll", GroupStates_WhenSeveralProblems_ShouldGiveThemAll),
            ("""Match_WhenHostGroup_ShouldNotLookForAVm ("host", "fileserver")""", () => Match_WhenHostGroup_ShouldNotLookForAVm("host", "fileserver")),
            ("""Match_WhenHostGroup_ShouldNotLookForAVm ("vm", "pas-un-nombre")""", () => Match_WhenHostGroup_ShouldNotLookForAVm("vm", "pas-un-nombre")),
            ("""OwnerAccepts_ShouldFollowPbsRule ("bkp@pbs", "bkp@pbs", true)""", () => OwnerAccepts_ShouldFollowPbsRule("bkp@pbs", "bkp@pbs", true)),
            ("""OwnerAccepts_ShouldFollowPbsRule ("bkp@pbs!pve", "bkp@pbs", true)""", () => OwnerAccepts_ShouldFollowPbsRule("bkp@pbs!pve", "bkp@pbs", true)),
            ("""OwnerAccepts_ShouldFollowPbsRule ("root@pam", "bkp@pbs", false)""", () => OwnerAccepts_ShouldFollowPbsRule("root@pam", "bkp@pbs", false)),
            ("""OwnerAccepts_ShouldFollowPbsRule ("bkp@pbs", "bkp@pbs!pve", false)""", () => OwnerAccepts_ShouldFollowPbsRule("bkp@pbs", "bkp@pbs!pve", false)),
            ("""OwnerAccepts_ShouldFollowPbsRule ("bkp@pbs!other", "bkp@pbs!pve", false)""", () => OwnerAccepts_ShouldFollowPbsRule("bkp@pbs!other", "bkp@pbs!pve", false)),
            ("ChangeOwnerCommand_WhenIpv6Server_ShouldBracketTheAddress", ChangeOwnerCommand_WhenIpv6Server_ShouldBracketTheAddress),
            ("AgeLevel_WhenNeverBackedUp_ShouldBeDanger", AgeLevel_WhenNeverBackedUp_ShouldBeDanger),
            ("GroupStates_WhenRecentAndVerified_ShouldOnlyGiveTheAge", GroupStates_WhenRecentAndVerified_ShouldOnlyGiveTheAge),
            ("GroupStates_WhenNeverBackedUp_ShouldBeDanger", GroupStates_WhenNeverBackedUp_ShouldBeDanger),
            ("GroupStates_WhenAnOlderSnapshotFailedItsVerification_ShouldBeFailed", GroupStates_WhenAnOlderSnapshotFailedItsVerification_ShouldBeFailed),
            ("GroupStates_WhenLastSnapshotNeverVerified_ShouldBeUnverified", GroupStates_WhenLastSnapshotNeverVerified_ShouldBeUnverified),
            ("GroupStates_WhenSnapshotsNotRead_ShouldNotClaimUnverified", GroupStates_WhenSnapshotsNotRead_ShouldNotClaimUnverified),
            ("ApiEndpoint_WhenNoExplicitPort_ShouldGiveTheSchemePortAndBarehost", () => Assert.Multiple(() =>
            {
                Assert.That(PbsContentRules.ApiEndpoint("https://pbs.example"), Is.EqualTo(("pbs.example", 443)));
                Assert.That(PbsContentRules.ApiEndpoint("https://[2001:db8::1]"), Is.EqualTo(("2001:db8::1", 443)), "crochets retirés");
                Assert.That(PbsContentRules.ApiEndpoint("https://pbs.example:8007"), Is.EqualTo(("pbs.example", 8007)));
                Assert.That(PbsContentRules.ApiEndpoint("pas une adresse"), Is.Null);
            })),
            ("Maintenance_WhenMessageContainsComma_ShouldKeepWholeMessage", () => Maintenance_ShouldDescribeTheMode("type=read-only,message=\"Sauvegarde, puis migration\"", "lecture seule : Sauvegarde, puis migration")),
            ("Maintenance_ShouldDescribeTheMode (null, null)", () => Maintenance_ShouldDescribeTheMode(null, null)),
            ("""Maintenance_ShouldDescribeTheMode ("", null)""", () => Maintenance_ShouldDescribeTheMode("", null)),
            ("""Maintenance_ShouldDescribeTheMode ("type=read-only", "lecture seule")""", () => Maintenance_ShouldDescribeTheMode("type=read-only", "lecture seule")),
            ("""Maintenance_ShouldDescribeTheMode ("type=offline,message=\"Remplacement des disques\"", "hors ligne : Remplacement des disques")""", () => Maintenance_ShouldDescribeTheMode("type=offline,message=\"Remplacement des disques\"", "hors ligne : Remplacement des disques")),
            ("""Maintenance_ShouldDescribeTheMode ("read-only", "lecture seule")""", () => Maintenance_ShouldDescribeTheMode("read-only", "lecture seule")),
            ("""Maintenance_ShouldDescribeTheMode ("type=unmount", "démontage en cours")""", () => Maintenance_ShouldDescribeTheMode("type=unmount", "démontage en cours")),
            ("""Namespace_ShouldNormalizeTheRoot (null, "")""", () => Namespace_ShouldNormalizeTheRoot(null, "")),
            ("""Namespace_ShouldNormalizeTheRoot ("/pve-paris/", "pve-paris")""", () => Namespace_ShouldNormalizeTheRoot("/pve-paris/", "pve-paris")),
            ("""Namespace_ShouldNormalizeTheRoot ("a/b", "a/b")""", () => Namespace_ShouldNormalizeTheRoot("a/b", "a/b")),
            ("SizeDrop_WhenComparedToThePreviousBackup_ShouldGiveTheDropOnlyAtOrAboveTheThreshold (2L, 80L, 50, 98)", () => SizeDrop_WhenComparedToThePreviousBackup_ShouldGiveTheDropOnlyAtOrAboveTheThreshold(2L, 80L, 50, 98)),
            ("SizeDrop_WhenComparedToThePreviousBackup_ShouldGiveTheDropOnlyAtOrAboveTheThreshold (40L, 80L, 50, 50)", () => SizeDrop_WhenComparedToThePreviousBackup_ShouldGiveTheDropOnlyAtOrAboveTheThreshold(40L, 80L, 50, 50)),
            ("SizeDrop_WhenComparedToThePreviousBackup_ShouldGiveTheDropOnlyAtOrAboveTheThreshold (41L, 80L, 50, null)", () => SizeDrop_WhenComparedToThePreviousBackup_ShouldGiveTheDropOnlyAtOrAboveTheThreshold(41L, 80L, 50, null)),
            ("SizeDrop_WhenComparedToThePreviousBackup_ShouldGiveTheDropOnlyAtOrAboveTheThreshold (100L, 80L, 50, null)", () => SizeDrop_WhenComparedToThePreviousBackup_ShouldGiveTheDropOnlyAtOrAboveTheThreshold(100L, 80L, 50, null)),
            ("SizeDrop_WhenComparedToThePreviousBackup_ShouldGiveTheDropOnlyAtOrAboveTheThreshold (5L, 0L, 50, null)", () => SizeDrop_WhenComparedToThePreviousBackup_ShouldGiveTheDropOnlyAtOrAboveTheThreshold(5L, 0L, 50, null)),
            ("SizeDrop_WhenComparedToThePreviousBackup_ShouldGiveTheDropOnlyAtOrAboveTheThreshold (null, 80L, 50, null)", () => SizeDrop_WhenComparedToThePreviousBackup_ShouldGiveTheDropOnlyAtOrAboveTheThreshold(null, 80L, 50, null)),
            ("SizeDrop_WhenComparedToThePreviousBackup_ShouldGiveTheDropOnlyAtOrAboveTheThreshold (5L, null, 50, null)", () => SizeDrop_WhenComparedToThePreviousBackup_ShouldGiveTheDropOnlyAtOrAboveTheThreshold(5L, null, 50, null)));

        void VzdumpFailures_WhenContainerRefusedByPbs_ShouldTakeTheRefusalWrittenByTheClient()
        {
            // Container: proxmox-backup-client writes the PBS refusal, then vzdump only quotes the failed command.
            string[] log =
            [
                "INFO: Starting Backup of VM 103049 (lxc)",
                "INFO: creating Proxmox Backup Server archive 'ct/103049/2026-10-02T19:00:02Z'",
                "INFO: run: lxc-usernsexec -m u:0:100000:65536 -- /usr/bin/proxmox-backup-client backup --backup-type ct --backup-id 103049",
                "INFO: Starting backup: ct/103049/2026-10-02T19:00:02Z",
                "INFO: Error: backup owner check failed (bkp@pbs != root@pam)",
                "INFO: cleanup temporary 'vzdump' directory",
                "ERROR: Backup of VM 103049 failed - command 'lxc-usernsexec -m u:0:100000:65536 -- /usr/bin/proxmox-backup-client backup' failed: exit code 255",
                "INFO: Starting Backup of VM 103050 (lxc)",
                "ERROR: Backup of VM 103050 failed - command 'lxc-usernsexec' failed: exit code 255",
                "INFO: Backup job finished with errors"
            ];

            var failures = PbsContentRules.VzdumpFailures(log);

            Assert.Multiple(() =>
            {
                Assert.That(failures.Single(f => f.VmId == 103049).Message, Is.EqualTo("backup owner check failed (bkp@pbs != root@pam)"));
                Assert.That(PbsContentRules.OwnerCheckFailure(failures.Single(f => f.VmId == 103049).Message), Is.EqualTo(("bkp@pbs", "root@pam")));
                Assert.That(failures.Single(f => f.VmId == 103050).Message, Does.StartWith("command 'lxc-usernsexec'"), "refus d'une autre VM : pas repris");
            });
        }

        // ------------------------------------------------------------------ journaux vzdump
        void VzdumpFailures_ShouldKeepTheLastErrorOfEachVm()
        {
            string[] log =
            [
                "INFO: starting new backup job: vzdump --all 1 --storage cob-pbs1 --mode snapshot",
                "INFO: Starting Backup of VM 103049 (lxc)",
                "ERROR: Backup of VM 103049 failed - backup owner check failed (bkp@pbs != root@pam)",
                "INFO: Starting Backup of VM 150011 (qemu)",
                "INFO: Finished Backup of VM 150011 (00:01:12)",
                "ERROR: Backup of VM 102109 failed - VM 102109 qmp command 'backup' failed - got timeout",
                "INFO: Backup job finished with errors",
                "TASK ERROR: job errors"
            ];

            var failures = PbsContentRules.VzdumpFailures(log);

            Assert.Multiple(() =>
            {
                Assert.That(failures.Select(f => f.VmId), Is.EquivalentTo(new[] { 103049, 102109 }));
                Assert.That(failures.Single(f => f.VmId == 103049).Message, Is.EqualTo("backup owner check failed (bkp@pbs != root@pam)"));
            });
        }

        void OpenFailure_WhenABackupSucceededAfterTheFailure_ShouldNotAttachIt()
        {
            var failedAt = new DateTimeOffset(2026, 10, 3, 2, 0, 0, TimeSpan.Zero);
            PbsBackupFailureDto[] failures =
            [
                new() { DatacenterId = "cob", DatacenterName = "Cobalt", VmId = 103049, Message = "backup owner check failed (bkp@pbs != root@pam)", Time = failedAt },
                new() { DatacenterId = "par", DatacenterName = "Paris", VmId = 103049, Message = "got timeout", Time = failedAt }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(PbsContentRules.OpenFailure(failures, "cob", 103049, failedAt.AddDays(-3))?.DatacenterId, Is.EqualTo("cob"),
                    "dernière sauvegarde avant l'échec : il est d'actualité");
                Assert.That(PbsContentRules.OpenFailure(failures, "cob", 103049, null)?.DatacenterId, Is.EqualTo("cob"), "jamais sauvegardée");
                Assert.That(PbsContentRules.OpenFailure(failures, "cob", 103049, failedAt.AddHours(20)), Is.Null, "réglé par une sauvegarde réussie");
                Assert.That(PbsContentRules.OpenFailure(failures, "par", 103049, null)?.Message, Is.EqualTo("got timeout"), "le datacenter de la VM, pas un autre");
                Assert.That(PbsContentRules.OpenFailure(failures, "cob", 150011, null), Is.Null);
                Assert.That(PbsContentRules.OpenFailure(failures, null, null, null), Is.Null);
            });
        }

        void Match_WhenWritingDatacenterInventoryUnread_ShouldNotCallItOrphan()
        {
            // Cobalt unreachable: its VMs are missing from the list, its groups are not "orphans" (the menu would offer to delete them).
            var guests = _Guests.Where(g => g.DatacenterId != "cob").ToList();

            var match = PbsContentRules.Match("ct", "103049", "cobalt", [_Cobalt, _Paris], guests, new HashSet<string> { "cob" });

            Assert.Multiple(() =>
            {
                Assert.That(match.Kind, Is.EqualTo(PbsMatchKind.Unread));
                Assert.That(match.Note, Does.Contain("Cobalt"));
                Assert.That(match.VmIdReused, Is.False);
                Assert.That(PbsContentRules.Match("vm", "999999", "ancien", [], guests, new HashSet<string> { "cob" }).Kind, Is.EqualTo(PbsMatchKind.Unread),
                    "sans stockage connu, un datacenter illisible suffit à ne rien affirmer");
                Assert.That(PbsContentRules.Match("vm", "102109", "cobalt", [_Cobalt, _Paris], _Guests, new HashSet<string> { "par" }).Kind,
                    Is.EqualTo(PbsMatchKind.Orphan), "Paris n'écrit pas dans « cobalt » : son inventaire ne compte pas");
            });
        }

        void OwnerAlert_WhenGroupOwnedByRootAndStorageWritesAsBkp_ShouldAlertWithTheFix()
        {
            var match = PbsContentRules.Match("ct", "103049", "cobalt", [_Cobalt with { Namespace = "cobalt" }],
                [Guest("cob", "Cobalt", 103049, GuestType.Lxc, "deploy1")]);

            var alert = PbsContentRules.OwnerAlert("ct", "103049", "cobalt", "root@pam", match, [_Cobalt], "pbs.local");

            Assert.Multiple(() =>
            {
                Assert.That(alert, Is.Not.Null);
                Assert.That(alert!.Owner, Is.EqualTo("root@pam"));
                Assert.That(alert.ExpectedOwner, Is.EqualTo("bkp@pbs"));
                Assert.That(alert.Storage, Is.EqualTo("cob-pbs1"));
                Assert.That(alert.ChangeOwnerCommand,
                    Is.EqualTo("proxmox-backup-client change-owner ct/103049 'bkp@pbs' --ns cobalt --repository 'root@pam@172.21.0.40:backups'"));
            });
        }

        void OwnerAlert_WhenCollision_ShouldCheckEachCandidateWriter()
        {
            List<PbsWriterDto> writers = [_Cobalt with { Namespace = "" }, _Paris with { Namespace = "", Username = "paris@pbs" }];
            var match = PbsContentRules.Match("vm", "150011", "", writers, _Guests);

            var alert = PbsContentRules.OwnerAlert("vm", "150011", "", "bkp@pbs", match, writers, "pbs");

            Assert.Multiple(() =>
            {
                Assert.That(match.Kind, Is.EqualTo(PbsMatchKind.Ambiguous));
                Assert.That(alert!.ExpectedOwner, Is.EqualTo("paris@pbs"), "Paris sauvegarde avec un autre utilisateur : refusé");
                Assert.That(alert.ChangeOwnerCommand, Does.Not.Contain("--ns"), "racine");
            });
        }

        void OwnerCheckFailure_ShouldReadTheWriterAndTheOwner()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PbsContentRules.OwnerCheckFailure("backup owner check failed (bkp@pbs != root@pam)"), Is.EqualTo(("bkp@pbs", "root@pam")));
                Assert.That(PbsContentRules.OwnerCheckFailure("backup owner check failed (bkp@pbs!pve != other@pbs!tok)"),
                    Is.EqualTo(("bkp@pbs!pve", "other@pbs!tok")));
                Assert.That(PbsContentRules.OwnerCheckFailure("got timeout"), Is.Null);
                Assert.That(PbsContentRules.OwnerCheckFailure(null), Is.Null);
            });
        }

        void OwnerAlert_WhenOrphanOrStorageDisabledOrNoUser_ShouldNotAlert()
        {
            var orphan = PbsContentRules.Match("vm", "999999", "cobalt", [_Cobalt], _Guests);
            var matched = PbsContentRules.Match("vm", "150011", "cobalt", [_Cobalt], _Guests);

            Assert.Multiple(() =>
            {
                Assert.That(PbsContentRules.OwnerAlert("vm", "999999", "cobalt", "root@pam", orphan, [_Cobalt], "pbs"), Is.Null, "plus personne n'y écrit");
                Assert.That(PbsContentRules.OwnerAlert("vm", "150011", "cobalt", "root@pam", matched, [_Cobalt with { Disabled = true }], "pbs"), Is.Null);
                Assert.That(PbsContentRules.OwnerAlert("vm", "150011", "cobalt", "root@pam", matched, [_Cobalt with { Username = null }], "pbs"), Is.Null);
            });
        }

        void ChangeOwnerCommand_WhenPortIsNotTheDefault_ShouldWriteItInTheRepository()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PbsContentRules.ChangeOwnerCommand("vm/100", "bkp@pbs", "", "172.21.0.40", "backups", 8008),
                    Does.EndWith("'root@pam@172.21.0.40:8008:backups'"));
                Assert.That(PbsContentRules.ChangeOwnerCommand("vm/100", "bkp@pbs", "", "fd00::40", "backups", 8008), Does.EndWith("'root@pam@[fd00::40]:8008:backups'"));
                Assert.That(PbsContentRules.ChangeOwnerCommand("vm/100", "bkp@pbs", "", "172.21.0.40", "backups", 8007), Does.EndWith("'root@pam@172.21.0.40:backups'"),
                    "port par défaut : omis");
            });
        }

        // ------------------------------------------------------------------ rapprochement
        void Match_WhenNamespaceWrittenByOneDatacenter_ShouldPickItsVmDespiteTheCollision()
        {
            var match = PbsContentRules.Match("vm", "150011", "cobalt", [_Cobalt, _Paris], _Guests);

            Assert.Multiple(() =>
            {
                Assert.That(match.Kind, Is.EqualTo(PbsMatchKind.Matched));
                Assert.That(match.DatacenterId, Is.EqualTo("cob"));
                Assert.That(match.Name, Is.EqualTo("ad1"));
            });
        }

        void Match_WhenTwoDatacentersWriteTheSameNamespaceWithTheSameVmId_ShouldBeAmbiguous()
        {
            var match = PbsContentRules.Match("vm", "150011", "", [_Cobalt with { Namespace = "" }, _Paris with { Namespace = "" }], _Guests);

            Assert.Multiple(() =>
            {
                Assert.That(match.Kind, Is.EqualTo(PbsMatchKind.Ambiguous));
                Assert.That(match.Candidates, Is.EquivalentTo(new[] { "Cobalt : ad1", "Paris : par-ad" }));
                Assert.That(match.Note, Does.Contain("150011").And.Contain("racine").And.Contain("mélangées"));
            });
        }

        void Match_WhenVmGoneFromTheWritingDatacenter_ShouldBeOrphanEvenIfAnotherClusterHasThatVmId()
        {
            var match = PbsContentRules.Match("vm", "102109", "cobalt", [_Cobalt, _Paris], _Guests);

            Assert.Multiple(() =>
            {
                Assert.That(match.Kind, Is.EqualTo(PbsMatchKind.Orphan), "102109 existe à Paris, mais Paris n'écrit pas dans « cobalt »");
                Assert.That(match.Note, Does.Contain("Cobalt"));
                Assert.That(match.VmIdReused, Is.False);
            });
        }

        void Match_WhenVmIdReusedByAnotherType_ShouldBeOrphanAndSaySo()
        {
            var match = PbsContentRules.Match("vm", "103049", "cobalt", [_Cobalt], _Guests);

            Assert.Multiple(() =>
            {
                Assert.That(match.Kind, Is.EqualTo(PbsMatchKind.Orphan));
                Assert.That(match.Note, Does.Contain("deploy1").And.Contain("CT"));
                Assert.That(match.VmIdReused, Is.True);
            });
        }

        void ShownGroups_WhenTheVmWasNeverBackedUp_ShouldHideItsEmptyGroup()
        {
            GuestPbsGroupDto Group(string group) => new() { Storage = "pbs", Datastore = "ds", Group = group };
            var shown = PbsContentRules.ShownGroups(
            [
                Group("vm/140062"), Group("vm/1") with { Exists = true, Count = 3 }, Group("vm/2") with { Error = "403" },
                Group("vm/3") with { Collisions = ["Lyon"] }
            ]);
            Assert.That(shown.Select(g => g.Group), Is.EqualTo(new[] { "vm/1", "vm/2", "vm/3" }));
        }

        void Match_WhenNoKnownWriterForTheNamespace_ShouldMatchByVmIdOnly()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PbsContentRules.Match("ct", "103049", "ancien", [_Cobalt], _Guests).Kind, Is.EqualTo(PbsMatchKind.Probable));
                Assert.That(PbsContentRules.Match("vm", "150011", "ancien", [_Cobalt], _Guests).Kind, Is.EqualTo(PbsMatchKind.Ambiguous));
                Assert.That(PbsContentRules.Match("vm", "999999", "ancien", [], _Guests).Kind, Is.EqualTo(PbsMatchKind.Orphan));
            });
        }

        void GroupStates_WhenTheLastBackupShrankBeyondTheThreshold_ShouldAddSmaller()
        {
            var group = Group(1) with { LastSize = 2, PreviousSize = 80 };
            Assert.Multiple(() =>
            {
                Assert.That(PbsContentRules.GroupStates(group, _Now, 26, 72, 50), Does.Contain(PbsContentRules.StateSmaller));
                Assert.That(PbsContentRules.GroupStates(group, _Now, 26, 72), Does.Not.Contain(PbsContentRules.StateSmaller));
            });
        }

        void OwnerAlert_WhenStorageUsesAnotherPort_ShouldPutItInTheCommand()
        {
            var writer = _Cobalt with { Port = 8443 };
            var match = PbsContentRules.Match("ct", "103049", "cobalt", [writer], _Guests);

            var alert = PbsContentRules.OwnerAlert("ct", "103049", "cobalt", "root@pam", match, [writer], "pbs.local");

            Assert.That(alert!.ChangeOwnerCommand, Does.EndWith("--repository 'root@pam@172.21.0.40:8443:backups'"));
        }

        void Match_WhenTemplateHasTheVmId_ShouldMatchItAsATemplate()
        {
            var template = Guest("cob", "Cobalt", 9001, GuestType.Qemu, "tpl") with { IsTemplate = true };

            var match = PbsContentRules.Match("vm", "9001", "cobalt", [_Cobalt], [template]);

            Assert.That((match.Kind, match.IsTemplate, match.Name), Is.EqualTo((PbsMatchKind.Matched, true, "tpl")));
        }

        void OwnerAlert_WhenOwnerIsATokenOfTheWriter_ShouldNotAlert()
        {
            var match = PbsContentRules.Match("vm", "150011", "cobalt", [_Cobalt], _Guests);

            Assert.That(PbsContentRules.OwnerAlert("vm", "150011", "cobalt", "bkp@pbs!pve", match, [_Cobalt], "pbs"), Is.Null);
        }

        // ------------------------------------------------------------------ divers
        void AgeLevel_ShouldFollowTheThresholds(int hours, string level)
        {
            var now = new DateTimeOffset(2026, 10, 3, 12, 0, 0, TimeSpan.Zero);
            Assert.That(PbsContentRules.AgeLevel(now.AddHours(-hours), now, 26, 72), Is.EqualTo(level));
        }

        void GroupStates_WhenSeveralProblems_ShouldGiveThemAll() =>
            Assert.That(PbsContentRules.GroupStates(Group(30, "failed", failedVerifications: 2, vzdumpFailed: true), _Now, 26, 72),
                Is.EqualTo(new[] { "warning", PbsContentRules.StateFailed, PbsContentRules.StateError }));

        void Match_WhenHostGroup_ShouldNotLookForAVm(string type, string id) =>
            Assert.That(PbsContentRules.Match(type, id, "", [_Cobalt], _Guests).Kind, Is.EqualTo(PbsMatchKind.Host));

        // ------------------------------------------------------------------ owner
        void OwnerAccepts_ShouldFollowPbsRule(string owner, string writer, bool accepted) =>
            Assert.That(PbsContentRules.OwnerAccepts(owner, writer), Is.EqualTo(accepted));

        void ChangeOwnerCommand_WhenIpv6Server_ShouldBracketTheAddress() =>
            Assert.That(PbsContentRules.ChangeOwnerCommand("vm/100", "bkp@pbs", "", "fd00::40", "backups"), Does.EndWith("'root@pam@[fd00::40]:backups'"));

        void AgeLevel_WhenNeverBackedUp_ShouldBeDanger() =>
            Assert.That(PbsContentRules.AgeLevel(null, DateTimeOffset.UtcNow, 26, 72), Is.EqualTo("danger"));

        void GroupStates_WhenRecentAndVerified_ShouldOnlyGiveTheAge() =>
            Assert.That(PbsContentRules.GroupStates(Group(1), _Now, 26, 72), Is.EqualTo(new[] { "ok" }));

        void GroupStates_WhenNeverBackedUp_ShouldBeDanger() =>
            Assert.That(PbsContentRules.GroupStates(Group(0) with { LastBackup = null }, _Now, 26, 72), Does.Contain("danger").And.Not.Contain("ok"));

        void GroupStates_WhenAnOlderSnapshotFailedItsVerification_ShouldBeFailed() =>
            Assert.That(PbsContentRules.GroupStates(Group(1, "ok", failedVerifications: 1), _Now, 26, 72), Does.Contain(PbsContentRules.StateFailed));

        void GroupStates_WhenLastSnapshotNeverVerified_ShouldBeUnverified() =>
            Assert.That(PbsContentRules.GroupStates(Group(1, verification: null), _Now, 26, 72), Is.EqualTo(new[] { "ok", PbsContentRules.StateUnverified }));

        void GroupStates_WhenSnapshotsNotRead_ShouldNotClaimUnverified() =>
            Assert.That(PbsContentRules.GroupStates(Group(80, verification: null, snapshotsRead: false), _Now, 26, 72), Is.EqualTo(new[] { "danger" }));

        void Maintenance_ShouldDescribeTheMode(string? raw, string? expected) =>
            Assert.That(PbsContentRules.Maintenance(raw), Is.EqualTo(expected));

        void Namespace_ShouldNormalizeTheRoot(string? ns, string expected) =>
            Assert.That(PbsContentRules.Namespace(ns), Is.EqualTo(expected));

        void SizeDrop_WhenComparedToThePreviousBackup_ShouldGiveTheDropOnlyAtOrAboveTheThreshold(long? last, long? previous, int percent, int? expected) =>
            Assert.That(PbsContentRules.SizeDrop(last, previous, percent), Is.EqualTo(expected));
    }

    // ------------------------------------------------------------------ states of a group ("State" filter of the content)

    private static readonly DateTimeOffset _Now = new(2026, 10, 3, 12, 0, 0, TimeSpan.Zero);

    private static PbsGroupDto Group(int hoursAgo, string? verification = "ok", int failedVerifications = 0, bool snapshotsRead = true,
        bool vzdumpFailed = false) => new()
    {
        BackupType = "vm", BackupId = "150011", LastBackup = _Now.AddHours(-hoursAgo), LastVerification = verification,
        FailedVerifications = failedVerifications, SnapshotsRead = snapshotsRead,
        LastFailure = vzdumpFailed ? new PbsBackupFailureDto { DatacenterId = "cob", DatacenterName = "Cobalt", VmId = 150011, Message = "échec" } : null
    };

    [TestCase("https://pbs.example", "pbs.example", 443)]
    [TestCase("https://pbs.example:8007", "pbs.example", 8007)]
    [TestCase("https://[fd00::5]:8007/", "fd00::5", 8007)]
    public void ApiEndpoint_WhenThePbsIsDeclared_ShouldGiveThePortWilcoReallyJoins(string url, string host, int port) =>
        Assert.That(PbsContentRules.ApiEndpoint(url), Is.EqualTo((host, port)));
}
