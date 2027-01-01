using Entities.Models;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Health, actions: ZFS replication, migration retry, silent PBS.</summary>
[TestFixture]
public sealed class HealthGestures2RulesTests
{
    [Test]
    public void Gestures2_WhenRead_ShouldFollowTheRules()
    {
        Scenarios.Run(
            ("job « vm-n » libre, planning permis, seul un disque ZFS se réplique", () =>
            {
                Assert.Multiple(() =>
                {
                    Assert.That(ReplicationPlanRules.NextJobId(104, ["104-0", "104-1", "105-0"]), Is.EqualTo("104-2"));
                    Assert.That(ReplicationPlanRules.NextJobId(104, ["105-0"]), Is.EqualTo("104-0"));
                    Assert.That(new[] { 5, 15, 30, 60, 7 }.Select(ReplicationPlanRules.Schedule), Is.EqualTo(new[] { "*/5", "*/15", "*/30", "hourly", null }));
                    var zfs = new GuestLocality { LocalStorages = ["local-zfs"] };
                    var lvm = new GuestLocality { LocalStorages = ["local-lvm"] };
                    string? Type(string s) => s == "local-zfs" ? "zfspool" : "lvmthin";
                    Assert.That(ReplicationPlanRules.Reason(zfs, Type, "n1", "n1", null), Is.Null);
                    Assert.That(ReplicationPlanRules.Reason(lvm, Type, "n1", "n1", null), Does.Contain("local-lvm"));
                    Assert.That(ReplicationPlanRules.Reason(zfs, Type, "n1", "n1", "n3"), Does.Contain("n3"));
                    Assert.That(ReplicationPlanRules.Reason(zfs, Type, "n2", "n1", null), Does.Contain("n2"));
                    Assert.That(ReplicationPlanRules.Reason(new GuestLocality(), Type, "n1", "n1", null), Is.Not.Null);
                });
            }),
            ("cible et mode lus dans le journal, la VM déplacée ou verrouillée bloque, la cause inchangée prévient", () =>
            {
                var read = MigrationRerunRules.ReadLog(["starting migration of VM 201 to node 'pve-lyon-2' (172.21.0.12)", "found local disk 'local-zfs:vm-201-disk-0' (attached)",
                    "ERROR: online migration with local disk needs --with-local-disks", "ERROR: migration aborted"]);
                Assert.Multiple(() =>
                {
                    Assert.That(read.Target, Is.EqualTo("pve-lyon-2"));
                    Assert.That((read.Online, read.LocalDisks, read.NeedsLocalDisks), Is.EqualTo((true, true, true)));
                    Assert.That(read.Error, Does.Contain("--with-local-disks"));
                    Assert.That(MigrationRerunRules.IsMigration("qmigrate") && MigrationRerunRules.IsMigration("vzmigrate") && !MigrationRerunRules.IsMigration("vzdump"));
                    var ok = MigrationRerunRules.Checks("vm", "n1", "n1", null, "n2", 64L << 30, 16L << 30, causeAddressed: true);
                    Assert.That(ok.Select(c => c.Kind), Is.EqualTo(new[] { "ok", "ok", "ok", "warn" }));
                    var bad = MigrationRerunRules.Checks("vm", "n2", "n1", "migrate", "n2", 6L << 30, 16L << 30, causeAddressed: false);
                    Assert.That(bad.Select(c => c.Kind), Is.EqualTo(new[] { "block", "block", "block", "ok" }));
                });
            }),
            ("cause classée, Allumer seulement carte lue et éteinte, verbe du script armé", () =>
            {
                Assert.Multiple(() =>
                {
                    Assert.That(new[] { "No such host is known", "connection refused", "TLS certificate fingerprint mismatch", "operation timed out", "401 Unauthorized", "boom", null }
                        .Select(PbsMuteRules.Classify), Is.EqualTo(new[] { "dns", "port", "fingerprint", "delay", "token", "unknown", "unknown" }));
                    Assert.That(PbsMuteRules.Gestures(true, HostPowerState.Off), Is.EqualTo((true, false)));
                    Assert.That(PbsMuteRules.Gestures(true, HostPowerState.On), Is.EqualTo((false, true)));
                    Assert.That(PbsMuteRules.Gestures(false, HostPowerState.Unknown), Is.EqualTo((false, true)));
                    Assert.That(NodeSshRules.Wire(NodeSshCommand.PbsServiceRestart, null), Is.EqualTo("pbs-service-restart"));
                    Assert.That(NodeSshRules.MinVersion(NodeSshCommand.PbsServiceRestart), Is.EqualTo(61));
                    Assert.That(NodeSshRules.Modifies(NodeSshCommand.PbsServiceRestart));
                    Assert.That(NodeSshRules.NodeScript(), Does.Contain("pbs-service-restart)"));
                    Assert.That(OperationCodes.ForAudit(AuditActions.PbsPowerOn, null)?.ToString(), Does.Contain("3111").Or.Contain("31").And.Contain("11"));
                });
            }));
    }

    [TestCase("connection refused to dns-pbs.example:8007", "port")]
    [TestCase("error connecting to tls-backup: connection timed out", "port")]
    [TestCase("pbs-port-9 : connection refused", "port")]
    [TestCase("tls-backup: operation timed out", "delay")]
    [TestCase("dns-pbs responded 401 Unauthorized", "token")]
    [TestCase("pbs-4010 : no route to host", "port")]
    [TestCase("pbs-4030 canceled", "delay")]
    [TestCase("dns error: failed to lookup address information", "dns")]
    [TestCase("backup-tls: operation timed out", "delay")]
    [TestCase("pbs-ssl: connection timed out", "port")]
    [TestCase("tls: handshake failure", "fingerprint")]
    [TestCase("TLS certificate fingerprint mismatch", "fingerprint")]
    public void NomDeServeurAvecDnsNEstPasUneCauseDns(string error, string expected) =>
        Assert.That(PbsMuteRules.Classify(error), Is.EqualTo(expected));

    [Test]
    public void NotDone_WhenAVmAskedForGetsNoReplication_ShouldNameItWithItsReason()
    {
        ReplicationVmDto[] vms = [new(101, "web", "n1", 1, true, null), new(102, "sql", "n1", 1, false, "disque hors ZFS")];

        Assert.Multiple(() =>
        {
            Assert.That(ReplicationPlanRules.NotDone([101], vms), Is.Null);
            Assert.That(ReplicationPlanRules.NotDone([101, 102, 103], vms), Does.Contain("sql (102)").And.Contain("disque hors ZFS").And.Contain("103").And.Not.Contain("web"));
        });
    }
}
