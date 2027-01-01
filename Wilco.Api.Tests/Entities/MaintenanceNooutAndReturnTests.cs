using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Maintenance: "Ignore this VM" no longer blocks, Wilco only lifts the noout it set,
///     "Bring back anyway" on return, refusal reason cleared once the VM has left.
/// </summary>
[TestFixture]
public sealed class MaintenanceNooutAndReturnTests
{
    private const long Gib = 1L << 30;

    [Test]
    public void Apply_WhenIgnore_ShouldKeepPlanRunnable()
    {
        List<int> moveAnyway = [7], shutdown = [7], runningStay = [];

        var halted = MaintenanceStuckRules.Apply(MaintenanceStuckRules.Ignore, 7, moveAnyway, shutdown, runningStay);

        Assert.Multiple(() =>
        {
            Assert.That(halted, Is.False, "le plan reste lançable");
            Assert.That(runningStay, Is.EqualTo(new[] { 7 }), "laissée allumée sur le nœud");
            Assert.That(moveAnyway, Is.Empty, "jamais déplacée");
            Assert.That(shutdown, Is.Empty, "jamais éteinte");
        });
    }

    [Test]
    public void Apply_WhenStop_ShouldHalt()
    {
        List<int> moveAnyway = [], shutdown = [], runningStay = [];

        var halted = MaintenanceStuckRules.Apply(MaintenanceStuckRules.Stop, 7, moveAnyway, shutdown, runningStay);

        Assert.Multiple(() =>
        {
            Assert.That(halted, Is.True);
            Assert.That(moveAnyway.Concat(shutdown).Concat(runningStay), Is.Empty);
        });
    }

    [Test]
    public void ControlActions_WhenNooutSetBeforeByOther_ShouldKeepIt()
    {
        var plan = MaintenancePlanner.Plan("n1", MaintenancePlanner.ReturnOnly, Facts(nooutAlready: true, ours: false));
        var control = plan.Single(p => p.Operation == MaintenanceOperations.Control).Actions;

        Assert.Multiple(() =>
        {
            Assert.That(control, Has.Member(Messages.Maintenance_Plan_NooutKept));
            Assert.That(control, Has.No.Member(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Plan_NooutLeftover, "n1")));
            Assert.That(control, Has.No.Member(Messages.Maintenance_Plan_NooutUnset));
        });
    }

    [Test]
    public void Plan_WhenNooutLeftByUnfinishedMaintenanceAndPrepareAsked_ShouldTakeItOverAndRemoveIt()
    {
        var plan = MaintenancePlanner.Plan("n1", MaintenanceOperations.Prepare | MaintenanceOperations.Control, Facts(nooutAlready: true, ours: true));
        var leftover = string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Plan_NooutLeftover, "n1");

        Assert.Multiple(() =>
        {
            Assert.That(plan.Single(p => p.Operation == MaintenanceOperations.Prepare).Actions, Has.Member(leftover).And.No.Member(Messages.Maintenance_Plan_NooutAlready));
            Assert.That(plan.Single(p => p.Operation == MaintenanceOperations.Control).Actions, Has.Member(leftover).And.No.Member(Messages.Maintenance_Plan_NooutKept));
        });
    }

    [Test]
    public void ControlActions_WhenNooutLeftByUnfinishedMaintenance_ShouldRemoveIt()
    {
        var plan = MaintenancePlanner.Plan("n1", MaintenancePlanner.ReturnOnly, Facts(nooutAlready: true, ours: true));
        var control = plan.Single(p => p.Operation == MaintenanceOperations.Control).Actions;

        Assert.Multiple(() =>
        {
            Assert.That(control[0], Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Plan_NooutLeftover, "n1")));
            Assert.That(control, Has.No.Member(Messages.Maintenance_Plan_NooutKept));
        });
    }

    [Test]
    public void ControlActions_WhenPrepareSetsNoout_ShouldRemoveIt()
    {
        var plan = MaintenancePlanner.Plan("n1", MaintenanceOperations.Prepare | MaintenanceOperations.Control, Facts(nooutAlready: false, ours: false));
        var control = plan.Single(p => p.Operation == MaintenanceOperations.Control).Actions;

        Assert.Multiple(() =>
        {
            Assert.That(control, Has.Member(Messages.Maintenance_Plan_NooutUnset));
            Assert.That(control, Has.No.Member(Messages.Maintenance_Plan_NooutKept));
        });
    }

    [Test]
    public void Control_WhenNooutNotOurs_ShouldNotUnset()
    {
        // Previous maintenance that found noout already set (by someone else): it did not set it, nothing to lift afterwards.
        var job = new JobDto
        {
            Id = "job", Tool = ToolIds.Maintenance, Title = "Maintenance de n1", DatacenterId = "dc", DatacenterName = "DC", RequestedBy = "moi", State = JobState.Ok,
            Steps = [new JobStepDto { Label = Messages.Maintenance_Step_NooutSet, State = JobState.Ok, Message = Messages.Maintenance_NooutAlready }]
        };

        Assert.That(MaintenanceCleanup.LeftNoout(job), Is.False);
    }

    [Test]
    public void PlanReturn_WhenForcedAndPhysicalRamFits_ShouldTargetNode()
    {
        // pve-demo1: 16 GiB, 12 used, 25% reserve: 0 free under the reserve, 4 GiB physical.
        PlacementNode[] node = [new("pve-demo1", true, 12 * Gib, 16 * Gib)];
        EvacuationCandidate[] guest = [Guest(1, 2 * Gib)];

        var refused = EvacuationPlanner.Plan("", node, guest, 25).Single();
        var forced = EvacuationPlanner.Plan("", node, guest, 25, forced: new HashSet<int> { 1 }).Single();

        Assert.Multiple(() =>
        {
            Assert.That(refused.Target, Is.Null, "sous la réserve : refusée");
            Assert.That(EvacuationPlanner.ForceTargets("", node, guest, 25), Is.EqualTo(new Dictionary<int, string> { [1] = "pve-demo1" }), "« Ramener quand même » offert");
            Assert.That(forced.Target, Is.EqualTo("pve-demo1"));
            Assert.That(EvacuationPlanner.ForcePercents(node[0], guest, 25), Is.EqualTo(new Dictionary<int, int> { [1] = 88 }), "RAM du nœud à l'arrivée");
        });
    }

    [Test]
    public void PlanReturn_WhenForcedButPhysicalRamShort_ShouldRefuse()
    {
        PlacementNode[] node = [new("pve-demo1", true, 15 * Gib, 16 * Gib)];
        EvacuationCandidate[] guest = [Guest(1, 4 * Gib)];

        Assert.Multiple(() =>
        {
            Assert.That(EvacuationPlanner.Plan("", node, guest, 25, forced: new HashSet<int> { 1 }).Single().Target, Is.Null, "jamais au-delà de la RAM physique");
            Assert.That(EvacuationPlanner.ForceTargets("", node, guest, 25), Is.Empty, "rien à offrir");
        });
    }

    [Test]
    public void PlanReturn_WhenRefused_ShouldNameTheNode()
    {
        PlacementNode[] node = [new("pve-demo1", true, 12 * Gib, 16 * Gib)];

        var reasons = EvacuationPlanner.Plan("", node, [Guest(1, 2 * Gib)], 25).Single().Reasons;

        Assert.Multiple(() =>
        {
            Assert.That(reasons, Has.Some.Contains("pve-demo1"));
            Assert.That(reasons, Has.None.StartsWith(Messages.Placement_NoRoomAnywhere[..Messages.Placement_NoRoomAnywhere.IndexOf('(', StringComparison.Ordinal)]
                .Replace("{0}", DisplayFormat.Amount(2 * Gib), StringComparison.Ordinal)));
        });
    }

    [Test]
    public void Evacuate_WhenGuestPlacedOnRecalculation_ShouldClearRefusalReason()
    {
        const string label = "nav-f-med-1 (104) pve-demo1 → pve-demo3";
        const string refusal = "1 Go ne tiennent sur aucun nœud (libre : 250 / 887 Mo)";

        Assert.Multiple(() =>
        {
            Assert.That(GuestMoveRules.Labeled(label, refusal), Is.EqualTo($"{label} ({refusal})"), "avant l'envoi : la raison de l'aperçu");
            Assert.That(GuestMoveRules.Labeled(label, null), Is.EqualTo(label), "partie : le titre sans la raison");
        });
    }

    [Test]
    public void Coming_WhenOneVmIsLeftWhereItIs_ShouldNotCountIt()
    {
        ToolItemDto[] items = [new() { VmId = 1, Name = "a" }, new() { VmId = 2, Name = "b" }, new() { VmId = 3, Name = "c" }];

        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceReturnRules.Coming(items, [2]).Select(i => i.VmId), Is.EqualTo(new[] { 1, 3 }), "9 VM dont 1 laissée : 8 partout");
            Assert.That(MaintenanceReturnRules.Coming(items, []), Has.Count.EqualTo(3));
        });
    }

    [Test]
    public void Clause_WhenReasonEndsWithAPeriod_ShouldDropItSoTheSentenceHasOnlyOne()
    {
        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceReturnRules.Clause("1 Go ne tiennent pas sur pve-demo3 (libre : 376 Mo)."), Is.EqualTo("1 Go ne tiennent pas sur pve-demo3 (libre : 376 Mo)"));
            Assert.That(MaintenanceReturnRules.Clause(" Pas de place "), Is.EqualTo("Pas de place"));
            Assert.That(MaintenanceReturnRules.Clause(null), Is.Empty);
        });
    }

    private static MaintenanceFacts Facts(bool nooutAlready, bool ours) =>
        new(true, nooutAlready, false, 0, 0, 3, MaintenanceUpdateMode.Manual, MaintenanceRebootMode.Never, false, false, 1, NooutSetByUnfinishedMaintenance: ours);

    private static EvacuationCandidate Guest(int id, long used) => new(id, true, used, used, null, new Dictionary<string, IReadOnlyList<string>>(), []);
}
