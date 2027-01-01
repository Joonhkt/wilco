using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Rerun of an operation and arming requested, Proxmox errors explained, key refused, stop question on an impossible step.</summary>
[TestFixture]
public sealed class ArmingAndErrorExplanationTests
{
    private const string Number = "11131.26A-42";

    private static AuditEntryDto Entry(string action, bool success = false) =>
        new() { Action = action, Success = success, EntityType = AuditEntityTypes.VirtualMachine, EntityId = "104", EntityName = "compta2", DatacenterId = "dc", OperationNumber = Number };

    /// <summary>Notes about the identity used, written before the action under its number: the action first, then the note, then the arming.</summary>
    [TestCase(AuditActions.ProxmoxIdentityShared)]
    [TestCase(AuditActions.ProxmoxIdentityRefuse)]
    [TestCase(AuditActions.ApiTokenMandateUse)]
    public void MainOf_WhenANoteOfTheIdentityComesFirst_ShouldBeTheActionThenTheNoteThenTheArming(string noted)
    {
        var (arming, note, action, next) = (Entry(AuditActions.Arm), Entry(noted, true), Entry(AuditActions.Start), Entry(AuditActions.Stop));
        AuditEntryDto? Main(params AuditEntryDto[] entries) => OperationRetryRules.MainOf(new OperationDto { Number = Number, Entries = entries });

        Assert.Multiple(() =>
        {
            Assert.That(Main(note, action, next), Is.SameAs(action), "the first action, not the next one");
            Assert.That(Main(arming, note, action), Is.SameAs(action));
            Assert.That(Main(note), Is.SameAs(note));
            Assert.That(Main(arming, note), Is.SameAs(note));
            Assert.That(Main(arming), Is.SameAs(arming));
            Assert.That(Main(), Is.Null);
        });
    }

    [Test]
    public void Title_WhenTheDatacenterIsNotArmed_ShouldSayArmingIsAsked()
    {
        var retry = new OperationRetry("dc", 104, PowerAction.Start, "compta2", "26A-42");

        Assert.Multiple(() =>
        {
            Assert.That(OperationRetryRules.Title(retry, null, armingNeeded: true), Does.Contain("armement demandé"));
            Assert.That(OperationRetryRules.Title(retry, null, armingNeeded: false), Does.Not.Contain("armement"));
            Assert.That(OperationRetryRules.Title(retry, "VM verrouillée", armingNeeded: true), Is.EqualTo("VM verrouillée"), "la raison du grisé passe devant");
        });
    }

    [Test]
    public void NeedsArming_ShouldBeTrueOnlyForAnUnarmedProductionLikeDatacenter()
    {
        Assert.Multiple(() =>
        {
            Assert.That(OperationRetryRules.NeedsArming(new ArmingStatusDto { IsArmed = false }), Is.True);
            Assert.That(OperationRetryRules.NeedsArming(new ArmingStatusDto { IsArmed = true }), Is.False);
            Assert.That(OperationRetryRules.NeedsArming(new ArmingStatusDto { ArmedByDefault = true }), Is.False, "test : armé d'office");
            Assert.That(OperationRetryRules.NeedsArming(null), Is.False);
        });
    }

    [Test]
    public void MissingReason_ShouldExplainWhyThereIsNoRetry()
    {
        var plannerJob = new JobDto { Id = "j1", Tool = ToolIds.ActionPlanner, Title = "Nuit", DatacenterId = "dc", DatacenterName = "DC", RequestedBy = "x" };
        var otherJob = plannerJob with { Tool = "bulk-power" };
        Assert.Multiple(() =>
        {
            Assert.That(OperationRetryRules.MissingReason(new OperationDto { Number = Number, Entries = [Entry(AuditActions.Start)] }), Is.Null, "se relance : pas de raison");
            Assert.That(OperationRetryRules.MissingReason(new OperationDto { Number = Number, Entries = [Entry(AuditActions.Start, success: true)] }), Is.Null, "réussie");
            Assert.That(OperationRetryRules.MissingReason(new OperationDto { Number = Number, Entries = [Entry(AuditActions.Shutdown)] }), Does.Contain("options"));
            Assert.That(OperationRetryRules.MissingReason(new OperationDto { Number = Number, Entries = [Entry(AuditActions.Start)], Job = plannerJob }), Does.Contain("Exécuter maintenant"));
            Assert.That(OperationRetryRules.MissingReason(new OperationDto { Number = Number, Entries = [Entry(AuditActions.Start)], Job = otherJob }), Does.Contain("lot"));
            Assert.That(OperationRetryRules.MissingReason(null), Is.Null);
        });
    }

    [Test]
    public void MissingReason_WhenNoStepOfTheBatchCanBeRetried_ShouldNotPromiseARetryButtonOnItsPage()
    {
        var batch = new JobDto { Id = "j1", Tool = "bulk-power", Title = "Lot", DatacenterId = "dc", DatacenterName = "DC", RequestedBy = "x" };
        var withRetry = batch with { Steps = [new JobStepDto { Index = 0, Label = "VM", CanRetry = true }] };
        OperationDto Failed(JobDto job) => new() { Number = Number, Entries = [Entry(AuditActions.Start)], Job = job };

        Assert.Multiple(() =>
        {
            Assert.That(OperationRetryRules.MissingReason(Failed(batch)), Does.Contain("aucune de ses étapes"));
            Assert.That(OperationRetryRules.MissingReason(Failed(withRetry)), Does.Contain("étape par étape"));
        });
    }

    [Test]
    public void BulkSnapshotTitle_WhenOneVm_ShouldNotUseThePluralInEnglish()
    {
        var english = new System.Globalization.CultureInfo("en");

        Assert.Multiple(() =>
        {
            Assert.That(string.Format(english, Messages.ResourceManager.GetString("Job_BulkSnapshot_TitleOne", english)!, 1, "x"), Is.EqualTo("Snapshot \"x\" of 1 VM"));
            Assert.That(string.Format(english, Messages.ResourceManager.GetString("Job_BulkSnapshot_Title", english)!, 3, "x"), Is.EqualTo("Snapshot \"x\" of 3 VMs"));
        });
    }

    [TestCase("VM 104 qmp command 'guest-ping' failed - got timeout", "pas répondu")]
    [TestCase("can't lock file '/var/lock/qemu-server/lock-104.conf' - got timeout", "autre opération")]
    [TestCase("VM is locked (backup)", "verrouillée")]
    [TestCase("no space left on device", "plus de place")]
    [TestCase("cluster not ready - no quorum?", "quorum")]
    [TestCase("500 Permission check failed (/vms/104, VM.PowerMgmt)", "droit")]
    [TestCase("QEMU guest agent is not running", "agent")]
    public void Explain_WhenACommonProxmoxError_ShouldGiveASentenceAndWhatToDo(string raw, string expected)
    {
        var hint = ProxmoxErrorRules.Explain(raw);

        Assert.Multiple(() =>
        {
            Assert.That(hint, Is.Not.Null);
            Assert.That(hint!.Sentence, Does.Contain(expected));
            Assert.That(hint.Todo, Is.Not.Empty);
        });
    }

    [Test]
    public void Explain_WhenUnknownOrEmpty_ShouldInventNothing()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ProxmoxErrorRules.Explain("zorglub exploded"), Is.Null);
            Assert.That(ProxmoxErrorRules.Explain("  "), Is.Null);
            Assert.That(ProxmoxErrorRules.Explain(null), Is.Null);
        });
    }

    [Test]
    public void KeyRefused_ShouldOfferRepasteOnlyWhenTheKeyIsRefusedOrBroken()
    {
        Assert.Multiple(() =>
        {
            Assert.That(NodeShellRouteRules.KeyRefused(NodeShellFallback.PtyRefused), Is.True);
            Assert.That(NodeShellRouteRules.KeyRefused(NodeShellFallback.SshFailed), Is.True);
            Assert.That(NodeShellRouteRules.KeyRefused(NodeShellFallback.HostKeyChanged), Is.True);
            Assert.That(NodeShellRouteRules.KeyRefused(NodeShellFallback.ScriptTooOld), Is.True);
            Assert.That(NodeShellRouteRules.KeyRefused(NodeShellFallback.NoKey), Is.False);
            Assert.That(NodeShellRouteRules.KeyRefused(NodeShellFallback.RemoteConnector), Is.False);
            Assert.That(NodeShellRouteRules.KeyRefused(NodeShellFallback.None), Is.False);
        });
    }

    private static ClusterPlanStepDto Step(ClusterPlanVerdict verdict, params int[] suggestion) => new()
    {
        Number = 2, Node = "pve-demo3", Verdict = verdict, ShutdownSuggestion = suggestion,
        Guests = [new MaintenanceGuestDto { VmId = 104, Name = "vm-windows" }, new MaintenanceGuestDto { VmId = 105, Name = "sql-demo" }]
    };

    [Test]
    public void Question_WhenAnImpossibleStepHasVmsWithoutRoom_ShouldAskToShutThemDownDuringTheStep()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ClusterPlanQuestionRules.Question(Step(ClusterPlanVerdict.Impossible, 104)), Does.Contain("vm-windows").And.Contain("étape 2").And.Contain("?"));
            Assert.That(ClusterPlanQuestionRules.Question(Step(ClusterPlanVerdict.Impossible, 104, 105)), Does.Contain("vm-windows\nsql-demo"));
            Assert.That(ClusterPlanQuestionRules.Question(Step(ClusterPlanVerdict.Impossible)), Is.Null, "rien à proposer");
            Assert.That(ClusterPlanQuestionRules.Question(Step(ClusterPlanVerdict.Feasible, 104)), Is.Null, "étape possible");
            Assert.That(ClusterPlanQuestionRules.Question(null), Is.Null);
        });
    }

    [Test]
    public void Server_WhenTheStepIsImpossibleWithVmsWithoutRoom_ShouldPutTheQuestionOnTheLine()
    {
        var node = new ClusterUpdateNodeDto { Node = "pve-demo3", Online = true, Packages = 1 };

        var line = ClusterSimulationRules.Server(ClusterMaintenanceAction.Update, node, null, Step(ClusterPlanVerdict.Impossible, 104) with { Reason = "brut" });

        Assert.Multiple(() =>
        {
            Assert.That(line.Status, Is.EqualTo(MaintenanceCheckStatus.Blocking), "Lancer reste grisé tant qu'on n'a pas répondu");
            Assert.That(line.Reason, Does.Contain("vm-windows").And.Contain("?"));
        });
    }
}
