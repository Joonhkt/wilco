using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Passkeys (interface): the scope the action asks to sign, and reading the browser response.</summary>
[TestFixture]
public sealed class PasskeyPlanTests
{
    [TestCase(PowerAction.Start, "1111")]
    [TestCase(PowerAction.Shutdown, "1112")]
    [TestCase(PowerAction.Reboot, "1113")]
    [TestCase(PowerAction.Stop, "1114")]
    [TestCase(PowerAction.Reset, "1115")]
    [TestCase(PowerAction.Suspend, "1116")]
    [TestCase(PowerAction.Resume, "1117")]
    public void ForPower_WhenAVmIsTargeted_ShouldSignTheCodeOfTheGestureAndThatVmOnly(PowerAction action, string code)
    {
        var plan = PasskeyPlan.ForPower(action, GuestType.Qemu, 104);

        Assert.That(plan.Gestures, Is.EqualTo(new[] { code }));
        Assert.That(plan.Targets, Is.EqualTo(new[] { "qemu/104" }));
        Assert.That(plan.Count, Is.EqualTo(1));
    }

    [TestCase(false, "2351 2394 2352 2311 2315 2354")]
    [TestCase(true, "2351 2394 2352 2311 2315 2354 2397")]
    public void ForNodeHardware_WhenTheNodeMustBeEmptiedFirst_ShouldAlsoSignAMaintenance(bool drain, string expected) =>
        Assert.That(string.Join(' ', PasskeyPlan.ForNodeHardware(drain).Gestures), Is.EqualTo(expected));

    [Test]
    public void ForNodeScripts_WhenTheScriptIsUpdated_ShouldAlsoSignTheRemovalOfTheBanner() =>
        Assert.That((string.Join(' ', PasskeyPlan.ForNodeScripts().Gestures), PasskeyPlan.ForNodeScripts().Count), Is.EqualTo(("2383 2385", 1)));

    [Test]
    public void ForPower_WhenAContainerIsTargeted_ShouldUseTheContainerObject()
    {
        var plan = PasskeyPlan.ForPower(PowerAction.Reboot, GuestType.Lxc, 201);

        Assert.That(plan.Gestures, Is.EqualTo(new[] { "1213" }));
        Assert.That(plan.Targets, Is.EqualTo(new[] { "lxc/201" }));
    }

    [Test]
    public void ForPower_WhenSeveralGuestsAreTargeted_ShouldCountThemAndListEachOne()
    {
        var plan = PasskeyPlan.ForPower(PowerAction.Reboot, [(GuestType.Qemu, 101), (GuestType.Qemu, 102), (GuestType.Lxc, 201), (GuestType.Qemu, 101)]);

        Assert.That(plan.Gestures, Is.EquivalentTo(new[] { "1113", "1213" }));
        Assert.That(plan.Targets, Is.EquivalentTo(new[] { "qemu/101", "qemu/102", "lxc/201" }));
        Assert.That(plan.Count, Is.EqualTo(4));
    }

    // A lock is removed by a command of the node: same number for a VM and a container, no guest in its path.
    [TestCase(GuestType.Qemu)]
    [TestCase(GuestType.Lxc)]
    public void ForGuest_WhenALockIsRemoved_ShouldSignTheNumberOfTheNodeCommand(GuestType type)
    {
        var plan = PasskeyPlan.ForGuest(type, 201, AuditActions.GuestUnlock);

        Assert.That(plan.Gestures, Is.EqualTo(new[] { OperationCodes.ForAudit(AuditActions.GuestUnlock, AuditEntityTypes.Node)!.Value.ToString() }));
        Assert.That(plan.Targets, Is.Empty);
    }

    [Test]
    public void ToRequest_WhenBuilt_ShouldCarryEverythingTheUserWillSign()
    {
        var plan = PasskeyPlan.ForPower(PowerAction.Stop, GuestType.Qemu, 7);
        var request = plan.ToRequest();

        Assert.That(request.Gestures, Is.EqualTo(plan.Gestures));
        Assert.That(request.Targets, Is.EqualTo(plan.Targets));
        Assert.That(request.Count, Is.EqualTo(1));
    }

    [Test]
    public void GestureLabels_WhenTheCodeIsKnown_ShouldNameTheGestureAndTheObject()
    {
        var labels = PasskeyPlan.ForPower(PowerAction.Reboot, GuestType.Qemu, 104).GestureLabels();

        Assert.That(labels, Has.Count.EqualTo(1));
        Assert.That(labels[0], Does.Not.Contain("1113"));
        Assert.That(labels[0], Does.Contain("("));
    }

    [Test]
    public void GestureLabels_WhenTheCodeIsUnknown_ShouldKeepTheDigits()
    {
        var labels = new PasskeyPlan(["0001", "abc"], [], 1).GestureLabels();

        Assert.That(labels, Is.EqualTo(new[] { "0001", "abc" }));
    }

    // The scope of each family of action windows (codes of docs/numeros.md, targets, number).

    [TestCase(AuditActions.SnapshotCreate, "1141")]
    [TestCase(AuditActions.SnapshotRollback, "1142")]
    [TestCase(AuditActions.SnapshotDelete, "1143")]
    [TestCase(AuditActions.AddDisk, "1163")]
    [TestCase(AuditActions.RemoveDisk, "1180")]
    [TestCase(AuditActions.AddNetwork, "1170")]
    [TestCase(AuditActions.Cdrom, "1164")]
    [TestCase(AuditActions.Migrate, "1121")]
    [TestCase(AuditActions.UpdateConfig, "1151")]
    [TestCase(AuditActions.Firewall, "4251")]
    public void ForGuest_WhenTheActionWritesUnderTheGuestPath_ShouldSignItsCodeAndThatGuestOnly(string audit, string code)
    {
        var plan = PasskeyPlan.ForGuest(GuestType.Qemu, 104, audit);

        Assert.That(plan.Gestures, Is.EqualTo(new[] { code }));
        Assert.That(plan.Targets, Is.EqualTo(new[] { "qemu/104" }));
        Assert.That(plan.Count, Is.EqualTo(1));
    }

    [TestCase(AuditActions.Backup, "1131")]
    [TestCase(AuditActions.Restore, "1132")]
    [TestCase(AuditActions.HaAdd, "1123")]
    [TestCase(AuditActions.Clone, "1172")]
    public void ForGuest_WhenProxmoxDoesNotCarryTheGuestInThePath_ShouldNotBoundTheTargets(string audit, string code)
    {
        var plan = PasskeyPlan.ForGuest(GuestType.Qemu, 104, audit);

        Assert.That(plan.Gestures, Is.EqualTo(new[] { code }));
        Assert.That(plan.Targets, Is.Empty);
    }

    [Test]
    public void ForGuest_WhenTheGuestIsAContainer_ShouldUseTheContainerObject()
    {
        var plan = PasskeyPlan.ForGuest(GuestType.Lxc, 201, AuditActions.SnapshotCreate);

        Assert.That(plan.Gestures, Is.EqualTo(new[] { "1241" }));
        Assert.That(plan.Targets, Is.EqualTo(new[] { "lxc/201" }));
    }

    [Test]
    public void ForGuest_WhenAWindowDoesSeveralThings_ShouldAddTheirCodesAndOperations()
    {
        var plan = PasskeyPlan.ForGuest(GuestType.Qemu, 7, AuditActions.SetAgent, AuditActions.Reboot);

        Assert.That(plan.Gestures, Is.EquivalentTo(new[] { "1152", "1113" }));
        Assert.That(plan.Count, Is.EqualTo(2));
    }

    [Test]
    public void ForGuestAny_WhenTheWindowDoesOneOfSeveral_ShouldAllowEachButCountOnce()
    {
        var plan = PasskeyPlan.ForGuestAny(GuestType.Qemu, 7, AuditActions.SetBalloon, AuditActions.BalloonNow);

        Assert.That(plan.Gestures, Has.Count.EqualTo(2));
        Assert.That(plan.Count, Is.EqualTo(1));
    }

    [TestCase(ToolIds.BulkPower, "1197")]
    [TestCase(ToolIds.BulkSnapshot, "1141")]
    [TestCase(ToolIds.Migration, "1121")]
    [TestCase(ToolIds.BulkProtection, "1139")]
    [TestCase(ToolIds.BulkAgent, "1152")]
    public void ForGuestsTool_WhenAGroupedActionRunsAsAJob_ShouldSignTheCodeOfTheJobOnceForEveryGuest(string tool, string code)
    {
        var plan = PasskeyPlan.ForGuestsTool(tool, [(GuestType.Qemu, 101), (GuestType.Lxc, 201), (GuestType.Qemu, 101)]);

        Assert.That(plan.Gestures, Is.EqualTo(new[] { code }));
        Assert.That(plan.Targets, Is.EquivalentTo(new[] { "qemu/101", "lxc/201" }));
        Assert.That(plan.Count, Is.EqualTo(1), "un job = un n°");
    }

    [Test]
    public void ForGuestsTool_WhenTheJobWritesAwayFromTheGuestPath_ShouldNotBoundTheTargets()
    {
        var plan = PasskeyPlan.ForGuestsTool(ToolIds.BulkHa, [(GuestType.Qemu, 101)]);

        Assert.That(plan.Gestures, Is.EqualTo(new[] { "1123" }));
        Assert.That(plan.Targets, Is.Empty);
    }

    [Test]
    public void ForAudit_WhenTheActionIsOnAPbsServer_ShouldUseThePbsObject()
    {
        var plan = PasskeyPlan.ForAudit(AuditActions.PbsVerify, kind: EndpointKind.Pbs);

        Assert.That(plan.Gestures, Is.EqualTo(new[] { "3134" }));
        Assert.That(plan.Targets, Is.Empty);
    }

    [TestCase(AuditActions.NodeShell, "2392")]
    [TestCase(AuditActions.NodeHostRestore, "2332")]
    [TestCase(AuditActions.NodeAcme, "2355")]
    public void ForAudit_WhenTheActionIsOnANode_ShouldSignTheHostCodeAndTheNodeOnly(string audit, string code)
    {
        var plan = PasskeyPlan.ForAudit(audit, targets: [PasskeyPlan.NodeTarget("pve1")]);

        Assert.That(plan.Gestures, Is.EqualTo(new[] { code }));
        Assert.That(plan.Targets, Is.EqualTo(new[] { "nodes/pve1" }));
    }

    [TestCase(AuditActions.Sdn, "4151")]
    [TestCase(AuditActions.CephPool, "3254")]
    [TestCase(AuditActions.StorageAdd, "3371")]
    [TestCase(AuditActions.BackupJob, "2133")]
    [TestCase(AuditActions.HaRule, "2226")]
    [TestCase(AuditActions.ClusterOptions, "2251")]
    [TestCase(AuditActions.DockerTerminal, "1392")]
    public void ForAudit_WhenTheActionCoversTheDatacenter_ShouldSignItsCodeWithoutTargets(string audit, string code)
    {
        var plan = PasskeyPlan.ForAudit(audit);

        Assert.That(plan.Gestures, Is.EqualTo(new[] { code }));
        Assert.That(plan.Targets, Is.Empty);
        Assert.That(plan.Count, Is.EqualTo(1));
    }

    [TestCase(ToolIds.CephOsd, "3261")]
    [TestCase(ToolIds.CephSetup, "3271")]
    [TestCase(ToolIds.CephScrub, "3255")]
    [TestCase(ToolIds.NodeAdd, "2371")]
    [TestCase(ToolIds.NodeRemove, "2373")]
    [TestCase(ToolIds.Maintenance, "2387")]
    [TestCase(ToolIds.Docker, "1397")]
    [TestCase(ToolIds.PbsGroups, "3197")]
    public void ForTool_WhenTheOperationIsAJob_ShouldSignTheCodeOfItsTool(string tool, string code)
    {
        var plan = PasskeyPlan.ForTool(tool);

        Assert.That(plan.Gestures, Is.EqualTo(new[] { code }));
        Assert.That(plan.Count, Is.EqualTo(1));
    }

    [Test]
    public void ForCodes_WhenAMaintenanceIsLaunchedOrScheduled_ShouldSignBothCodesOnce()
    {
        var plan = PasskeyPlan.ForCodes([OperationCodes.MaintenanceNow, OperationCodes.MaintenanceScheduled]);

        Assert.That(plan.Gestures, Is.EquivalentTo(new[] { "2397", "2387" }));
        Assert.That(plan.Count, Is.EqualTo(1));
    }

    [Test]
    public void ForCode_WhenATaskIsStopped_ShouldSignTheStopCodeOfItsObject()
    {
        var plan = PasskeyPlan.ForCode(OperationCodes.ForStopTask("qmstart", "104"));

        Assert.That(plan.Gestures, Is.EqualTo(new[] { "1199" }));
        Assert.That(plan.Targets, Is.Empty, "l'arrêt d'une tâche passe par /tasks/UPID");
    }

    [Test]
    public void And_WhenOneSideCoversTheWholeDatacenter_ShouldCoverItAllAndAddTheOperations()
    {
        var bounded = PasskeyPlan.ForGuest(GuestType.Qemu, 1, AuditActions.SnapshotCreate);
        var wide = PasskeyPlan.ForAudit(AuditActions.BackupJob);

        var both = bounded.And(wide);

        Assert.That(both.Targets, Is.Empty);
        Assert.That(both.Gestures, Is.EquivalentTo(new[] { "1141", "2133" }));
        Assert.That(both.Count, Is.EqualTo(2));
    }

    [Test]
    public void GestureLabels_WhenEveryFamilyIsBuilt_ShouldNameEveryGestureInWords()
    {
        PasskeyPlan[] plans =
        [
            PasskeyPlan.ForGuest(GuestType.Qemu, 1, AuditActions.AddDisk, AuditActions.Cdrom), PasskeyPlan.ForTool(ToolIds.BulkPower),
            PasskeyPlan.ForAudit(AuditActions.Sdn), PasskeyPlan.ForAudit(AuditActions.CephPool), PasskeyPlan.ForAudit(AuditActions.NodeShell),
            PasskeyPlan.ForAudit(AuditActions.PbsVerify, kind: EndpointKind.Pbs), PasskeyPlan.ForTool(ToolIds.Maintenance)
        ];

        foreach (var plan in plans)
            foreach (var (code, label) in plan.Gestures.Zip(plan.GestureLabels()))
                Assert.That(label, Is.Not.EqualTo(code), $"le geste {code} n'a pas de libellé");
    }

    [Test]
    public void Parse_WhenTheBrowserAnswered_ShouldGiveTheResponse()
    {
        var outcome = PasskeyOutcome.Parse("""{"ok":true,"response":"{\"id\":\"abc\"}"}""");

        Assert.That(outcome.Ok, Is.True);
        Assert.That(outcome.Response, Is.EqualTo("""{"id":"abc"}"""));
    }

    [Test]
    public void Parse_WhenThePersonCancelled_ShouldSayCancelledAndGiveNoResponse()
    {
        var outcome = PasskeyOutcome.Parse("""{"ok":false,"cancelled":true,"error":"NotAllowedError"}""");

        Assert.That(outcome.Ok, Is.False);
        Assert.That(outcome.Cancelled, Is.True);
        Assert.That(outcome.Response, Is.Null);
    }

    [Test]
    public void Parse_WhenSecurityError_ShouldReportOrigin()
    {
        var outcome = PasskeyOutcome.Parse("""{"ok":false,"cancelled":false,"error":"SecurityError"}""");

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Ok, Is.False);
            Assert.That(outcome.ReportsOrigin, Is.True);
            Assert.That(PasskeyOutcome.Parse("""{"ok":false,"error":"NotAllowedError"}""").ReportsOrigin, Is.False);
        });
    }

    [TestCase("https://198.51.100.2:8082/account", "https://wilco.example.com", true)]
    [TestCase("https://wilco.example.com/account", "https://wilco.example.com", false)]
    [TestCase("https://WILCO.example.com:443/", "https://wilco.example.com", false)]
    [TestCase("https://wilco.example.com:8082/", "https://wilco.example.com", true)]
    [TestCase("https://wilco.example.com/", null, false)]
    public void OriginDiffers_WhenOpenedOtherThanConfigured_ShouldSayOnlyForARealGap(string opened, string? configured, bool expected) =>
        Assert.That(PasskeyOutcome.OriginDiffers(opened, configured), Is.EqualTo(expected));

    [TestCase(null)]
    [TestCase("")]
    [TestCase("pas du json")]
    [TestCase("""{"ok":true}""")]
    [TestCase("""{"ok":true,"response":""}""")]
    public void Parse_WhenTheAnswerIsUnreadableOrEmpty_ShouldNeverBeASuccess(string? json)
    {
        var outcome = PasskeyOutcome.Parse(json);

        Assert.That(outcome.Ok, Is.False);
        Assert.That(outcome.Response, Is.Null);
    }

    [Test]
    public void ForGuestDelete_WhenCriticalGesture_ShouldNameEachGuestAndBackupStorage()
    {
        var plan = PasskeyPlan.ForGuestDelete([(GuestType.Qemu, 104), (GuestType.Lxc, 201)], ["local", "local"]);

        Assert.That(plan.Targets, Is.EquivalentTo(new[] { "qemu/104", "lxc/201", "storage/local" }));
    }

    [Test]
    public void ForPbsBackups_WhenTheyLeaveWithTheVm_ShouldCountEachOneOnThePbs()
    {
        var plan = PasskeyPlan.ForPbsBackups(3);

        Assert.That((plan.Gestures.Single(), plan.Targets.Count, plan.Count), Is.EqualTo(("3137", 0, 3)));
    }

    [Test]
    public void ForGuest_WhenDestroy_ShouldBoundToTheGuest()
    {
        var plan = PasskeyPlan.ForGuest(GuestType.Qemu, 104, AuditActions.Destroy);

        Assert.That(plan.Targets, Is.EqualTo(new[] { "qemu/104" }));
    }

    [Test]
    public void ForRestore_WhenAContainerIsReplaced_ShouldCoverTheDirectActionAndTheJob()
    {
        var plan = PasskeyPlan.ForRestore(GuestType.Lxc, 201);

        Assert.Multiple(() =>
        {
            Assert.That(plan.Gestures, Does.Contain(OperationCodes.ForAudit(AuditActions.Restore, AuditEntityTypes.Container)!.Value.ToString()), "lancée tout de suite");
            Assert.That(plan.Gestures, Does.Contain(OperationCodes.ForTool(ToolIds.GuestRestore).ToString()), "derrière un arrêt ou dans la file");
            Assert.That(plan.Targets, Is.Empty, "l'écriture ne porte pas l'invité dans son chemin");
            Assert.That(plan.Count, Is.EqualTo(1), "une seule opération, sous l'un des deux codes");
        });
    }

    [Test]
    public void ForRestore_WhenAVmIsReplaced_ShouldSignASingleCode() =>
        Assert.That(PasskeyPlan.ForRestore(GuestType.Qemu, 101).Gestures, Has.Count.EqualTo(1));

    [Test]
    public void ForNodeRemove_WhenCriticalGesture_ShouldNameWhatThePlanChanges() =>
        Assert.That(PasskeyPlan.ForNodeRemove(new NodeRemovalPlanDto { Node = "pve3", Targets = ["nodes/pve3", "qemu/104"] }).Targets, Is.EqualTo(new[] { "nodes/pve3", "qemu/104" }));

    [Test]
    public void ForContainerConvert_WhenSigned_ShouldNameTheOriginalAndItsNode() =>
        Assert.That(PasskeyPlan.ForContainerConvert(201, "pve1").Targets, Is.EqualTo(new[] { "lxc/201", "nodes/pve1" }));

    [Test]
    public void ForOsType_WhenTooManyVmsToBeNamed_ShouldCoverTheDatacenter()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PasskeyPlan.ForOsType([104, 105]).Targets, Is.EqualTo(new[] { "qemu/104", "qemu/105" }));
            Assert.That(PasskeyPlan.ForOsType([.. Enumerable.Range(100, PasskeyPlan.MaxTargets)]).Targets, Has.Count.EqualTo(PasskeyPlan.MaxTargets));
            Assert.That(PasskeyPlan.ForOsType([.. Enumerable.Range(100, PasskeyPlan.MaxTargets + 1)]).Targets, Is.Empty);
        });
    }

    [TestCase(104, "qemu/104")]
    [TestCase(null)]
    public void ForReadyTemplate_WhenMadeOnTheSpot_ShouldNameTheVm(int? inPlace, params string[] targets) =>
        Assert.That(PasskeyPlan.ForReadyTemplate(inPlace).Targets, Is.EqualTo(targets));
}
