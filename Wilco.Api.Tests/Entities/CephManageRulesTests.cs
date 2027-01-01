using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Ceph page: log read, "Edit the pool", refusal of "Destroy", OSD argument with DB/WAL.</summary>
[TestFixture]
public sealed class CephManageRulesTests
{
    private static readonly CephPoolDto _Pool = new() { Name = "vm-pool", Size = 3, MinSize = 2, Autoscale = "on", TargetRatio = 0.4, BytesUsed = 10 };

    [Test]
    public void ParseLog_ShouldDropDebugLinesKeepTheLastAndPutTheNewestFirst()
    {
        var log = JsonDocument.Parse("""
            [
              { "n": 1, "t": "2026-11-11T07:58:10.000000+0100 mon.pve-demo2 (mon.1) 10 : cluster [INF] mon.pve-demo2 dans le quorum" },
              { "n": 2, "t": "2026-11-11T08:02:44.000000+0100 osd.7 (osd.7) 4 : cluster [ERR] osd.7 injoignable" },
              { "n": 3, "t": "2026-11-11T08:10:00.000000+0100 mgr.x (mgr.1) 99 : cluster [DBG] pgmap v1" },
              { "n": 4, "t": "2026-11-11T09:12:01.000000+0100 mon.pve-demo1 (mon.0) 11 : cluster [WRN] 1 OSD lent" },
              { "n": 5, "t": "ligne libre" }
            ]
            """).RootElement;

        var lines = CephManageRules.ParseLog(log, 3);

        Assert.That(lines.Select(l => l.Level), Is.EqualTo(new[] { "INF", "WRN", "ERR" }));
        Assert.That(lines[0].Text, Is.EqualTo("ligne libre"));
        Assert.That((lines[1].Source, lines[1].Text, lines[1].At), Is.EqualTo(("mon.pve-demo1", "1 OSD lent", (DateTimeOffset?)new DateTimeOffset(2026, 11, 11, 9, 12, 1, TimeSpan.FromHours(1)))));
    }

    [TestCase("192.0.2.11 192.0.2.12", "archives", true, TestName = "UsesFromOutside_WhenAMonitorIsOurs_ShouldBeTrue")]
    [TestCase("[2001:db8::1]:6789", "archives", true, TestName = "UsesFromOutside_WhenAnIpv6MonitorIsOurs_ShouldBeTrue")]
    [TestCase("ceph-mon.example", "archives", true, TestName = "UsesFromOutside_WhenAMonitorIsAName_ShouldBeTrueInDoubt")]
    [TestCase("198.51.100.1;198.51.100.2:3300", "archives", false, TestName = "UsesFromOutside_WhenEveryMonitorIsElsewhere_ShouldBeFalse")]
    [TestCase("", "archives", false, TestName = "UsesFromOutside_WhenItIsTheCephOfItsOwnCluster_ShouldBeFalse")]
    [TestCase("192.0.2.11", "autre", false, TestName = "UsesFromOutside_WhenItIsAnotherPool_ShouldBeFalse")]
    public void UsesFromOutside_ShouldRecognizeOurCephByItsMonitors(string monitors, string pool, bool expected)
    {
        var rbd = new Dictionary<string, string> { ["type"] = "rbd", ["pool"] = pool, ["monhost"] = monitors };
        var data = new Dictionary<string, string> { ["type"] = "rbd", ["pool"] = "meta", ["data-pool"] = pool, ["monhost"] = monitors };
        var cephFs = new Dictionary<string, string> { ["type"] = "cephfs", ["fs-name"] = pool, ["monhost"] = monitors };
        string?[] ours = ["192.0.2.11:6789/0", "[v2:[2001:db8::1]:3300/0,v1:[2001:db8::1]:6789/0]", null];

        Assert.Multiple(() =>
        {
            Assert.That(CephManageRules.UsesFromOutside(rbd, "archives", false, ours), Is.EqualTo(expected));
            Assert.That(CephManageRules.UsesFromOutside(data, "archives", false, ours), Is.EqualTo(expected), "pool de données");
            Assert.That(CephManageRules.UsesFromOutside(cephFs, "archives", true, ours), Is.EqualTo(expected), "CephFS");
            Assert.That(CephManageRules.UsesFromOutside(cephFs, "archives", false, ours), Is.False, "un CephFS n'est pas un pool RBD");
        });
    }

    [Test]
    public void Form_ShouldSendOnlyWhatChanges()
    {
        var request = new CephPoolEditRequest { Size = 2, MinSize = 2, TargetRatio = 0.4, Autoscale = "warn" };

        var form = CephManageRules.Form(request, _Pool).ToDictionary(p => p.Key, p => p.Value);

        Assert.That(form, Is.EqualTo(new Dictionary<string, string?> { ["size"] = "2", ["min_size"] = "2", ["pg_autoscale_mode"] = "warn" }));
        Assert.That(CephManageRules.Describe(request, _Pool), Is.EqualTo("size 3 → 2, pg_autoscale_mode on → warn"));
        Assert.That(CephManageRules.LowersCopies(request, _Pool), Is.True);
        Assert.That(CephManageRules.Form(request with { Size = 3, Autoscale = "on", TargetRatio = 0 }, _Pool).Single().Value, Is.EqualTo("0"), "ratio retiré");
    }

    [Test]
    public void Form_WhenOnlySizeChanges_ShouldAlsoSendMinSize()
    {
        var pool = _Pool with { Size = 4, MinSize = 3 };
        var request = new CephPoolEditRequest { Size = 5, MinSize = 3, TargetRatio = pool.TargetRatio, Autoscale = "on" };

        var form = CephManageRules.Form(request, pool);

        Assert.That(form.Select(p => p.Key), Is.EqualTo(new[] { "size", "min_size" }), "size d'abord : Proxmox remet min_size au défaut quand size change");
        Assert.That(form.Single(p => p.Key == "min_size").Value, Is.EqualTo("3"));
        Assert.That(CephManageRules.Describe(request, pool), Is.EqualTo("size 4 → 5"));
    }

    [Test]
    public void EditError_WhenAValueIsOutOfBoundsOrNothingChanges_ShouldRefuse()
    {
        var same = new CephPoolEditRequest { Size = 3, MinSize = 2, TargetRatio = 0.4, Autoscale = "on" };

        Assert.That(CephManageRules.EditError(same, _Pool), Is.Not.Null);
        Assert.That(CephManageRules.EditError(same with { Size = 8 }, _Pool), Is.Not.Null);
        Assert.That(CephManageRules.EditError(same with { MinSize = 4 }, _Pool), Is.Not.Null);
        Assert.That(CephManageRules.EditError(same with { TargetRatio = 1.5 }, _Pool), Is.Not.Null);
        Assert.That(CephManageRules.EditError(same with { Autoscale = "auto" }, _Pool), Is.Not.Null);
        Assert.That(CephManageRules.EditError(same with { MinSize = 1 }, _Pool), Is.Null);
    }

    [Test]
    public void RuleTypeError_WhenTheRuleIsErasureAndThePoolReplicated_ShouldRefuse()
    {
        var erasure = new CephCrushRuleDto { Name = "ec_rule", Type = CephCrushTypes.Erasure };
        var replicated = new CephCrushRuleDto { Name = "rep" };

        Assert.Multiple(() =>
        {
            Assert.That(CephManageRules.RuleTypeError(null, erasure), Does.Contain("ec_rule"), "pool répliqué (type non dit)");
            Assert.That(CephManageRules.RuleTypeError("erasure", replicated), Does.Contain("rep"));
            Assert.That(CephManageRules.RuleTypeError("replicated", replicated), Is.Null);
            Assert.That(CephManageRules.RuleTypeError("erasure", erasure), Is.Null);
            Assert.That(CephManageRules.RuleTypeError("replicated", null), Is.Null, "règle inconnue de la carte : rien à dire ici");
        });
    }

    [Test]
    public void PoolRefusal_ShouldProtectSystemPoolsFsPoolsAndPoolsWithDisks()
    {
        Assert.That(CephManageRules.PoolRefusal(".mgr", _Pool with { Name = ".mgr", System = true }, [], []), Is.Not.Null);
        Assert.That(CephManageRules.PoolRefusal("cephfs_data", _Pool with { Name = "cephfs_data" }, ["cephfs_data"], []), Is.Not.Null);
        Assert.That(CephManageRules.PoolRefusal("vm-pool", _Pool, [], ["app-demo1"]), Does.Contain("app-demo1"));
        Assert.That(CephManageRules.PoolRefusal("vm-pool", _Pool, [], ["app-demo1"]), Does.Contain("1 VM a des disques dessus"), "jamais « 1 VM ont »");
        Assert.That(CephManageRules.PoolRefusal("vm-pool", _Pool, [], ["a", "b"]), Does.Contain("2 VM ont des disques dessus"));
        Assert.That(CephManageRules.PoolRefusal("x", null, [], []), Is.Not.Null);
        Assert.That(CephManageRules.PoolRefusal("vm-pool", _Pool, [], []), Is.Null);
    }

    [Test]
    public void Refusal_ShouldAskForTheNameAndForRemovingTheStorageOfAPool()
    {
        var plan = new CephDestroyPlanDto { Name = "test-pool", Storages = ["test-pool"] };
        var fs = new CephDestroyPlanDto { Name = "cephfs", FileSystem = true, Refusal = CephManageRules.FsRefusal("cephfs", ["cephfs"], 0) };

        Assert.That(CephManageRules.Refusal(plan, new CephDestroyRequest { Confirm = "test" }), Is.Not.Null);
        Assert.That(CephManageRules.Refusal(plan, new CephDestroyRequest { Confirm = "test-pool" }), Is.Not.Null);
        Assert.That(CephManageRules.Refusal(plan, new CephDestroyRequest { Confirm = "test-pool", RemoveStorages = true }), Is.Null);
        Assert.That(CephManageRules.Refusal(fs, new CephDestroyRequest { Confirm = "cephfs" }), Does.Contain("cephfs"));
        Assert.That(CephManageRules.FsRefusal("cephfs", [], 1), Is.Not.Null, "un autre CephFS partage les serveurs de métadonnées");
    }

    [Test]
    public void OsdCreateArgument_WhenDbAndWalAreSeparate_ShouldCarryThemAndNeverTheOsdDisk()
    {
        var argument = NodeSshRules.OsdCreateArgument("/dev/sdb", null, false, "/dev/nvme0n1");

        Assert.That(argument, Is.EqualTo("sdb:_:0:nvme0n1:_"));
        Assert.That(NodeSshRules.OsdShellCommand(NodeSshCommand.OsdCreate, argument), Is.EqualTo("pveceph osd create /dev/sdb --db_dev /dev/nvme0n1"));
        Assert.That(NodeSshRules.OsdCreateArgument("/dev/sdb", "ssd", true, "/dev/nvme0n1", "/dev/nvme1n1"), Is.EqualTo("sdb:ssd:1:nvme0n1:nvme1n1"));
        Assert.That(NodeSshRules.OsdCreateArgument("/dev/sdb", null, false, "/dev/sdb"), Is.Null);
        Assert.That(NodeSshRules.OsdCreateArgument("/dev/sdb", null, false, "/dev/sdb1"), Is.Null);
        Assert.That(NodeSshRules.OsdCreateArgument("/dev/sdb", null, false), Is.EqualTo("sdb"));
    }
}
