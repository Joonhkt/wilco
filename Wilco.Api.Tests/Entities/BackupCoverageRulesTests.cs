using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>VM page: which scheduled backup the VM is in.</summary>
[TestFixture]
public sealed class BackupCoverageRulesTests
{
    private static GuestSummary Vm(int vmId = 101, string name = "dev-web-01", string status = "running", bool template = false, string node = "pve1",
        params string[] tags) =>
        new() { DatacenterId = "dc", DatacenterName = "DC", VmId = vmId, Name = name, Status = status, IsTemplate = template, Node = node, Tags = tags };

    private static readonly IReadOnlyList<string> _Eval = ["eval-"];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Uncovered_WhenDatacenterBlockIsBuilt_ShouldListExactlyTheVmsWhoseSheetRaisesTheAlarm", Uncovered_WhenDatacenterBlockIsBuilt_ShouldListExactlyTheVmsWhoseSheetRaisesTheAlarm),
            ("CreatedBy_ShouldReadTheGuestOfAFinishedCreation", CreatedBy_ShouldReadTheGuestOfAFinishedCreation),
            ("ForGuest_WhenNoActiveJobTakesARunningVm_ShouldRaiseTheAlarmAndOfferTheJobs", ForGuest_WhenNoActiveJobTakesARunningVm_ShouldRaiseTheAlarmAndOfferTheJobs),
            ("Activated_WhenActivatingADisabledJob_ShouldChangeOnlyEnabled", Activated_WhenActivatingADisabledJob_ShouldChangeOnlyEnabled),
            ("Classify_WhenAPrefixIsLeftOut_ShouldNotCiteItsVmsInHealth", Classify_WhenAPrefixIsLeftOut_ShouldNotCiteItsVmsInHealth),
            ("ForGuest_WhenTwoJobsTakeIt_ShouldListBothWithoutAlarm", ForGuest_WhenTwoJobsTakeIt_ShouldListBothWithoutAlarm),
            ("ForGuest_WhenTheVmIsADeclaredPbs_ShouldStayGreyWithoutAlarm", ForGuest_WhenTheVmIsADeclaredPbs_ShouldStayGreyWithoutAlarm),
            ("ForGuest_WhenOnlyADisabledJobTakesIt_ShouldBeUncoveredWithTheDisabledJob", ForGuest_WhenOnlyADisabledJobTakesIt_ShouldBeUncoveredWithTheDisabledJob),
            ("ForGuest_WhenATemplate_ShouldStayGreyWithoutCandidates", ForGuest_WhenATemplate_ShouldStayGreyWithoutCandidates),
            ("""ForGuest_WhenNoBackupIsExpected_ShouldBeGreyButStillOfferTheJobs ("eval-test-03", "running", new string[0], GuestPlanState.TestVm)""", () => ForGuest_WhenNoBackupIsExpected_ShouldBeGreyButStillOfferTheJobs("eval-test-03", "running", Array.Empty<string>(), GuestPlanState.TestVm)),
            ("""ForGuest_WhenNoBackupIsExpected_ShouldBeGreyButStillOfferTheJobs ("web", "running", new[] { "NoBackup" }, GuestPlanState.Excluded)""", () => ForGuest_WhenNoBackupIsExpected_ShouldBeGreyButStillOfferTheJobs("web", "running", new[] { "NoBackup" }, GuestPlanState.Excluded)),
            ("""ForGuest_WhenNoBackupIsExpected_ShouldBeGreyButStillOfferTheJobs ("web", "stopped", new[] { "labo" }, GuestPlanState.Excluded)""", () => ForGuest_WhenNoBackupIsExpected_ShouldBeGreyButStillOfferTheJobs("web", "stopped", new[] { "labo" }, GuestPlanState.Excluded)),
            ("""ForGuest_WhenNoBackupIsExpected_ShouldBeGreyButStillOfferTheJobs ("web", "stopped", new string[0], GuestPlanState.Stopped)""", () => ForGuest_WhenNoBackupIsExpected_ShouldBeGreyButStillOfferTheJobs("web", "stopped", Array.Empty<string>(), GuestPlanState.Stopped)),
            ("PbsGuestNames_WhenTheServerIsDeclaredUnderAnotherName_ShouldAlsoMatchItsHostName", PbsGuestNames_WhenTheServerIsDeclaredUnderAnotherName_ShouldAlsoMatchItsHostName),
            ("ToOffer_ShouldKeepNewVmsInNoJobEvenStoppedButNotTemplatesTestVmsNorCovered", ToOffer_ShouldKeepNewVmsInNoJobEvenStoppedButNotTemplatesTestVmsNorCovered),
            ("Taken_WhenTheJobIsDisabled_ShouldListTheVmsItWouldTakeBack", Taken_WhenTheJobIsDisabled_ShouldListTheVmsItWouldTakeBack),
            ("ForGuest_WhenATestVmIsInAJob_ShouldBeCovered", ForGuest_WhenATestVmIsInAJob_ShouldBeCovered),
            ("ParsePrefixes_WhenSeparatorsAreMixed_ShouldKeepEachPrefixOnce", ParsePrefixes_WhenSeparatorsAreMixed_ShouldKeepEachPrefixOnce),
            ("""ForGuest_WhenPrefixesAreSet_ShouldOnlyLeaveOutTheirVms ("", "eval-1", GuestPlanState.Uncovered)""", () => ForGuest_WhenPrefixesAreSet_ShouldOnlyLeaveOutTheirVms("", "eval-1", GuestPlanState.Uncovered)),
            ("""ForGuest_WhenPrefixesAreSet_ShouldOnlyLeaveOutTheirVms ("eval-", "eval-1", GuestPlanState.TestVm)""", () => ForGuest_WhenPrefixesAreSet_ShouldOnlyLeaveOutTheirVms("eval-", "eval-1", GuestPlanState.TestVm)),
            ("""ForGuest_WhenPrefixesAreSet_ShouldOnlyLeaveOutTheirVms ("test-, tmp-", "TMP-essai", GuestPlanState.TestVm)""", () => ForGuest_WhenPrefixesAreSet_ShouldOnlyLeaveOutTheirVms("test-, tmp-", "TMP-essai", GuestPlanState.TestVm)),
            ("""ForGuest_WhenPrefixesAreSet_ShouldOnlyLeaveOutTheirVms ("test-, tmp-", "eval-1", GuestPlanState.Uncovered)""", () => ForGuest_WhenPrefixesAreSet_ShouldOnlyLeaveOutTheirVms("test-, tmp-", "eval-1", GuestPlanState.Uncovered)),
            ("""MissingPrivilege_WhenProxmoxRefusesTheRead_ShouldNameTheRight ("Droits insuffisants du jeton d'API sur « Lyon Lab » : Permission check failed (/, Sys.Audit)", "/", "Sys.Audit")""", () => MissingPrivilege_WhenProxmoxRefusesTheRead_ShouldNameTheRight("Droits insuffisants du jeton d'API sur « Lyon Lab » : Permission check failed (/, Sys.Audit)", "/", "Sys.Audit")),
            ("""MissingPrivilege_WhenProxmoxRefusesTheRead_ShouldNameTheRight ("Permission check failed (/nodes/pve1,Sys.Audit)", "/nodes/pve1", "Sys.Audit")""", () => MissingPrivilege_WhenProxmoxRefusesTheRead_ShouldNameTheRight("Permission check failed (/nodes/pve1,Sys.Audit)", "/nodes/pve1", "Sys.Audit")),
            ("""MissingPrivilege_WhenAnotherError_ShouldGiveNothing ("Proxmox « Lyon Lab » injoignable")""", () => MissingPrivilege_WhenAnotherError_ShouldGiveNothing("Proxmox « Lyon Lab » injoignable")),
            ("MissingPrivilege_WhenAnotherError_ShouldGiveNothing (null)", () => MissingPrivilege_WhenAnotherError_ShouldGiveNothing(null)));

        void Uncovered_WhenDatacenterBlockIsBuilt_ShouldListExactlyTheVmsWhoseSheetRaisesTheAlarm()
        {
            GuestSummary[] guests =
            [
                Vm(100, "web-01"), Vm(104, "vm-windows", status: "stopped"), Vm(106, "cl-devssh-1", tags: "labo"), Vm(107, "eval-1"),
                Vm(230, "pbs1"), Vm(231, "app-demo2"), Vm(9000, "tpl", template: true)
            ];
            BackupJobDto[] jobs = [_Small];
            string[] pbs = ["pbs1"];

            Assert.Multiple(() =>
            {
                Assert.That(BackupCoverageRules.Uncovered(guests, jobs, pbs, _Eval).Select(g => g.Name), Is.EqualTo(new[] { "app-demo2" }));
                Assert.That(BackupCoverageRules.Uncovered(guests, jobs, pbs, _Eval), Is.EqualTo(guests.Where(g => BackupCoverageRules.ForGuest(g, jobs, pbs, _Eval).Alarm)));
            });
        }

        void CreatedBy_ShouldReadTheGuestOfAFinishedCreation()
        {
            var fautes = new List<string>();
            foreach (var (tool, state, origin, expected) in CreatedBy_ShouldReadTheGuestOfAFinishedCreationCases)
            {
                try { Check(tool, state, origin, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({tool}, {state}, {origin}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string tool, JobState state, string origin, int? expected)
            {
                var job = new JobDto { Id = "j", Tool = tool, Title = "t", DatacenterId = "paris", DatacenterName = "Paris", RequestedBy = "a", State = state, Origin = origin };

                Assert.That(BackupCoverageRules.CreatedBy(job)?.VmId, Is.EqualTo(expected));
            }
        }

        void ForGuest_WhenNoActiveJobTakesARunningVm_ShouldRaiseTheAlarmAndOfferTheJobs()
        {
            var plan = BackupCoverageRules.ForGuest(Vm(105), [_Small, _Pool, _Weekly with { Excluded = [105] }, _Nightly, _OtherNode]);

            Assert.Multiple(() =>
            {
                Assert.That(plan.State, Is.EqualTo(GuestPlanState.Uncovered));
                Assert.That(plan.Alarm, Is.True);
                Assert.That(plan.Candidates.Select(j => j.Id), Is.EqualTo(new[] { "backup-nightly", "petit", "backup-hebdo" }),
                    "la plus grande liste d'abord (cochée d'office), ni pool ni sauvegarde d'un autre nœud");
            });
        }

        void Activated_WhenActivatingADisabledJob_ShouldChangeOnlyEnabled()
        {
            var job = _Nightly with { Enabled = false, Schedule = "sat 01:10", Storage = "nfs-backup", KeepWeekly = 4 };

            var request = BackupCoverageRules.Activated(job);

            Assert.Multiple(() =>
            {
                Assert.That(request.Enabled, Is.True);
                Assert.That((request.Id, request.Schedule, request.Storage, request.KeepWeekly), Is.EqualTo(("backup-nightly", "sat 01:10", "nfs-backup", (int?)4)));
                Assert.That(request.VmIds, Is.EqualTo(new[] { 100, 101, 102 }));
            });
        }

        void Classify_WhenAPrefixIsLeftOut_ShouldNotCiteItsVmsInHealth()
        {
            GuestSummary[] guests = [Vm(105, "eval-1"), Vm(106, "web-01")];
            var now = DateTimeOffset.UnixEpoch.AddDays(100);

            Assert.Multiple(() =>
            {
                Assert.That(BackupPolicy.Classify(guests, new Dictionary<int, long>(), now, 48, 7).Missing.Select(g => g.Name), Is.EqualTo(new[] { "eval-1", "web-01" }),
                    "base neutre : aucune VM écartée d'office");
                Assert.That(BackupPolicy.Classify(guests, new Dictionary<int, long>(), now, 48, 7, null, _Eval).Missing.Select(g => g.Name), Is.EqualTo(new[] { "web-01" }));
            });
        }

        void ForGuest_WhenTwoJobsTakeIt_ShouldListBothWithoutAlarm()
        {
            var plan = BackupCoverageRules.ForGuest(Vm(), [_Nightly, _Weekly, _Small]);

            Assert.Multiple(() =>
            {
                Assert.That(plan.State, Is.EqualTo(GuestPlanState.Covered));
                Assert.That(plan.Covering.Select(j => j.Id), Is.EqualTo(new[] { "backup-nightly", "backup-hebdo" }));
                Assert.That(plan.Alarm, Is.False);
            });
        }

        void ForGuest_WhenTheVmIsADeclaredPbs_ShouldStayGreyWithoutAlarm()
        {
            var plan = BackupCoverageRules.ForGuest(Vm(230, "pbs1"), [_Small], ["PBS1"]);

            Assert.Multiple(() =>
            {
                Assert.That(plan.State, Is.EqualTo(GuestPlanState.Pbs));
                Assert.That(plan.Alarm, Is.False);
                Assert.That(BackupCoverageRules.ForGuest(Vm(230, "pbs1"), [_Small]).Alarm, Is.True, "sans serveur PBS déclaré à ce nom");
            });
        }

        void ForGuest_WhenOnlyADisabledJobTakesIt_ShouldBeUncoveredWithTheDisabledJob()
        {
            var plan = BackupCoverageRules.ForGuest(Vm(105), [_Weekly with { Enabled = false }, _Nightly]);

            Assert.Multiple(() =>
            {
                Assert.That(plan.State, Is.EqualTo(GuestPlanState.Uncovered));
                Assert.That(plan.Disabled.Select(j => j.Id), Is.EqualTo(new[] { "backup-hebdo" }));
                Assert.That(plan.Candidates.Select(j => j.Id), Is.EqualTo(new[] { "backup-nightly" }), "une désactivée n'accueille pas");
            });
        }

        void ForGuest_WhenATemplate_ShouldStayGreyWithoutCandidates()
        {
            var plan = BackupCoverageRules.ForGuest(Vm(9004, "tpl-ad-entra", "stopped", template: true), [_Weekly]);

            Assert.Multiple(() =>
            {
                Assert.That(plan.State, Is.EqualTo(GuestPlanState.Template));
                Assert.That(plan.Alarm, Is.False);
                Assert.That(plan.Candidates, Is.Empty);
            });
        }

        void ForGuest_WhenNoBackupIsExpected_ShouldBeGreyButStillOfferTheJobs(string name, string status, string[] tags, GuestPlanState expected)
        {
            var plan = BackupCoverageRules.ForGuest(Vm(105, name, status, tags: tags), [_Nightly], null, _Eval);

            Assert.Multiple(() =>
            {
                Assert.That(plan.State, Is.EqualTo(expected));
                Assert.That(plan.Alarm, Is.False, "gris, sans alarme pour une VM arrêtée");
                Assert.That(plan.Candidates.Select(j => j.Id), Is.EqualTo(new[] { "backup-nightly" }));
            });
        }

        void PbsGuestNames_WhenTheServerIsDeclaredUnderAnotherName_ShouldAlsoMatchItsHostName()
        {
            // Server declared "PBS Labo" at the address of pbs1: VM pbs1 is recognized as the PBS (grey, never "not covered").
            var names = BackupCoverageRules.PbsGuestNames([("PBS Labo", "https://pbs1.example.com:8007"), ("pbs2", "https://198.51.100.9:8007"), ("pbs3", null)]);

            Assert.Multiple(() =>
            {
                Assert.That(names, Is.EqualTo(new[] { "PBS Labo", "pbs1.example.com", "pbs1", "pbs2", "pbs3" }));
                Assert.That(BackupCoverageRules.ForGuest(Vm(name: "pbs1"), [], names).State, Is.EqualTo(GuestPlanState.Pbs));
            });
        }

        void ToOffer_ShouldKeepNewVmsInNoJobEvenStoppedButNotTemplatesTestVmsNorCovered()
        {
            GuestSummary[] guests = [Vm(230, "web-01"), Vm(231, "web-02", status: "stopped"), Vm(101), Vm(232, "eval-x"), Vm(9000, "tpl", template: true)];

            Assert.Multiple(() =>
            {
                Assert.That(BackupCoverageRules.ToOffer(guests, [_Nightly], null, _Eval).Select(g => g.VmId), Is.EqualTo(new[] { 230, 231 }));
                Assert.That(BackupCoverageRules.ToOffer(guests, [_Pool]), Is.Empty, "aucune sauvegarde ne peut les accueillir");
            });
        }

        void Taken_WhenTheJobIsDisabled_ShouldListTheVmsItWouldTakeBack()
        {
            var job = _Weekly with { Enabled = false, Excluded = [102] };

            Assert.That(BackupCoverageRules.Taken(job, [Vm(102, "c"), Vm(101, "b"), Vm(100, "a")]).Select(g => g.Name), Is.EqualTo(new[] { "a", "b" }));
        }

        void ForGuest_WhenATestVmIsInAJob_ShouldBeCovered() =>
            Assert.That(BackupCoverageRules.ForGuest(Vm(101, "eval-test-03"), [_Nightly], null, _Eval).State, Is.EqualTo(GuestPlanState.Covered));

        void ParsePrefixes_WhenSeparatorsAreMixed_ShouldKeepEachPrefixOnce() =>
            Assert.That(BackupCoverageRules.ParsePrefixes(" eval-, test-;tmp-  EVAL- \n"), Is.EqualTo(new[] { "eval-", "test-", "tmp-" }));

        void ForGuest_WhenPrefixesAreSet_ShouldOnlyLeaveOutTheirVms(string setting, string name, GuestPlanState expected) =>
            Assert.That(BackupCoverageRules.ForGuest(Vm(105, name), [_Small], null, BackupCoverageRules.ParsePrefixes(setting)).State, Is.EqualTo(expected));

        void MissingPrivilege_WhenProxmoxRefusesTheRead_ShouldNameTheRight(string error, string path, string privilege) =>
            Assert.That(BackupCoverageRules.MissingPrivilege(error), Is.EqualTo((path, privilege)));

        void MissingPrivilege_WhenAnotherError_ShouldGiveNothing(string? error) =>
            Assert.That(BackupCoverageRules.MissingPrivilege(error), Is.Null);
    }

    private static readonly BackupJobDto _Nightly = new() { Id = "backup-nightly", Selection = BackupSelection.VmIds, VmIds = [100, 101, 102] };
    private static readonly BackupJobDto _Small = new() { Id = "petit", Selection = BackupSelection.VmIds, VmIds = [100] };
    private static readonly BackupJobDto _Weekly = new() { Id = "backup-hebdo", Selection = BackupSelection.All };
    private static readonly BackupJobDto _Pool = new() { Id = "pool", Selection = BackupSelection.Pool, Pool = "acme" };
    private static readonly BackupJobDto _OtherNode = new() { Id = "noeud2", Selection = BackupSelection.VmIds, VmIds = [100], Node = "pve2" };

    private static readonly (string tool, JobState state, string origin, int? expected)[] CreatedBy_ShouldReadTheGuestOfAFinishedCreationCases =
    [
        ("new-vm", JobState.Ok, "/datacenters/paris/vms/230041", 230041),
        ("new-lxc", JobState.Warning, "/datacenters/paris/vms/230041", 230041),
        ("clone", JobState.Ok, "/datacenters/paris/vms/230041", 230041),
        ("new-vm", JobState.Error, "/datacenters/paris/vms/230041", null),
        ("maintenance", JobState.Ok, "/datacenters/paris/vms/230041", null),
        ("new-vm", JobState.Ok, "/inventory?dc=paris", null),
    ];
}
