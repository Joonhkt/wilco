using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Maintenance of a node by a node member: VMs only go to their nodes, steps that apply to the whole
///     cluster require the whole datacenter, and the VMs they cannot see are counted, never named (preview, simulation, job, log).
/// </summary>
[TestFixture]
public sealed class NodeMaintenanceRulesTests
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _Roles = FunctionCatalog.DefaultRoleFunctions;
    private static readonly string[] _Nodes = ["pve1", "pve2", "pve3"];

    private static readonly Dictionary<string, ObjectGroupDto> _Groups = new[]
    {
        G("mine", M(ObjectMemberType.Node, AccessRules.NodeScopeId("dc1", "pve1")), M(ObjectMemberType.Node, AccessRules.NodeScopeId("dc1", "pve2")),
            M(ObjectMemberType.Vm, AccessRules.VmScopeId("dc1", 101))),
        G("alone", M(ObjectMemberType.Node, AccessRules.NodeScopeId("dc1", "pve1"))),
        G("dc", M(ObjectMemberType.Datacenter, "dc1"))
    }.ToDictionary(g => g.Id, StringComparer.Ordinal);

    /// <summary>On pve1: web01 (101), which they see, secret-db (102) and paie (103), which they do not see.</summary>
    private static readonly GuestSummary[] _Guests = [Guest(101, "web01"), Guest(102, "secret-db"), Guest(103, "paie"), Guest(201, "ailleurs", "pve3")];

    private static readonly string[] _HiddenNames = ["secret-db", "paie", "ailleurs"];

    private static ObjectGroupMemberDto M(ObjectMemberType type, string id) => new() { Type = type, Id = id };

    private static ObjectGroupDto G(string id, params ObjectGroupMemberDto[] members) => new() { Id = id, Name = id, Members = members };

    private static GuestSummary Guest(int vmId, string name, string node = "pve1") =>
        new() { DatacenterId = "dc1", DatacenterName = "dc1", VmId = vmId, Name = name, Node = node };

    private static IReadOnlyList<AccessGrant> Grants(string profile, string group) =>
        AccessRules.Grants([new AssignmentDto { PrincipalId = "p", Profile = profile, ScopeType = ScopeType.Group, ScopeId = group }], _Roles, _Groups);

    private static NodeMaintenanceLimit? Limit(string profile, string group)
    {
        var grants = Grants(profile, group);
        return NodeMaintenanceRules.Limit(AccessScope.Of(grants, Capabilities.NodesMaintenance), AccessScope.Of(grants, Capabilities.Infrastructure), "dc1",
            _Nodes, _Guests);
    }

    private static NodeMaintenanceLimit Member() => Limit(Profiles.AdminInfra, "mine")!;

    private static string Json(object value) => JsonSerializer.Serialize(value);

    [Test]
    public void Limit_WhenThePersonMaintainsTheWholeDatacenter_ShouldChangeNothing() =>
        Assert.That(Limit(Profiles.AdminInfra, "dc"), Is.Null);

    [Test]
    public void Limit_WhenThePersonReadsTheWholeDatacenterWithoutAnyNodeMaintenance_ShouldChangeNothing() =>
        Assert.That(Limit(Profiles.LectureInfra, "dc"), Is.Null, "aperçu en lecture d'un lecteur du datacenter : comme avant");

    [Test]
    public void Limit_WhenNodeMember_ShouldTargetHerNodesExcludeTheOthersAndHideTheVmsSheDoesNotSee()
    {
        var limit = Member();
        Assert.Multiple(() =>
        {
            Assert.That(limit.Targets, Is.EquivalentTo(new[] { "pve1", "pve2" }));
            Assert.That(limit.Excluded, Is.EqualTo(new[] { "pve3" }));
            Assert.That(limit.Mask.Hides(101), Is.False, "VM de son groupe");
            Assert.That(limit.Mask.Hides(102) && limit.Mask.Hides(103) && limit.Mask.Hides(201), Is.True);
        });
    }

    [Test]
    public void Limit_WhenNodeMemberHasOnlyARead_ShouldTargetTheNodesSheReads()
    {
        var limit = Limit(Profiles.LectureInfra, "alone")!;
        Assert.That(limit.Targets, Is.EquivalentTo(new[] { "pve1" }));
    }

    [Test]
    public void Restrict_WhenNodeMember_ShouldExcludeOtherNodesAndDropChoicesOnVmsSheDoesNotSee()
    {
        var request = new MaintenanceRequest
        {
            ExcludedNodes = ["pve2"], ShutdownVmIds = [101, 102], MoveAnywayVmIds = [103], EjectCdVmIds = [102], RunningStayVmIds = [102], StoppedStayVmIds = [103],
            LocalDiskMoves = new Dictionary<int, string> { [101] = "ceph", [102] = "ceph" }
        };

        var restricted = NodeMaintenanceRules.Restrict(request, Member(), "pve1");

        Assert.Multiple(() =>
        {
            Assert.That(restricted.ExcludedNodes, Is.EquivalentTo(new[] { "pve2", "pve3" }), "son choix gardé, l'autre nœud exclu d'office");
            Assert.That(restricted.ShutdownVmIds, Is.EqualTo(new[] { 101 }));
            Assert.That(restricted.MoveAnywayVmIds.Concat(restricted.EjectCdVmIds).Concat(restricted.RunningStayVmIds).Concat(restricted.StoppedStayVmIds), Is.Empty);
            Assert.That(restricted.LocalDiskMoves.Keys, Is.EqualTo(new[] { 101 }));
            Assert.That(NodeMaintenanceRules.Restrict(request, null, "pve1"), Is.SameAs(request), "datacenter entier : la demande telle quelle");
        });
    }

    [Test]
    public void Checks_WhenNoOtherNodeOfHersIsOnline_ShouldBlockAndSaySo()
    {
        var checks = NodeMaintenanceRules.Checks(Member(), "pve1", MaintenanceOperations.Evacuate, ceph: false, nooutLeftByUs: false, guestsOnNode: 3,
            onlineNodes: ["pve1", "pve3"], deletesHiddenSnapshots: false);

        Assert.That(checks.Single(), Has.Property(nameof(MaintenanceCheckDto.Status)).EqualTo(MaintenanceCheckStatus.Blocking)
            .And.Property(nameof(MaintenanceCheckDto.Code)).EqualTo(NodeMaintenanceRules.CheckCode));
    }

    [Test]
    public void Checks_WhenHerOtherNodeIsOnline_ShouldSayWhereTheVmsGoWithoutBlocking()
    {
        var checks = NodeMaintenanceRules.Checks(Member(), "pve1", MaintenanceOperations.Evacuate | MaintenanceOperations.Update | MaintenanceOperations.Return,
            ceph: false, nooutLeftByUs: false, guestsOnNode: 3, onlineNodes: _Nodes, deletesHiddenSnapshots: false);

        Assert.Multiple(() =>
        {
            Assert.That(checks.Single().Status, Is.EqualTo(MaintenanceCheckStatus.Info));
            Assert.That(checks.Single().Message, Does.Contain("pve2").And.Not.Contain("pve3"));
        });
    }

    [Test]
    public void Checks_WhenAStepIsClusterWide_ShouldBlockNamingTheStep()
    {
        var checks = NodeMaintenanceRules.Checks(Member(), "pve1", MaintenanceOperations.All, ceph: true, nooutLeftByUs: false, guestsOnNode: 3, onlineNodes: _Nodes,
            deletesHiddenSnapshots: true);

        Assert.Multiple(() =>
        {
            Assert.That(checks.Count(c => c.Status == MaintenanceCheckStatus.Blocking), Is.EqualTo(5), "Préparer, Maintenance HA, Redémarrer, Sortir de maintenance, snapshots");
            Assert.That(checks.Select(c => c.Label), Is.Unique, "une puce distincte par vérification");
            Assert.That(checks.Any(c => c.Message.Contains(MaintenancePlanner.Label(MaintenanceOperations.Prepare), StringComparison.Ordinal)), Is.True);
            Assert.That(NodeMaintenanceRules.Checks(null, "pve1", MaintenanceOperations.All, true, true, 3, _Nodes, true), Is.Empty, "datacenter entier : rien");
        });
    }

    [Test]
    public void WholeDatacenterSteps_WhenWithoutCephOrHa_ShouldKeepTheNodeSteps()
    {
        Assert.Multiple(() =>
        {
            Assert.That(NodeMaintenanceRules.WholeDatacenterSteps(MaintenanceOperations.Prepare | MaintenanceOperations.Evacuate | MaintenanceOperations.Update
                | MaintenanceOperations.Reboot | MaintenanceOperations.Control | MaintenanceOperations.Return | MaintenanceOperations.BackupHost, ceph: false, nooutLeftByUs: true), Is.Empty);
            Assert.That(NodeMaintenanceRules.WholeDatacenterSteps(MaintenanceOperations.Evacuate | MaintenanceOperations.Update | MaintenanceOperations.Return, ceph: true,
                nooutLeftByUs: false), Is.Empty, "évacuer, mettre à jour sur place, ramener : le nœud seul");
            Assert.That(NodeMaintenanceRules.WholeDatacenterSteps(MaintenanceOperations.Control, ceph: true, nooutLeftByUs: true).Single().Operation,
                Is.EqualTo(MaintenanceOperations.Control), "retirer un noout laissé : tout Ceph");
            Assert.That(NodeMaintenanceRules.WholeDatacenterSteps(MaintenanceOperations.HaMaintenance, ceph: false, nooutLeftByUs: false), Has.Count.EqualTo(1));
            // HA maintenance without a VM under HA, or nothing to lift: no write, the node alone is enough.
            Assert.That(NodeMaintenanceRules.WholeDatacenterSteps(MaintenanceOperations.HaMaintenance | MaintenanceOperations.HaExit, ceph: false, nooutLeftByUs: false,
                haManaged: false), Is.Empty, "maintenance HA inutile");
            Assert.That(NodeMaintenanceRules.WholeDatacenterSteps(MaintenanceOperations.HaExit, ceph: false, nooutLeftByUs: false, haManaged: true, haMaintenanceAlready: false),
                Is.Empty, "pas en maintenance HA : rien à lever");
        });
    }

    [Test]
    public void Text_WhenAHiddenVmIsNamed_ShouldSayAnotherVmAndDropItsNumber()
    {
        var mask = Member().Mask;
        Assert.Multiple(() =>
        {
            Assert.That(mask.Text("secret-db (102) pve1 → pve2"), Does.Not.Contain("secret-db").And.Not.Contain("102"));
            Assert.That(mask.Text("103 (paie) arrêtée"), Does.Not.Contain("paie").And.Not.Contain("103"));
            Assert.That(mask.Text("web01, paie et secret-db resteront"), Does.Contain("web01").And.Not.Contain("paie").And.Not.Contain("secret-db"));
            Assert.That(mask.Text("paie2 et compaie"), Is.EqualTo("paie2 et compaie"), "un nom n'est reconnu qu'entier");
            Assert.That(GuestMask.None.Text("paie"), Is.EqualTo("paie"));
        });
    }

    [Test]
    public void Preview_WhenNodeMember_ShouldCountHiddenVmsNameNoneAndShowOnlyHerNodes()
    {
        var preview = new MaintenancePreviewDto
        {
            Datacenter = new DatacenterRef("dc1", "dc1", DatacenterProtection.Test), Node = "pve1",
            Guests = [new MaintenanceGuestDto { VmId = 101, Name = "web01", Target = "pve2" }, new MaintenanceGuestDto { VmId = 102, Name = "secret-db", Target = "pve2" },
                new MaintenanceGuestDto { VmId = 103, Name = "paie", Reason = "paie : disque local", Migratable = false, Status = "running" }],
            PendingReturn = [new MaintenanceReturnDto { VmId = 201, Name = "ailleurs", Node = "pve2" }],
            StaleLocks = [new MaintenanceLockDto(102, "secret-db", "backup")], ShutdownSuggestion = [103, 101],
            Checks =
            [
                new MaintenanceCheckDto { Code = "stuck", Label = "VM", Message = "paie restera sur pve1", Guests = ["paie", "web01"], Details = ["paie : disque local", "web01 : CD"],
                    Mentions = ["secret-db"] }
            ],
            Blocked = "paie ne peut pas partir", Adjustments = ["secret-db éteinte"],
            Plan = [new MaintenancePlanStepDto { Label = "Évacuer", Actions = ["Retirer le CD de paie (103)"] }],
            Targets = [new MaintenanceTargetDto { Node = "pve2" }, new MaintenanceTargetDto { Node = "pve3", Excluded = true }],
            ArrivalChoices = [new ArrivalChoiceDto { Node = "pve2", VmIds = [101, 102] }, new ArrivalChoiceDto { Node = "pve3" }],
            BackupJobs = [new BackupJobDto { Id = "backup-paie" }]
        };

        var seen = MaintenanceProjection.Preview(preview, Member());

        var json = Json(seen);
        Assert.Multiple(() =>
        {
            foreach (var name in _HiddenNames)
                Assert.That(json, Does.Not.Contain(name));
            Assert.That(seen.Guests.Select(g => g.VmId), Is.EqualTo(new[] { 101 }));
            Assert.That((seen.HiddenGuests, seen.HiddenReturns, seen.HiddenStuck), Is.EqualTo((2, 1, 1)));
            Assert.That(seen.Checks[0].Guests, Is.EqualTo(new[] { "web01", GuestMask.Others(1) }), "les autres comptées");
            Assert.That(seen.ShutdownSuggestion, Is.EqualTo(new[] { 101 }));
            Assert.That(seen.Targets.Select(t => t.Node), Is.EqualTo(new[] { "pve2" }), "ses nœuds seulement");
            Assert.That(seen.ArrivalChoices.Single().VmIds, Is.EqualTo(new[] { 101 }));
            Assert.That(json, Does.Not.Contain("pve3"));
            Assert.That(MaintenanceProjection.Preview(preview, null), Is.SameAs(preview), "datacenter entier : la vue telle quelle");
        });
    }

    [Test]
    public void Simulation_WhenNodeMember_ShouldNameNoHiddenVm()
    {
        var simulation = new ClusterSimulationDto
        {
            Summary = "paie bloque", Lines = [new ClusterSimulationLineDto { Label = "pve1", Reason = "secret-db (102) sans place", Guests = ["secret-db", "web01"], Details = ["paie : PCI"] }]
        };

        var json = Json(MaintenanceProjection.Simulation(simulation, Member().Mask));

        Assert.Multiple(() =>
        {
            foreach (var name in _HiddenNames)
                Assert.That(json, Does.Not.Contain(name));
            Assert.That(json, Does.Contain("web01"));
            Assert.That(MaintenanceProjection.Simulation(simulation, GuestMask.None), Is.SameAs(simulation));
        });
    }

    [Test]
    public void Job_WhenNodeMember_ShouldNameNoHiddenVmAndDropTheTaskOfItsSteps()
    {
        var job = new JobDto
        {
            Id = "j1", Tool = ToolIds.Maintenance, Title = "Maintenance de pve1", DatacenterId = "dc1", DatacenterName = "dc1", RequestedBy = "zoe",
            Phases = [new JobPhaseDto { Label = "Évacuer", Message = "paie restera" }],
            Steps =
            [
                new JobStepDto { Index = 0, Label = "web01 (101) pve1 → pve2", Upid = "UPID:pve1:1" },
                new JobStepDto { Index = 1, Label = "secret-db (102) pve1 → pve2", Upid = "UPID:pve1:2", Link = new JobLinkDto("x", "y"), HasOutput = true },
                new JobStepDto
                {
                    Index = 2, Label = "Nouvel essai", Message = "paie : pas de place",
                    Manual = new JobManualActionDto { Instruction = "paie ne tient pas", Choices = [new JobManualChoiceDto("force", "Déplacer paie", "bi")] },
                    Watch = new JobWatchDto { Reason = "secret-db", Measure = "m", StaleLock = new JobWatchLockDto { DatacenterId = "dc1", VmId = 102, Name = "secret-db" } }
                }
            ]
        };

        var seen = MaintenanceProjection.Job(job, Member().Mask);

        var json = Json(seen);
        Assert.Multiple(() =>
        {
            foreach (var name in _HiddenNames)
                Assert.That(json, Does.Not.Contain(name));
            Assert.That(seen.Steps[0].Upid, Is.EqualTo("UPID:pve1:1"), "sa VM : la tâche reste");
            Assert.That((seen.Steps[1].Upid, seen.Steps[1].Link, seen.Steps[1].HasOutput), Is.EqualTo(((string?)null, (JobLinkDto?)null, false)));
            Assert.That(seen.Steps.Select(s => s.State), Is.EqualTo(job.Steps.Select(s => s.State)), "aucun état changé");
            Assert.That(MaintenanceProjection.Job(job, GuestMask.None), Is.SameAs(job));
        });
    }

    [Test]
    public void Journal_WhenNodeMember_ShouldNameNoHiddenVm()
    {
        var journal = new JobJournalDto
        {
            Lines = [new JobJournalLineDto { Text = "Migration de paie lancée", Upid = "UPID:pve1:3", StepLabel = "paie (103) pve1 → pve2" }, new JobJournalLineDto { Text = "web01 partie", Upid = "UPID:pve1:4" }]
        };

        var seen = MaintenanceProjection.Journal(journal, [], Member().Mask);
        var output = MaintenanceProjection.Output(new JobStepOutputDto { Lines = ["paie ok"] }, Member().Mask, hiddenStep: true);

        Assert.Multiple(() =>
        {
            Assert.That(Json(seen), Does.Not.Contain("paie"));
            Assert.That(seen.Lines.Select(l => l.Upid), Is.EqualTo(new[] { null, "UPID:pve1:4" }));
            Assert.That(output.Lines, Is.Empty);
        });
    }
}
