using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Links of an operation (job page, banner, tasks menu): datacenter, safe node, targets.</summary>
[TestFixture]
public sealed class OperationPathsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("OfJob_WhenStepsAreNamedVms_ShouldGiveTheDatacenterAndEachVmOnce", OfJob_WhenStepsAreNamedVms_ShouldGiveTheDatacenterAndEachVmOnce),
            ("OfJob_WhenMaintenanceStepsStartWithAVerb_ShouldNameTheVmsNotTheSteps", OfJob_WhenMaintenanceStepsStartWithAVerb_ShouldNameTheVmsNotTheSteps),
            ("OfJob_WhenStepsAreInAnotherLanguage_ShouldStillNameTheVms", OfJob_WhenStepsAreInAnotherLanguage_ShouldStillNameTheVms),
            ("OfJob_WhenTheStepCarriesItsVm_ShouldUseIt", OfJob_WhenTheStepCarriesItsVm_ShouldUseIt),
            ("OfJob_WhenTheOriginIsAVmPage_ShouldNameItFromTheTrackedTask", OfJob_WhenTheOriginIsAVmPage_ShouldNameItFromTheTrackedTask),
            ("OfJob_WhenOneVmIsMigrated_ShouldGiveTheTargetNode", OfJob_WhenOneVmIsMigrated_ShouldGiveTheTargetNode),
            ("Visible_WhenTheLimitIsSet_ShouldCountTheOthers (2, 2, 3)", () => Visible_WhenTheLimitIsSet_ShouldCountTheOthers(2, 2, 3)),
            ("Visible_WhenTheLimitIsSet_ShouldCountTheOthers (5, 5, 0)", () => Visible_WhenTheLimitIsSet_ShouldCountTheOthers(5, 5, 0)),
            ("Visible_WhenTheLimitIsSet_ShouldCountTheOthers (0, 1, 4)", () => Visible_WhenTheLimitIsSet_ShouldCountTheOthers(0, 1, 4)),
            ("OfTasks_WhenSeveralVmsAreTouched_ShouldListThemWithoutTheNode", OfTasks_WhenSeveralVmsAreTouched_ShouldListThemWithoutTheNode),
            ("OfJob_WhenItRunsOnAPbsServer_ShouldLeadToTheServer", OfJob_WhenItRunsOnAPbsServer_ShouldLeadToTheServer),
            ("OfJob_WhenItIsANodeMaintenance_ShouldGiveTheNode", OfJob_WhenItIsANodeMaintenance_ShouldGiveTheNode),
            ("OfJob_WhenTheVmWasDeleted_ShouldNotLinkToIt", OfJob_WhenTheVmWasDeleted_ShouldNotLinkToIt));

        void OfJob_WhenStepsAreNamedVms_ShouldGiveTheDatacenterAndEachVmOnce()
        {
            var job = Job(ToolIds.BulkPower, "Démarrage : 3 VM", "/inventory?dc=dc-1",
                Step("web-01 (101)", "UPID:pve-01:1:2:3:qmstart:101:root@pam:"), Step("web-02 (102)", null), Step("db (103)", null));

            var path = OperationPaths.OfJob(job);

            Assert.Multiple(() =>
            {
                Assert.That(path.Node, Is.Null);
                Assert.That(path.Targets.Select(t => t.Label), Is.EqualTo(new[] { "web-01", "web-02", "db" }));
                Assert.That(path.Targets[0].Href, Is.EqualTo("/datacenters/dc-1/vms/101"));
                Assert.That(path.Targets[0].Icon, Is.EqualTo("bi-pc-display"));
            });
        }

        void OfJob_WhenMaintenanceStepsStartWithAVerb_ShouldNameTheVmsNotTheSteps()
        {
            var job = Job(ToolIds.Maintenance, "Maintenance de pve-demo3", "/datacenters/dc-1/nodes/pve-demo3",
                Step("Ramener db-demo1 (213)", null), Step("Laisser v14-m14a-bkp (141055) où elle est", null),
                Step("Ramener vm-test-3 (141050) quand même ?", null), Step("Éteindre web-demo2 (212) pendant la maintenance", null),
                Step("web-demo1 (211) pve-demo3 → pve-demo2", null));

            var path = OperationPaths.OfJob(job);

            Assert.That(path.Targets.Select(t => t.Label), Is.EqualTo(new[] { "db-demo1", "v14-m14a-bkp", "vm-test-3", "web-demo2", "web-demo1" }));
        }

        void OfJob_WhenStepsAreInAnotherLanguage_ShouldStillNameTheVms()
        {
            // Labels of a job written in English (or from before per-language labels) read in the other language: no verb is read.
            var job = Job(ToolIds.Maintenance, "Maintenance of pve-demo3", "/datacenters/dc-1/nodes/pve-demo3",
                Step("Bring db-demo1 (213) back", null), Step("Leave v14-m14a-bkp (141055) where it is", null),
                Step("Bring vm-test-3 (141050) back anyway?", null), Step("Delete snapshot avant-maj of web-demo2 (212)", null),
                Step("Remove the CD from ad-demo1 (214)", null), Step("Contrôle du vidage de pve-demo3", null));

            var path = OperationPaths.OfJob(job);

            Assert.That(path.Targets.Select(t => t.Label), Is.EqualTo(new[] { "db-demo1", "v14-m14a-bkp", "vm-test-3", "web-demo2", "ad-demo1" }));
        }

        void OfJob_WhenTheStepCarriesItsVm_ShouldUseIt()
        {
            var job = Job(ToolIds.Maintenance, "Maintenance de pve-demo3", "/datacenters/dc-1/nodes/pve-demo3",
                Step("Ramener db-demo1 (213)", null) with { Guest = new GuestTarget { DatacenterId = "dc-1", VmId = 213 } },
                Step("Vérifier le CPU", null) with { Guest = new GuestTarget { DatacenterId = "dc-1", VmId = 215 } });

            var path = OperationPaths.OfJob(job);

            Assert.That(path.Targets.Select(t => t.Label), Is.EqualTo(new[] { "db-demo1", "215" }));
        }

        void OfJob_WhenTheOriginIsAVmPage_ShouldNameItFromTheTrackedTask()
        {
            var job = Job(ToolIds.DiskMove, "Déplacement de 2 disques de web", "/datacenters/dc-1/vms/110",
                Step("scsi0 → ceph", "UPID:pve-02:1:2:3:qmmove:110:root@pam:"));
            var tracked = Task("qmmove", "110", "pve-02") with { TargetName = "web" };

            var path = OperationPaths.OfJob(job, [tracked]);

            Assert.Multiple(() =>
            {
                Assert.That(path.Node?.Label, Is.EqualTo("pve-02"));
                Assert.That(path.Targets.Single().Label, Is.EqualTo("web"));
            });
        }

        void OfJob_WhenOneVmIsMigrated_ShouldGiveTheTargetNode()
        {
            var job = Job(ToolIds.Migration, "Migration de 1 VM vers pve-node-12", "/inventory?dc=dc-1",
                Step("test1 (102001) pve-node-11 → pve-node-12", "UPID:pve-node-11:1:2:3:qmigrate:102001:root@pam:"));

            var path = OperationPaths.OfJob(job);

            Assert.Multiple(() =>
            {
                Assert.That(path.Node?.Label, Is.EqualTo("pve-node-12"));
                Assert.That(path.Targets.Single().Label, Is.EqualTo("test1"));
                Assert.That(OperationPaths.OfJob(job with { Title = "Migration of 1 VM to pve-node-12" }).Node?.Label, Is.EqualTo("pve-node-12"), "titre en anglais");
            });
        }

        void Visible_WhenTheLimitIsSet_ShouldCountTheOthers(int limit, int visible, int more)
        {
            var job = Job(ToolIds.BulkHa, "HA : 5 VM", null,
                Step("a (1)", null), Step("b (2)", null), Step("c (3)", null), Step("d (4)", null), Step("e (5)", null));

            var path = OperationPaths.OfJob(job);

            Assert.Multiple(() =>
            {
                Assert.That(path.Visible(limit), Has.Count.EqualTo(visible));
                Assert.That(path.More(limit), Is.EqualTo(more));
            });
        }

        void OfTasks_WhenSeveralVmsAreTouched_ShouldListThemWithoutTheNode()
        {
            var path = OperationPaths.OfTasks([Task("qmstart", "101", "pve-01"), Task("qmstart", "102", "pve-01"), Task("qmstart", "101", "pve-01")]);

            Assert.Multiple(() =>
            {
                Assert.That(path.Node, Is.Null);
                Assert.That(path.Targets.Select(t => t.Label), Is.EqualTo(new[] { "101", "102" }));
            });
        }

        void OfJob_WhenItRunsOnAPbsServer_ShouldLeadToTheServer()
        {
            var path = OperationPaths.OfJob(Job(ToolIds.PbsGroups, "Protéger 2 groupes", null) with { DatacenterId = "pbs-1" });

            Assert.Multiple(() =>
            {
                Assert.That(path.Endpoint.Href, Is.EqualTo("/pbs/pbs-1"));
                Assert.That(path.Endpoint.Icon, Is.EqualTo("bi-archive"));
            });
        }

        void OfJob_WhenItIsANodeMaintenance_ShouldGiveTheNode()
        {
            var job = Job(ToolIds.Maintenance, "Maintenance de pve-03", MaintenancePlanner.WizardPath("dc-1", "pve-03"));

            Assert.That(OperationPaths.OfJob(job).Node?.Label, Is.EqualTo("pve-03"));
        }

        void OfJob_WhenTheVmWasDeleted_ShouldNotLinkToIt()
        {
            var job = Job(ToolIds.GuestDelete, "Supprimer web", "/inventory?dc=dc-1", Step("web (110)", "UPID:pve-01:1:2:3:qmdestroy:110:root@pam:"));

            Assert.That(OperationPaths.OfJob(job).Targets, Is.Empty);
        }
    }

    private static TaskDto Task(string type, string id, string node) => new()
    {
        Upid = $"UPID:{node}:1:2:3:{type}:{id}:root@pam:", DatacenterId = "dc-1", DatacenterName = "Cobalt", Node = node, Type = type, TargetId = id
    };

    private static JobStepDto Step(string label, string? upid) => new() { Label = label, Upid = upid };

    private static JobDto Job(string tool, string title, string? origin, params JobStepDto[] steps) => new()
    {
        Id = "job-1", Tool = tool, Title = title, DatacenterId = "dc-1", DatacenterName = "Cobalt", RequestedBy = "am@example.com",
        Origin = origin, Steps = [.. steps.Select((s, i) => s with { Index = i })]
    };
}
