using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>"Apply the proposed solution": actions offered, their right, their state and the log requests.</summary>
[TestFixture]
public sealed class AiSolutionRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Applies_WhenTheTaskIsOlderThanTheVmOrTheStateRefusesIt_ShouldHideTheButton", Applies_WhenTheTaskIsOlderThanTheVmOrTheStateRefusesIt_ShouldHideTheButton),
            ("NodeOf_ShouldGiveTheOneNodeOfTheFindingOrNothing", NodeOf_ShouldGiveTheOneNodeOfTheFindingOrNothing),
            ("GuestOf_WhenTheFindingNamesSeveralVmsOrANode_ShouldGiveNothing", GuestOf_WhenTheFindingNamesSeveralVmsOrANode_ShouldGiveNothing),
            ("ForTask_WhenTheTaskTargetsAVm_ShouldOfferGuestActionsAndStartWithTheCause", ForTask_WhenTheTaskTargetsAVm_ShouldOfferGuestActionsAndStartWithTheCause),
            ("GuestOf_WhenTheFindingNamesOneVm_ShouldGiveItsDatacenterAndNumber", GuestOf_WhenTheFindingNamesOneVm_ShouldGiveItsDatacenterAndNumber),
            ("ForLog_WhenTheLogIsLong_ShouldKeepItsLastLines", ForLog_WhenTheLogIsLong_ShouldKeepItsLastLines),
            ("Capability_WhenAGestureIsProposed_ShouldBeTheFunctionTheApiRequires (AiSolutionAction.Unlock, Capabilities.VmConfig)", () => Capability_WhenAGestureIsProposed_ShouldBeTheFunctionTheApiRequires(AiSolutionAction.Unlock, Capabilities.VmConfig)),
            ("Capability_WhenAGestureIsProposed_ShouldBeTheFunctionTheApiRequires (AiSolutionAction.Start, Capabilities.VmPower)", () => Capability_WhenAGestureIsProposed_ShouldBeTheFunctionTheApiRequires(AiSolutionAction.Start, Capabilities.VmPower)),
            ("Capability_WhenAGestureIsProposed_ShouldBeTheFunctionTheApiRequires (AiSolutionAction.Stop, Capabilities.VmPower)", () => Capability_WhenAGestureIsProposed_ShouldBeTheFunctionTheApiRequires(AiSolutionAction.Stop, Capabilities.VmPower)),
            ("""ForTask_WhenTheTaskIsNotAboutAVm_ShouldOfferNoAction ("aptupdate", "")""", () => ForTask_WhenTheTaskIsNotAboutAVm_ShouldOfferNoAction("aptupdate", "")),
            ("""ForTask_WhenTheTaskIsNotAboutAVm_ShouldOfferNoAction ("vncproxy", "abc")""", () => ForTask_WhenTheTaskIsNotAboutAVm_ShouldOfferNoAction("vncproxy", "abc")),
            ("ForLog_WhenTheLogIsEmpty_ShouldGiveNoRequest", ForLog_WhenTheLogIsEmpty_ShouldGiveNoRequest));

        void Applies_WhenTheTaskIsOlderThanTheVmOrTheStateRefusesIt_ShouldHideTheButton()
        {
            var created = new DateTimeOffset(2026, 10, 18, 10, 0, 0, TimeSpan.Zero);
            GuestDetailDto Guest(string status, string? locked = null, params PowerAction[] allowed) => new()
            {
                Datacenter = new DatacenterRef("dc", "DC", DatacenterProtection.Test),
                Summary = new GuestSummary { DatacenterId = "dc", DatacenterName = "DC", VmId = 104, Name = "compta2", Status = status, Lock = locked },
                AllowedActions = allowed, CreatedAt = created
            };
            var stopped = Guest("stopped", null, PowerAction.Start);
            var running = Guest("running", null, PowerAction.Shutdown, PowerAction.Stop, PowerAction.Reboot);

            Assert.Multiple(() =>
            {
                Assert.That(AiSolutionRules.Applies(AiSolutionAction.Stop, stopped, created.AddHours(1)), Is.False, "Forcer l'arrêt d'une VM arrêtée");
                Assert.That(AiSolutionRules.Applies(AiSolutionAction.Start, stopped, created.AddHours(1)), Is.True);
                Assert.That(AiSolutionRules.Applies(AiSolutionAction.Stop, running, created.AddDays(-3)), Is.False, "tâche d'une ancienne VM au même n°");
                Assert.That(AiSolutionRules.Applies(AiSolutionAction.Stop, running, null), Is.True, "alerte sans tâche");
                Assert.That(AiSolutionRules.Applies(AiSolutionAction.Unlock, running, null), Is.False, "rien à débloquer");
                Assert.That(AiSolutionRules.Applies(AiSolutionAction.Unlock, Guest("running", "backup"), null), Is.True);
            });
        }

        void NodeOf_ShouldGiveTheOneNodeOfTheFindingOrNothing()
        {
            var byLink = new HealthFindingDto { Category = "Nœud", Title = "pve1", Link = "/datacenters/paris/nodes/pve%201?tab=updates" };
            var byItems = new HealthFindingDto
            {
                Category = "VM", Title = "t", Link = "/datacenters/paris",
                Items = [new HealthItemDto { Label = "a", Link = "/datacenters/paris/nodes/pve2" }, new HealthItemDto { Label = "b", Link = "/datacenters/paris/nodes/pve2/x" }]
            };
            var two = new HealthFindingDto
            {
                Category = "VM", Title = "t",
                Items = [new HealthItemDto { Label = "a", Link = "/datacenters/paris/nodes/pve1" }, new HealthItemDto { Label = "b", Link = "/datacenters/paris/nodes/pve2" }]
            };

            Assert.Multiple(() =>
            {
                Assert.That(AiSolutionRules.NodeOf(byLink), Is.EqualTo("pve 1"));
                Assert.That(AiSolutionRules.NodeOf(byItems), Is.EqualTo("pve2"));
                Assert.That(AiSolutionRules.NodeOf(two), Is.Null);
            });
        }

        void GuestOf_WhenTheFindingNamesSeveralVmsOrANode_ShouldGiveNothing()
        {
            var two = new HealthFindingDto
            {
                Category = "VM", Title = "2 VM",
                Items = [new HealthItemDto { Label = "a", Link = "/datacenters/paris/vms/1" }, new HealthItemDto { Label = "b", Link = "/datacenters/paris/vms/2" }]
            };
            var node = new HealthFindingDto
            {
                Category = "Nœud", Title = "pve1", Items = [new HealthItemDto { Label = "pve1", Link = "/datacenters/paris/nodes/pve1" }]
            };

            Assert.Multiple(() =>
            {
                Assert.That(AiSolutionRules.GuestOf(two), Is.Null);
                Assert.That(AiSolutionRules.GuestOf(node), Is.Null);
                Assert.That(AiExplainRules.ForFinding(node).Actions, Is.Empty);
            });
        }

        void ForTask_WhenTheTaskTargetsAVm_ShouldOfferGuestActionsAndStartWithTheCause()
        {
            var task = Task("qmstart", "104");

            var request = AiSolutionRules.ForTask(task, ["start VM 104", "TASK ERROR: can't lock file '/var/lock/qemu-server/lock-104.conf' - got timeout"]);

            Assert.Multiple(() =>
            {
                Assert.That(request.Actions, Is.EquivalentTo(AiSolutionRules.GuestActions));
                Assert.That(request.Check, Is.EqualTo("qmstart"));
                Assert.That(request.Kind, Is.EqualTo("Tâche"));
                Assert.That(request.Names, Does.Contain("compta2"));
                Assert.That(request.Text, Does.Contain("got timeout"));
            });
        }

        void GuestOf_WhenTheFindingNamesOneVm_ShouldGiveItsDatacenterAndNumber()
        {
            var finding = new HealthFindingDto
            {
                Category = "VM", Title = "compta2 verrouillée", Items = [new HealthItemDto { Label = "compta2", Link = "/datacenters/paris/vms/104" }]
            };

            Assert.Multiple(() =>
            {
                Assert.That(AiSolutionRules.GuestOf(finding), Is.EqualTo(("paris", 104, "compta2")));
                Assert.That(AiExplainRules.ForFinding(finding).Actions, Is.EqualTo(AiSolutionRules.GuestActions), "une seule VM : gestes offerts");
            });
        }

        void ForLog_WhenTheLogIsLong_ShouldKeepItsLastLines()
        {
            var lines = Enumerable.Range(1, 100).Select(i => $"ligne {i}").ToList();

            var request = AiSolutionRules.ForLog(lines, "docker-logs", "Conteneur Docker", ["web"])!;

            Assert.Multiple(() =>
            {
                Assert.That(request.Text, Does.EndWith("ligne 100"));
                Assert.That(request.Text, Does.Not.Contain("ligne 60\n"));
                Assert.That(request.Text.Split('\n'), Has.Length.EqualTo(AiSolutionRules.MaxLogLines));
            });
        }

        void Capability_WhenAGestureIsProposed_ShouldBeTheFunctionTheApiRequires(AiSolutionAction action, string expected) =>
            Assert.That(AiSolutionRules.Capability(action), Is.EqualTo(expected));

        void ForTask_WhenTheTaskIsNotAboutAVm_ShouldOfferNoAction(string type, string target) =>
            Assert.That(AiSolutionRules.ForTask(Task(type, target), ["TASK ERROR: x"]).Actions, Is.Empty);

        void ForLog_WhenTheLogIsEmpty_ShouldGiveNoRequest() =>
            Assert.That(AiSolutionRules.ForLog(["", "  "], "docker-logs", "Conteneur Docker", ["web"]), Is.Null);
    }

    private static TaskDto Task(string type, string target) => new()
    {
        Upid = "UPID:pve1:1:2:3:x:y:root@pam:", DatacenterId = "paris", DatacenterName = "Paris", Node = "pve1", Type = type, TargetId = target,
        TargetName = "compta2", State = TaskState.Error, ExitStatus = "can't lock file"
    };
}
