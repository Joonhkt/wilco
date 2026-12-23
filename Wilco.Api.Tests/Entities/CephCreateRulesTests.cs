using Entities.Models;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>"New pool" and "New CephFS" (Ceph page, no. 32·57 to 32·59): refusal while typing, MDS to create, parameters and command.</summary>
[TestFixture]
public sealed class CephCreateRulesTests
{
    private static CephCreatePlanDto Plan(int osdHosts = 3, IReadOnlyList<CephMdsDto>? mds = null, string[]? pools = null, string[]? storages = null,
        string[]? fileSystems = null, bool lab3WithoutCeph = false) => new()
    {
        Datacenter = new DatacenterRef("dc", "Lyon Prod", default),
        Node = "pve-demo1",
        Nodes =
        [
            new CephCreateNodeDto { Name = "pve-demo1", State = CephNodeState.Ready, HasOsds = osdHosts >= 1 },
            new CephCreateNodeDto { Name = "pve-demo2", State = CephNodeState.Ready, HasOsds = osdHosts >= 2 },
            new CephCreateNodeDto { Name = "pve-demo3", State = lab3WithoutCeph ? CephNodeState.NotInstalled : CephNodeState.Ready, HasOsds = osdHosts >= 3 }
        ],
        Pools = pools ?? [".mgr", "vm-pool"],
        Storages = storages ?? ["local", "vm-pool"],
        CrushRules = ["replicated_rule", "replicated_ssd"],
        Mds = mds ?? [],
        FileSystems = fileSystems ?? []
    };

    private static CephMdsDto Mds(string node, string state) => new() { Name = node, Host = node, State = state };

    [Test]
    public void PoolErrors_WhenDefaultsOnAHealthyCluster_ShouldAcceptThem()
    {
        var errors = CephCreateRules.PoolErrors(new CephPoolCreateRequest { Name = "archives" }, Plan());
        Assert.That(errors.First, Is.Null);
    }

    [Test]
    public void PoolErrors_WhenNameTakenAndMinimumAboveCopies_ShouldGiveBothRefusalsAtOnce()
    {
        var errors = CephCreateRules.PoolErrors(new CephPoolCreateRequest { Name = "vm-pool", Size = 2, MinSize = 3 }, Plan());
        Assert.Multiple(() =>
        {
            Assert.That(errors.Name, Does.Contain("vm-pool"));
            Assert.That(errors.MinSize, Does.Contain("3").And.Contain("2"));
            Assert.That(errors.Size, Is.Null);
        });
    }

    [Test]
    public void PoolErrors_WhenCopiesExceedOsdHosts_ShouldNameTheNodeWithoutOsd()
    {
        var errors = CephCreateRules.PoolErrors(new CephPoolCreateRequest { Name = "rapide", Size = 3 }, Plan(osdHosts: 2));
        Assert.That(errors.Size, Does.Contain("pve-demo3").And.Contain("2"));
    }

    [Test]
    public void PoolErrors_WhenStorageNameUsedButPoolIsNotRbd_ShouldNotRefuseForTheStorage()
    {
        var plan = Plan(storages: ["local", "media"]);
        Assert.Multiple(() =>
        {
            Assert.That(CephCreateRules.PoolErrors(new CephPoolCreateRequest { Name = "media" }, plan).Name, Does.Contain("media"));
            Assert.That(CephCreateRules.PoolErrors(new CephPoolCreateRequest { Name = "media", Application = "rgw" }, plan).Name, Is.Null);
        });
    }

    [Test]
    public void PoolErrors_WhenFieldsAreMalformed_ShouldRefuseEach()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CephCreateRules.PoolErrors(new CephPoolCreateRequest { Name = ".cache" }, null).Name, Is.Not.Null);
            Assert.That(CephCreateRules.PoolErrors(new CephPoolCreateRequest { Name = "a b" }, null).Name, Is.Not.Null);
            Assert.That(CephCreateRules.PoolErrors(new CephPoolCreateRequest { Name = "ok", PgNum = 100 }, null).PgNum, Is.Not.Null);
            Assert.That(CephCreateRules.PoolErrors(new CephPoolCreateRequest { Name = "ok", PgNum = 64 }, null).PgNum, Is.Null);
            Assert.That(CephCreateRules.PoolErrors(new CephPoolCreateRequest { Name = "ok", TargetGib = 0 }, null).TargetSize, Is.Not.Null);
            Assert.That(CephCreateRules.PoolErrors(new CephPoolCreateRequest { Name = "ok", Size = 8, MinSize = 2 }, null).Size, Is.Not.Null);
            Assert.That(CephCreateRules.PoolErrors(new CephPoolCreateRequest { Name = "ok", Application = "nfs" }, null).Other, Is.Not.Null);
            Assert.That(CephCreateRules.PoolErrors(new CephPoolCreateRequest { Name = "ok", CrushRule = "nope" }, Plan()).Other, Does.Contain("nope"));
        });
    }

    [Test]
    public void DefaultCopies_WhenFewerThanThreeOsdHosts_ShouldMatchTheHosts()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CephCreateRules.DefaultCopies(Plan()), Is.EqualTo((3, 2)));
            Assert.That(CephCreateRules.DefaultCopies(Plan(osdHosts: 2)), Is.EqualTo((2, 2)));
            Assert.That(CephCreateRules.DefaultCopies(Plan(osdHosts: 1)), Is.EqualTo((1, 1)));
        });
    }

    [Test]
    public void PoolCommand_WhenDefaults_ShouldMatchTheBoard()
    {
        var command = CephCreateRules.PoolCommand(new CephPoolCreateRequest { Name = "vm-pool" });
        Assert.That(command, Is.EqualTo("pveceph pool create vm-pool --size 3 --min_size 2 --application rbd --pg_autoscale_mode on --add_storages 1"));
    }

    [Test]
    public void PoolForm_WhenAdvancedSettingsAreGiven_ShouldSendThemAndNoStorageForRgw()
    {
        var form = CephCreateRules.PoolForm(new CephPoolCreateRequest
            { Name = "s3", Application = "rgw", PgNum = 64, CrushRule = "replicated_ssd", TargetGib = 500, Autoscale = "warn" }).ToDictionary();
        Assert.Multiple(() =>
        {
            Assert.That(form["pg_num"], Is.EqualTo("64"));
            Assert.That(form["crush_rule"], Is.EqualTo("replicated_ssd"));
            Assert.That(form["target_size"], Is.EqualTo("500G"));
            Assert.That(form["pg_autoscale_mode"], Is.EqualTo("warn"));
            Assert.That(form["add_storages"], Is.EqualTo("0"));
        });
    }

    [Test]
    public void MdsPlan_WhenNoServer_ShouldProposeTwoNodesWithCeph()
    {
        var plan = CephCreateRules.MdsPlan(Plan(lab3WithoutCeph: true));
        Assert.Multiple(() =>
        {
            Assert.That(plan.Required, Is.True);
            Assert.That(plan.Proposed, Is.EqualTo(new[] { "pve-demo1", "pve-demo2" }));
            Assert.That(plan.Candidates, Does.Not.Contain("pve-demo3"));
        });
    }

    [Test]
    public void MdsPlan_WhenOneStandbyIsFree_ShouldProposeOneBackupOnAnotherNode()
    {
        var plan = CephCreateRules.MdsPlan(Plan(mds: [Mds("pve-demo1", "up:standby")]));
        Assert.Multiple(() =>
        {
            Assert.That(plan.Required, Is.False);
            Assert.That(plan.Ready, Is.False);
            Assert.That(plan.Proposed, Is.EqualTo(new[] { "pve-demo2" }));
        });
    }

    [Test]
    public void MdsPlan_WhenTwoStandbysAreFree_ShouldCreateNothing()
    {
        var plan = CephCreateRules.MdsPlan(Plan(mds: [Mds("pve-demo1", "up:standby"), Mds("pve-demo2", "up:standby")]));
        Assert.Multiple(() =>
        {
            Assert.That(plan.Ready, Is.True);
            Assert.That(plan.Proposed, Is.Empty);
        });
    }

    [Test]
    public void MdsPlan_WhenTheOnlyServersServeAFirstCephFs_ShouldCountNoneFreeForASecond()
    {
        var plan = CephCreateRules.MdsPlan(Plan(mds: [Mds("pve-demo1", "up:active"), Mds("pve-demo2", "up:standby-replay")], fileSystems: ["cephfs"]));
        Assert.Multiple(() =>
        {
            Assert.That(plan.Required, Is.True);
            Assert.That(plan.Proposed, Is.EqualTo(new[] { "pve-demo3" }));
        });
    }

    [Test]
    public void FsErrors_WhenASecondCephFsIsAsked_ShouldAllowIt()
    {
        var plan = Plan(mds: [Mds("pve-demo1", "up:active"), Mds("pve-demo2", "up:standby")], fileSystems: ["cephfs"],
            pools: [".mgr", "cephfs_data", "cephfs_metadata"]);
        Assert.That(CephCreateRules.FsErrors(new CephFsCreateRequest { Name = "media" }, plan).First, Is.Null);
    }

    [Test]
    public void FsErrors_WhenNameStoragePoolsOrNodesClash_ShouldRefuse()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CephCreateRules.FsErrors(new CephFsCreateRequest { Name = "cephfs", MdsNodes = ["pve-demo1"] }, Plan(fileSystems: ["cephfs"])).Name,
                Does.Contain("cephfs"));
            Assert.That(CephCreateRules.FsErrors(new CephFsCreateRequest { Name = "cephfs", MdsNodes = ["pve-demo1"] }, Plan(storages: ["cephfs"])).Name,
                Does.Contain("cephfs"));
            Assert.That(CephCreateRules.FsErrors(new CephFsCreateRequest { Name = "media", MdsNodes = ["pve-demo1"] }, Plan(pools: ["media_data"])).Name,
                Does.Contain("media_data"));
            Assert.That(CephCreateRules.FsErrors(new CephFsCreateRequest { Name = "media", MdsNodes = ["pve-demo3"] }, Plan(lab3WithoutCeph: true)).Mds,
                Does.Contain("pve-demo3"));
            Assert.That(CephCreateRules.FsErrors(new CephFsCreateRequest { Name = "media" }, Plan()).Mds, Is.Not.Null);
            Assert.That(CephCreateRules.FsErrors(new CephFsCreateRequest { Name = "media", MdsNodes = ["pve-demo1"] },
                Plan(mds: [Mds("pve-demo1", "up:active")])).Mds, Does.Contain("pve-demo1"));
            Assert.That(CephCreateRules.FsErrors(new CephFsCreateRequest { Name = "media_", MdsNodes = ["pve-demo1"] }, null).Name, Is.Not.Null);
            Assert.That(CephCreateRules.FsErrors(new CephFsCreateRequest { Name = "media", PgNum = 4 }, null).PgNum, Is.Not.Null);
        });
    }

    [Test]
    public void FsCommand_WhenDefaults_ShouldMatchTheBoard()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CephCreateRules.FsCommand(new CephFsCreateRequest()), Is.EqualTo("pveceph fs create --name cephfs --add-storage 1 --pg_num 128"));
            Assert.That(CephCreateRules.FsForm(new CephFsCreateRequest { PgNum = 64, AddStorage = false }).ToDictionary(),
                Is.EqualTo(new Dictionary<string, string?> { ["pg_num"] = "64", ["add-storage"] = "0" }));
        });
    }

    [Test]
    public void MdsNotReady_WhenOneIsStillMissing_ShouldNameIt()
    {
        var listed = new[] { Mds("pve-demo1", "up:standby"), Mds("pve-demo2", "stopped") };
        Assert.Multiple(() =>
        {
            Assert.That(CephCreateRules.MdsNotReady(["pve-demo1", "pve-demo2", "pve-demo3"], listed), Is.EqualTo(new[] { "pve-demo2", "pve-demo3" }));
            Assert.That(CephCreateRules.MdsNotReady(["pve-demo1"], listed), Is.Empty);
        });
    }

    [Test]
    public void Validator_WhenNamesAreAtTheLimits_ShouldFollowProxmoxIdentifiers()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ProxmoxValidator.CephNewPoolName("a"), Is.Not.Null);
            Assert.That(ProxmoxValidator.CephNewPoolName("vm.pool-2"), Is.Null);
            Assert.That(ProxmoxValidator.CephNewPoolName("vm-"), Is.Not.Null);
            Assert.That(ProxmoxValidator.CephNewPoolName(new string('a', 65)), Is.Not.Null);
            Assert.That(ProxmoxValidator.CephFsName("my_fs2"), Is.Null);
            Assert.That(ProxmoxValidator.CephFsName("my-fs"), Is.Not.Null);
            Assert.That(ProxmoxValidator.CephFsName(new string('a', 41)), Is.Not.Null);
        });
    }

    [TestCase(1, 1, true)]
    [TestCase(1, 2, true)]
    [TestCase(2, 1, true)]
    [TestCase(2, 2, false)]
    [TestCase(3, 1, false)]
    [TestCase(3, 2, false)]
    public void SingleCopyWarning_WhenOneDiskLostCouldLoseData_ShouldWarnAndNeverRefuse(int size, int minSize, bool warns)
    {
        var warning = CephCreateRules.SingleCopyWarning(size, minSize);

        Assert.Multiple(() =>
        {
            Assert.That(warning is not null, Is.EqualTo(warns));
            Assert.That(warning ?? "Une seule copie : un disque perdu = données perdues.", Is.EqualTo("Une seule copie : un disque perdu = données perdues."));
            Assert.That(CephCreateRules.PoolErrors(new CephPoolCreateRequest { Name = "pool-a", Size = size, MinSize = Math.Min(minSize, size) }, null).First,
                Is.Null, "avertissement seulement : aucun refus");
        });
    }

    [Test]
    public void FreeName_WhenTheWantedNameIsTaken_ShouldAddTheFirstFreeNumber()
    {
        var plan = Plan(pools: [".mgr", "vm-pool", "vm-pool-2"]);
        Assert.Multiple(() =>
        {
            Assert.That(CephCreateRules.FreeName("vm-pool", "-", n => CephCreateRules.PoolErrors(new CephPoolCreateRequest { Name = n }, plan).Name is null),
                Is.EqualTo("vm-pool-3"));
            Assert.That(CephCreateRules.FreeName("cephfs", "", n => n != "cephfs"), Is.EqualTo("cephfs2"));
        });
    }
}
