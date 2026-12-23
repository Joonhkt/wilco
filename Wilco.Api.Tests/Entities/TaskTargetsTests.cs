using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Target of a task (VM, container, service, storage, disk, Ceph, PBS datastore) and links to its node and datacenter.</summary>
[TestFixture]
public sealed class TaskTargetsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("""Of_WhenTheTargetIsAVmId_ShouldLeadToTheGuestPage ("qmigrate", TaskTargetKind.Vm, "bi-pc-display")""", () => Of_WhenTheTargetIsAVmId_ShouldLeadToTheGuestPage("qmigrate", TaskTargetKind.Vm, "bi-pc-display")),
            ("""Of_WhenTheTargetIsAVmId_ShouldLeadToTheGuestPage ("qmstart", TaskTargetKind.Vm, "bi-pc-display")""", () => Of_WhenTheTargetIsAVmId_ShouldLeadToTheGuestPage("qmstart", TaskTargetKind.Vm, "bi-pc-display")),
            ("""Of_WhenTheTargetIsAVmId_ShouldLeadToTheGuestPage ("vzstart", TaskTargetKind.Container, "bi-box")""", () => Of_WhenTheTargetIsAVmId_ShouldLeadToTheGuestPage("vzstart", TaskTargetKind.Container, "bi-box")),
            ("""Of_WhenTheTargetIsAVmId_ShouldLeadToTheGuestPage ("move_volume", TaskTargetKind.Container, "bi-box")""", () => Of_WhenTheTargetIsAVmId_ShouldLeadToTheGuestPage("move_volume", TaskTargetKind.Container, "bi-box")),
            ("""Of_WhenTheTargetIsAVmId_ShouldLeadToTheGuestPage ("vzdump", TaskTargetKind.Guest, "bi-pc-display")""", () => Of_WhenTheTargetIsAVmId_ShouldLeadToTheGuestPage("vzdump", TaskTargetKind.Guest, "bi-pc-display")),
            ("""Of_WhenTheTargetIsAVmId_ShouldLeadToTheGuestPage ("hamigrate", TaskTargetKind.Guest, "bi-pc-display")""", () => Of_WhenTheTargetIsAVmId_ShouldLeadToTheGuestPage("hamigrate", TaskTargetKind.Guest, "bi-pc-display")),
            ("NodeAndEndpoint_ShouldLeadToTheNodeAndDatacenterPages", NodeAndEndpoint_ShouldLeadToTheNodeAndDatacenterPages),
            ("""Of_WhenTheTargetBelongsToTheNodeOrCluster_ShouldLeadToItsTab ("srvrestart", "pveproxy", TaskTargetKind.Service, "/datacenters/dc-1/nodes/pve-01?tab=services")""", () => Of_WhenTheTargetBelongsToTheNodeOrCluster_ShouldLeadToItsTab("srvrestart", "pveproxy", TaskTargetKind.Service, "/datacenters/dc-1/nodes/pve-01?tab=services")),
            ("""Of_WhenTheTargetBelongsToTheNodeOrCluster_ShouldLeadToItsTab ("download", "local", TaskTargetKind.Storage, "/datacenters/dc-1/nodes/pve-01?tab=storage")""", () => Of_WhenTheTargetBelongsToTheNodeOrCluster_ShouldLeadToItsTab("download", "local", TaskTargetKind.Storage, "/datacenters/dc-1/nodes/pve-01?tab=storage")),
            ("""Of_WhenTheTargetBelongsToTheNodeOrCluster_ShouldLeadToItsTab ("imgdel", "local:iso/debian.iso", TaskTargetKind.Storage, "/datacenters/dc-1/nodes/pve-01?tab=storage")""", () => Of_WhenTheTargetBelongsToTheNodeOrCluster_ShouldLeadToItsTab("imgdel", "local:iso/debian.iso", TaskTargetKind.Storage, "/datacenters/dc-1/nodes/pve-01?tab=storage")),
            ("""Of_WhenTheTargetBelongsToTheNodeOrCluster_ShouldLeadToItsTab ("zfscreate", "tank", TaskTargetKind.Disk, "/datacenters/dc-1/nodes/pve-01?tab=disks")""", () => Of_WhenTheTargetBelongsToTheNodeOrCluster_ShouldLeadToItsTab("zfscreate", "tank", TaskTargetKind.Disk, "/datacenters/dc-1/nodes/pve-01?tab=disks")),
            ("""Of_WhenTheTargetBelongsToTheNodeOrCluster_ShouldLeadToItsTab ("cephdestroyosd", "3", TaskTargetKind.Ceph, "/datacenters/dc-1?tab=ceph")""", () => Of_WhenTheTargetBelongsToTheNodeOrCluster_ShouldLeadToItsTab("cephdestroyosd", "3", TaskTargetKind.Ceph, "/datacenters/dc-1?tab=ceph")),
            ("""Of_WhenAPbsTaskWorksOnADatastore_ShouldLeadToTheDatastore ("backup", "backups\\x3avm-100", "backups", "backups · vm-100")""", () => Of_WhenAPbsTaskWorksOnADatastore_ShouldLeadToTheDatastore("backup", "backups\\x3avm-100", "backups", "backups · vm-100")),
            ("""Of_WhenAPbsTaskWorksOnADatastore_ShouldLeadToTheDatastore ("backup", "backups:ns-labo-vm-204", "backups", "backups · ns-labo-vm-204")""", () => Of_WhenAPbsTaskWorksOnADatastore_ShouldLeadToTheDatastore("backup", "backups:ns-labo-vm-204", "backups", "backups · ns-labo-vm-204")),
            ("""Of_WhenAPbsTaskWorksOnADatastore_ShouldLeadToTheDatastore ("garbage_collection", "archive", "archive", "archive")""", () => Of_WhenAPbsTaskWorksOnADatastore_ShouldLeadToTheDatastore("garbage_collection", "archive", "archive", "archive")),
            ("""Of_WhenAPbsTaskWorksOnADatastore_ShouldLeadToTheDatastore ("verificationjob", "backups\\x3av-weekly", "backups", "backups")""", () => Of_WhenAPbsTaskWorksOnADatastore_ShouldLeadToTheDatastore("verificationjob", "backups\\x3av-weekly", "backups", "backups")),
            ("""Of_WhenAPbsTaskWorksOnADatastore_ShouldLeadToTheDatastore ("prunejob", "backups\\x3ap-root", "backups", "backups")""", () => Of_WhenAPbsTaskWorksOnADatastore_ShouldLeadToTheDatastore("prunejob", "backups\\x3ap-root", "backups", "backups")),
            ("""Of_WhenAPbsTaskWorksOnADatastore_ShouldLeadToTheDatastore ("syncjob", "offsite\\x3aarchive\\x3aarchive\\x3a\\x3as-offsite", "archive", "archive")""", () => Of_WhenAPbsTaskWorksOnADatastore_ShouldLeadToTheDatastore("syncjob", "offsite\\x3aarchive\\x3aarchive\\x3a\\x3as-offsite", "archive", "archive")),
            ("Of_WhenAPbsTaskHasAnotherTarget_ShouldLeadToTheServer", Of_WhenAPbsTaskHasAnotherTarget_ShouldLeadToTheServer),
            ("Of_WhenAnImageIsDeleted_ShouldNameItsStorageInTheTitle", Of_WhenAnImageIsDeleted_ShouldNameItsStorageInTheTitle),
            ("Of_WhenTheTaskHasNoTarget_ShouldGiveNothing (null)", () => Of_WhenTheTaskHasNoTarget_ShouldGiveNothing(null)),
            ("""Of_WhenTheTaskHasNoTarget_ShouldGiveNothing ("")""", () => Of_WhenTheTaskHasNoTarget_ShouldGiveNothing("")),
            ("""Of_WhenTheTaskHasNoTarget_ShouldGiveNothing ("  ")""", () => Of_WhenTheTaskHasNoTarget_ShouldGiveNothing("  ")),
            ("""Of_WhenTheTargetIsUnknown_ShouldGiveNothing ("qmstart", "abc")""", () => Of_WhenTheTargetIsUnknown_ShouldGiveNothing("qmstart", "abc")),
            ("""Of_WhenTheTargetIsUnknown_ShouldGiveNothing ("qmstart", "-5")""", () => Of_WhenTheTargetIsUnknown_ShouldGiveNothing("qmstart", "-5")),
            ("""Of_WhenTheTargetIsUnknown_ShouldGiveNothing ("qmstart", "0")""", () => Of_WhenTheTargetIsUnknown_ShouldGiveNothing("qmstart", "0")),
            ("""Of_WhenTheTargetIsUnknown_ShouldGiveNothing ("unknowntask", "something")""", () => Of_WhenTheTargetIsUnknown_ShouldGiveNothing("unknowntask", "something")),
            ("""DecodeWorkerId_ShouldUnescapeTheUpidSequences ("backups\\x3avm-100", "backups:vm-100")""", () => DecodeWorkerId_ShouldUnescapeTheUpidSequences("backups\\x3avm-100", "backups:vm-100")),
            ("""DecodeWorkerId_ShouldUnescapeTheUpidSequences ("a\\x2db", "a-b")""", () => DecodeWorkerId_ShouldUnescapeTheUpidSequences("a\\x2db", "a-b")),
            ("""DecodeWorkerId_ShouldUnescapeTheUpidSequences ("plain", "plain")""", () => DecodeWorkerId_ShouldUnescapeTheUpidSequences("plain", "plain")),
            ("""DecodeWorkerId_ShouldUnescapeTheUpidSequences ("bad\\xZZ", "bad\\xZZ")""", () => DecodeWorkerId_ShouldUnescapeTheUpidSequences("bad\\xZZ", "bad\\xZZ")),
            ("""DecodeWorkerId_ShouldUnescapeTheUpidSequences ("end\\x3", "end\\x3")""", () => DecodeWorkerId_ShouldUnescapeTheUpidSequences("end\\x3", "end\\x3")));

        void Of_WhenTheTargetIsAVmId_ShouldLeadToTheGuestPage(string type, TaskTargetKind kind, string icon)
        {
            var target = TaskTargets.Of(Pve(type, "110"));

            Assert.That(target, Is.Not.Null);
            Assert.Multiple(() =>
            {
                Assert.That(target!.Kind, Is.EqualTo(kind));
                Assert.That(target.Label, Is.EqualTo("110"));
                Assert.That(target.Href, Is.EqualTo("/datacenters/dc-1/vms/110"));
                Assert.That(target.Icon, Is.EqualTo(icon));
                Assert.That(target.Title, Does.Contain("110"));
            });
        }

        void NodeAndEndpoint_ShouldLeadToTheNodeAndDatacenterPages() =>
            Assert.Multiple(() =>
            {
                Assert.That(TaskTargets.NodeHref(Pve("qmstart", "100")), Is.EqualTo("/datacenters/dc-1/nodes/pve-01"));
                Assert.That(TaskTargets.EndpointHref(Pve("qmstart", "100")), Is.EqualTo("/datacenters/dc-1"));
                Assert.That(TaskTargets.NodeHref(Pbs("backup", "x")), Is.EqualTo("/pbs/pbs-1"), "un PBS n'a qu'un nœud : sa fiche");
                Assert.That(TaskTargets.EndpointHref(Pbs("backup", "x")), Is.EqualTo("/pbs/pbs-1"));
                Assert.That(TaskTargets.NodeHref(Pve("qmstart", "100") with { Node = "" }), Is.Null);
                Assert.That(TaskTargets.EndpointTitle(Pve("qmstart", "100")), Does.Contain("Paris DC1"));
            });

        void Of_WhenTheTargetBelongsToTheNodeOrCluster_ShouldLeadToItsTab(string type, string id, TaskTargetKind kind, string href)
        {
            var target = TaskTargets.Of(Pve(type, id));

            Assert.Multiple(() =>
            {
                Assert.That(target?.Kind, Is.EqualTo(kind));
                Assert.That(target?.Label, Is.EqualTo(id));
                Assert.That(target?.Href, Is.EqualTo(href));
            });
        }

        void Of_WhenAPbsTaskWorksOnADatastore_ShouldLeadToTheDatastore(string type, string id, string store, string label)
        {
            var target = TaskTargets.Of(Pbs(type, id));

            Assert.Multiple(() =>
            {
                Assert.That(target?.Kind, Is.EqualTo(TaskTargetKind.Datastore));
                Assert.That(target?.Label, Is.EqualTo(label));
                Assert.That(target?.Href, Is.EqualTo($"/pbs/pbs-1?store={store}"));
            });
        }

        void Of_WhenAPbsTaskHasAnotherTarget_ShouldLeadToTheServer()
        {
            var target = TaskTargets.Of(Pbs("termproxy", "root@pam"));

            Assert.Multiple(() =>
            {
                Assert.That(target?.Kind, Is.EqualTo(TaskTargetKind.Pbs));
                Assert.That(target?.Href, Is.EqualTo("/pbs/pbs-1"));
            });
        }

        void Of_WhenAnImageIsDeleted_ShouldNameItsStorageInTheTitle() =>
            Assert.That(TaskTargets.Of(Pve("imgdel", "local:iso/debian.iso"))?.Title, Does.Contain("local").And.Not.Contain("iso/debian"));

        void Of_WhenTheTaskHasNoTarget_ShouldGiveNothing(string? id) =>
            Assert.That(TaskTargets.Of(Pve("aptupdate", id)), Is.Null);

        void Of_WhenTheTargetIsUnknown_ShouldGiveNothing(string type, string id) =>
            Assert.That(TaskTargets.Of(Pve(type, id)), Is.Null);

        void DecodeWorkerId_ShouldUnescapeTheUpidSequences(string raw, string expected) =>
            Assert.That(TaskTargets.DecodeWorkerId(raw), Is.EqualTo(expected));
    }

    private static TaskDto Pve(string type, string? id) => new()
    {
        Upid = $"UPID:pve-01:1:2:3:{type}:{id}:root@pam:", DatacenterId = "dc-1", DatacenterName = "Paris DC1", Node = "pve-01", Type = type,
        TargetId = id
    };

    private static TaskDto Pbs(string type, string id) => new()
    {
        Upid = $"UPID:pbs:1:2:3:4:{type}:{id}:root@pam:", DatacenterId = "pbs-1", DatacenterName = "PBS Paris", Node = "pbs", Type = type, TargetId = id,
        EndpointKind = EndpointKind.Pbs
    };
}
