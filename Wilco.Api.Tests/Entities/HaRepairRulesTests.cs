using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>HA service in error: detection from the Proxmox log, choice of action, options put back identically (pure core).</summary>
[TestFixture]
public sealed class HaRepairRulesTests
{
    /// <summary>Log of a refused hamigrate task (pve-node-11 → pve-node-19).</summary>
    private static readonly string[] _HamigrateLog =
    [
        "Requesting HA migration for VM 150012 to node pve-node-19",
        "service 'vm:150012' in error state, must be disabled and fixed first",
        "TASK ERROR: command 'ha-manager migrate vm:150012 pve-node-19' failed: exit code 255"
    ];

    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("SidInError_WhenTheHamigrateLog_ShouldFindTheService", SidInError_WhenTheHamigrateLog_ShouldFindTheService),
            ("SidInError_WhenAnOrdinaryMigrationFailure_ShouldFindNothing", SidInError_WhenAnOrdinaryMigrationFailure_ShouldFindNothing),
            ("VmIdInStepFailure_WhenTheStepKeptEitherLine_ShouldFindTheVm", VmIdInStepFailure_WhenTheStepKeptEitherLine_ShouldFindTheVm),
            ("InError_WhenTheStatusCurrentFormat_ShouldReadTheCrmState", InError_WhenTheStatusCurrentFormat_ShouldReadTheCrmState),
            ("IsHaQuestion_WhenRefusedForHaErrorOrStateInError_ShouldAskTheHaQuestion", IsHaQuestion_WhenRefusedForHaErrorOrStateInError_ShouldAskTheHaQuestion),
            ("AddForm_WhenAllOptions_ShouldKeepEachOneUnchanged", AddForm_WhenAllOptions_ShouldKeepEachOneUnchanged),
            ("AddForm_WhenOptionsAreAbsent_ShouldNotInventAny", AddForm_WhenOptionsAreAbsent_ShouldNotInventAny),
            ("AddCommand_WhenThePutBackFails_ShouldGiveTheSameAddByHand", AddCommand_WhenThePutBackFails_ShouldGiveTheSameAddByHand),
            ("RemoveQuery_WhenTheClusterHasRules_ShouldKeepTheResourceInItsRules", RemoveQuery_WhenTheClusterHasRules_ShouldKeepTheResourceInItsRules),
            ("StartsVm_WhenTheVmRunsOrIsStopped_ShouldSayOnlyWhenHaWillStartIt", StartsVm_WhenTheVmRunsOrIsStopped_ShouldSayOnlyWhenHaWillStartIt),
            ("StillKnown_WhenTheManagerStatusListsTheService_ShouldWaitBeforeTheAdd", StillKnown_WhenTheManagerStatusListsTheService_ShouldWaitBeforeTheAdd),
            ("Choices_WhenTheServiceIsInError_ShouldOfferLeaveHaThenShutdownThenTheUsualOnes", Choices_WhenTheServiceIsInError_ShouldOfferLeaveHaThenShutdownThenTheUsualOnes),
            ("PutBackRefusal_WhenThePutBackWouldStopARunningVm_ShouldRefuse", PutBackRefusal_WhenThePutBackWouldStopARunningVm_ShouldRefuse),
            ("PutBackRefusal_WhenTheManagerAsksAnotherState_ShouldRefuse", PutBackRefusal_WhenTheManagerAsksAnotherState_ShouldRefuse),
            ("UsesRules_WhenTheVersionIsReadOrNot_ShouldDecidePurgeOrRefuse", UsesRules_WhenTheVersionIsReadOrNot_ShouldDecidePurgeOrRefuse),
            ("Repaired_WhenTheServiceIsReadAgain_ShouldBeTrueOnlyOutOfError", Repaired_WhenTheServiceIsReadAgain_ShouldBeTrueOnlyOutOfError),
            ("Warnings_WhenStoppedOrFailback_ShouldSayItBeforeThePutBack", Warnings_WhenStoppedOrFailback_ShouldSayItBeforeThePutBack));
    }

    private static void SidInError_WhenTheHamigrateLog_ShouldFindTheService()
    {
        Assert.That(HaRepairRules.SidInError(_HamigrateLog), Is.EqualTo("vm:150012"));
        Assert.That(HaRepairRules.SidInError("service 'ct:204' in error state, must be disabled and fixed first"), Is.EqualTo("ct:204"));
    }

    private static void SidInError_WhenAnOrdinaryMigrationFailure_ShouldFindNothing()
    {
        Assert.That(HaRepairRules.SidInError("storage 'local-zfs' is not available on node 'pve2'"), Is.Null);
        Assert.That(HaRepairRules.SidInError(_HamigrateLog[2]), Is.Null);
        Assert.That(HaRepairRules.SidInError((string?)null), Is.Null);
    }

    private static void VmIdInStepFailure_WhenTheStepKeptEitherLine_ShouldFindTheVm()
    {
        Assert.That(HaRepairRules.VmIdInStepFailure(_HamigrateLog[1]), Is.EqualTo(150012));
        Assert.That(HaRepairRules.VmIdInStepFailure(_HamigrateLog[2]), Is.EqualTo(150012));
        Assert.That(HaRepairRules.VmIdInStepFailure("migration aborted"), Is.Null);
    }

    private static void InError_WhenTheStatusCurrentFormat_ShouldReadTheCrmState()
    {
        const string json = """
            [{"id":"quorum","type":"quorum","status":"OK","quorate":1},
             {"id":"service:vm:150012","type":"service","sid":"vm:150012","node":"pve-node-11","state":"error","crm_state":"error","request_state":"started","status":"error"},
             {"id":"service:vm:150013","type":"service","sid":"vm:150013","node":"pve-node-11","state":"started","crm_state":"started","request_state":"started","status":"started"}]
            """;
        var items = JsonSerializer.Deserialize<List<PveHaStatusItem>>(json, _Json)!;
        Assert.That(HaRepairRules.InError(items.First(i => i.Sid == "vm:150012").CrmState), Is.True);
        Assert.That(HaRepairRules.InError(items.First(i => i.Sid == "vm:150013").CrmState), Is.False);
    }

    private static void IsHaQuestion_WhenRefusedForHaErrorOrStateInError_ShouldAskTheHaQuestion()
    {
        Assert.That(HaRepairRules.IsHaQuestion(_HamigrateLog[1], "started"), Is.True);
        Assert.That(HaRepairRules.IsHaQuestion(_HamigrateLog[2], "error"), Is.True);
        Assert.That(HaRepairRules.IsHaQuestion("not enough memory on node 'pve2'", "started"), Is.False);
        Assert.That(HaRepairRules.IsHaQuestion("not enough memory on node 'pve2'", null), Is.False);
    }

    private static void AddForm_WhenAllOptions_ShouldKeepEachOneUnchanged()
    {
        // Resource read again in the real format of GET /cluster/ha/resources (numbers as strings or numbers depending on the version).
        const string json = """{"sid":"vm:150012","type":"vm","state":"started","group":"prod","max_restart":"2","max_relocate":3,"comment":"compta prod","failback":0,"digest":"x"}""";
        var resource = JsonSerializer.Deserialize<PveHaResource>(json, _Json)!;
        var form = HaRepairRules.AddForm(GuestOperationsService.OptionsOf("vm:150012", resource));

        Assert.That(form, Is.EquivalentTo(new Dictionary<string, string?>
        {
            ["sid"] = "vm:150012", ["state"] = "started", ["group"] = "prod", ["max_restart"] = "2", ["max_relocate"] = "3", ["comment"] = "compta prod",
            ["failback"] = "0"
        }));
    }

    private static void AddForm_WhenOptionsAreAbsent_ShouldNotInventAny()
    {
        var form = HaRepairRules.AddForm(new HaResourceOptions { Sid = "vm:7", State = "stopped" });
        Assert.That(form, Is.EquivalentTo(new Dictionary<string, string?> { ["sid"] = "vm:7", ["state"] = "stopped" }));
    }

    private static void AddCommand_WhenThePutBackFails_ShouldGiveTheSameAddByHand()
    {
        var command = HaRepairRules.AddCommand(new HaResourceOptions { Sid = "vm:150012", State = "started", Group = "prod", MaxRestart = 1, Comment = "compta prod" });
        Assert.That(command, Is.EqualTo("ha-manager add vm:150012 --state started --group prod --max_restart 1 --comment 'compta prod'"));
        var tricky = HaRepairRules.AddCommand(new HaResourceOptions { Sid = "vm:7", Comment = "l'appli \"$HOME\" `id`" });
        Assert.That(tricky, Is.EqualTo("ha-manager add vm:7 --state started --comment 'l'\\''appli \"$HOME\" `id`'"));
    }

    private static void RemoveQuery_WhenTheClusterHasRules_ShouldKeepTheResourceInItsRules()
    {
        Assert.That(HaRepairRules.RemoveQuery(true), Is.EquivalentTo(new Dictionary<string, string?> { ["purge"] = "0" }));
        Assert.That(HaRepairRules.RemoveQuery(false), Is.Null);
    }

    private static void StartsVm_WhenTheVmRunsOrIsStopped_ShouldSayOnlyWhenHaWillStartIt()
    {
        var started = new HaResourceOptions { Sid = "vm:1", State = "started" };
        Assert.That(HaRepairRules.StartsVm(started, running: true), Is.False);
        Assert.That(HaRepairRules.StartsVm(started, running: false), Is.True);
        Assert.That(HaRepairRules.StartsVm(started with { State = "stopped" }, running: false), Is.False);
    }

    private static void StillKnown_WhenTheManagerStatusListsTheService_ShouldWaitBeforeTheAdd()
    {
        static JsonElement Of(string json) => JsonDocument.Parse(json).RootElement;
        var known = Of("""{"manager_status":{"master_node":"pve-node-11","node_status":{"pve-node-11":"online"},"service_status":{"vm:150012":{"node":"pve-node-11","state":"error","uid":"a"}}}}""");
        var gone = Of("""{"manager_status":{"master_node":"pve-node-11","node_status":{"pve-node-11":"online"},"service_status":{}}}""");
        Assert.That(HaRepairRules.StillKnown(known, "vm:150012"), Is.True);
        Assert.That(HaRepairRules.StillKnown(gone, "vm:150012"), Is.False);
        Assert.That(HaRepairRules.StillKnown(Of("{}"), "vm:150012"), Is.Null);
    }

    private static void Choices_WhenTheServiceIsInError_ShouldOfferLeaveHaThenShutdownThenTheUsualOnes()
    {
        var ids = HaRepairRules.Choices(withUpdate: false).Select(c => c.Id).ToList();
        Assert.That(ids, Is.EqualTo(new[] { HaRepairRules.LeaveAndMove, MaintenanceStuckRules.Shutdown, MaintenanceStuckRules.Ignore, MaintenanceStuckRules.Stop }));
        Assert.That(HaRepairRules.Choices(false)[1].Danger, Is.True);
    }

    private static void PutBackRefusal_WhenThePutBackWouldStopARunningVm_ShouldRefuse()
    {
        Assert.That(HaRepairRules.PutBackRefusal(new HaResourceOptions { Sid = "vm:1", State = "stopped" }, "stopped", running: true, "web"), Is.Not.Null);
        Assert.That(HaRepairRules.PutBackRefusal(new HaResourceOptions { Sid = "vm:1", State = "disabled" }, null, running: true, "web"), Is.Not.Null);
        Assert.That(HaRepairRules.PutBackRefusal(new HaResourceOptions { Sid = "vm:1", State = "started" }, "started", running: true, "web"), Is.Null);
        Assert.That(HaRepairRules.PutBackRefusal(new HaResourceOptions { Sid = "vm:1", State = "enabled" }, "started", running: true, "web"), Is.Null);
        Assert.That(HaRepairRules.PutBackRefusal(new HaResourceOptions { Sid = "vm:1" }, null, running: true, "web"), Is.Null);
        Assert.That(HaRepairRules.PutBackRefusal(new HaResourceOptions { Sid = "vm:1", State = "stopped" }, "stopped", running: false, "web"), Is.Null);
    }

    private static void PutBackRefusal_WhenTheManagerAsksAnotherState_ShouldRefuse()
    {
        // The admin set disabled, the manager has not had its turn yet: the resource still says started.
        Assert.That(HaRepairRules.PutBackRefusal(new HaResourceOptions { Sid = "vm:1", State = "started" }, "disabled", running: true, "web"), Does.Contain("disabled"));
    }

    private static void UsesRules_WhenTheVersionIsReadOrNot_ShouldDecidePurgeOrRefuse()
    {
        Assert.That(HaRepairRules.UsesRules(9), Is.True);
        Assert.That(HaRepairRules.UsesRules(8), Is.False);
        Assert.That(HaRepairRules.UsesRules(null), Is.Null);
        using var version = JsonDocument.Parse("""{"version":"9.0.10","release":"9.0","repoid":"fake1234"}""");
        Assert.That(HaRepairRules.UsesRules(NicPinningRules.PveMajor(version.RootElement)), Is.True);
    }

    private static void Repaired_WhenTheServiceIsReadAgain_ShouldBeTrueOnlyOutOfError()
    {
        Assert.That(HaRepairRules.Repaired("started"), Is.True);
        Assert.That(HaRepairRules.Repaired("request_start"), Is.True);
        Assert.That(HaRepairRules.Repaired("error"), Is.False);
        Assert.That(HaRepairRules.Repaired(null), Is.False);
    }

    private static void Warnings_WhenStoppedOrFailback_ShouldSayItBeforeThePutBack()
    {
        Assert.That(HaRepairRules.Warnings(new HaResourceOptions { Sid = "vm:1", State = "started", Failback = 1 }, running: false), Has.Count.EqualTo(2));
        Assert.That(HaRepairRules.Warnings(new HaResourceOptions { Sid = "vm:1", State = "started", Failback = 0 }, running: true), Is.Empty);
    }
}
