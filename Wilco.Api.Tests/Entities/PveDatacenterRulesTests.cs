using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>Pools, HA rules between resources and replications of the datacenter page: pure cores and validation.</summary>
[TestFixture]
public sealed class PveDatacenterRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 10, 8, 30, 0, TimeSpan.Zero);

    private static ResourcePoolDto Pool(string id, int[] vms, params string[] storages) =>
        new() { Id = id, Comment = "c", Vms = [.. vms.Select(v => new ResourcePoolMemberDto(v, $"vm{v}", "pve1"))], Storages = storages };

    private static HaPlacementDto Rule(string name, string affinity, bool disabled = false, params string[] resources) =>
        new() { Name = name, Kind = HaRuleKinds.Resource, Affinity = affinity, Disabled = disabled, Resources = resources };

    private static HaRuleRequest Affinity(string name, string affinity, params string[] resources) =>
        new() { Name = name, Kind = HaRuleKinds.Resource, Affinity = affinity, Resources = resources };

    // ------------------------------------------------------------------ Pools

    [Test]
    public void Changes_WhenMembersDiffer_ShouldListAddedAndRemoved()
    {
        var changes = PoolRules.Changes(Pool("delta", [101, 102, 109], "nas"),
            new PoolRequest { Id = "delta", Comment = "c", VmIds = [101, 102, 110], Storages = ["nas", "zfs"] });

        Assert.Multiple(() =>
        {
            Assert.That(changes.Added, Is.EqualTo(new[] { 110 }));
            Assert.That(changes.Removed, Is.EqualTo(new[] { 109 }));
            Assert.That(changes.StoragesAdded, Is.EqualTo(new[] { "zfs" }));
            Assert.That(changes.StoragesRemoved, Is.Empty);
            Assert.That(changes.CommentChanged, Is.False);
            Assert.That(changes.None, Is.False);
        });
    }

    [Test]
    public void Changes_WhenCreating_ShouldAddEverything()
    {
        var changes = PoolRules.Changes(null, new PoolRequest { Id = "alpha", Comment = "x", VmIds = [105, 106] });

        Assert.Multiple(() =>
        {
            Assert.That(changes.Added, Is.EqualTo(new[] { 105, 106 }));
            Assert.That(changes.CommentChanged, Is.True);
        });
    }

    [Test]
    public void Changes_WhenThePoolChangedSinceTheWindowOpened_ShouldOnlyApplyWhatThePersonChanged()
    {
        // Opened on 100, 102 and "nas"; meanwhile 101 and "zfs" came in and 102 left. The person adds 103 and takes 100 out.
        var changes = PoolRules.Changes(Pool("delta", [100, 101], "nas", "zfs"), new PoolRequest
        {
            Id = "delta", Comment = "c", VmIds = [102, 103], Storages = ["nas"], SeenVmIds = [100, 102], SeenStorages = ["nas"]
        });

        Assert.Multiple(() =>
        {
            Assert.That(changes.Added, Is.EqualTo(new[] { 103 }));
            Assert.That(changes.Removed, Is.EqualTo(new[] { 100 }));
            Assert.That(changes.StoragesAdded, Is.Empty);
            Assert.That(changes.StoragesRemoved, Is.Empty);
        });
    }

    [Test]
    public void Changes_WhenSame_ShouldBeNone() =>
        Assert.That(PoolRules.Changes(Pool("d", [1], "s"), new PoolRequest { Id = "d", Comment = "c", VmIds = [1], Storages = ["s"] }).None, Is.True);

    [Test]
    public void Moves_WhenChosenVmIsInAnotherPool_ShouldNameItsPool()
    {
        var poolOf = new Dictionary<int, string?> { [105] = "lima", [106] = null, [101] = "alpha" };

        var moves = PoolRules.Moves(poolOf, "alpha", [101, 105, 106]);

        Assert.That(moves, Is.EqualTo(new[] { (105, "lima") }));
    }

    [Test]
    public void IsEmpty_WhenAStorageRemains_ShouldBeFalse()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PoolRules.IsEmpty(Pool("a", [])), Is.True);
            Assert.That(PoolRules.IsEmpty(Pool("a", [], "nas")), Is.False);
            Assert.That(PoolRules.IsEmpty(Pool("a", [101])), Is.False);
        });
    }

    [TestCase("alpha", null, true)]
    [TestCase("", null, false)]
    [TestCase("a b", null, false)]
    [TestCase("alpha", "deux\nlignes", false)]
    public void Pool_WhenCreating_ShouldCheckIdAndComment(string id, string? comment, bool valid) =>
        Assert.That(ProxmoxValidator.Pool(new PoolRequest { Id = id, Comment = comment }, isCreate: true) is null, Is.EqualTo(valid));

    [Test]
    public void Pool_WhenVmTwice_ShouldRefuse() =>
        Assert.That(ProxmoxValidator.Pool(new PoolRequest { Id = "a", VmIds = [101, 101] }, isCreate: true), Is.EqualTo("Pool invalide."));

    // ------------------------------------------------------------------ HA rules between resources

    [Test]
    public void HaRule_WhenResourceAffinityWithOneVm_ShouldAskForTwo() =>
        Assert.That(ProxmoxValidator.HaRule(Affinity("ensemble-1", HaRuleKinds.Together, "vm:101"), usesRules: true),
            Is.EqualTo(Messages.Validation_HaAffinityResources));

    [Test]
    public void HaRule_WhenResourceAffinityWithoutNodes_ShouldAccept() =>
        Assert.That(ProxmoxValidator.HaRule(Affinity("ensemble-1", HaRuleKinds.Together, "vm:101", "vm:102"), usesRules: true), Is.Null);

    [Test]
    public void HaRule_WhenResourceAffinityOnPve8_ShouldRefuse() =>
        Assert.That(ProxmoxValidator.HaRule(Affinity("ensemble", HaRuleKinds.Apart, "vm:101", "vm:102"), usesRules: false), Is.EqualTo(Messages.Validation_HaAffinity));

    [Test]
    public void HaRule_WhenUnknownAffinity_ShouldRefuse() =>
        Assert.That(ProxmoxValidator.HaRule(Affinity("ensemble", "strict", "vm:101", "vm:102"), usesRules: true), Is.EqualTo(Messages.Validation_HaAffinity));

    [Test]
    public void Problem_WhenApartContradictsTogether_ShouldNameTheOtherRule()
    {
        var problem = HaResourceAffinityRules.Problem(Affinity("separes-4", HaRuleKinds.Apart, "vm:101", "vm:102"),
            [Rule("ensemble-delta", HaRuleKinds.Together, false, "vm:101", "vm:102")], onlineNodes: 3, sid => sid);

        Assert.That(problem, Does.Contain("ensemble-delta").And.Contain("vm:101"));
    }

    [Test]
    public void Problem_WhenOtherRuleDisabled_ShouldAccept() =>
        Assert.That(HaResourceAffinityRules.Problem(Affinity("s", HaRuleKinds.Apart, "vm:101", "vm:102"),
            [Rule("e", HaRuleKinds.Together, true, "vm:101", "vm:102")], 3, sid => sid), Is.Null);

    [Test]
    public void Problem_WhenEditingTheSameRule_ShouldIgnoreItself() =>
        Assert.That(HaResourceAffinityRules.Problem(Affinity("e", HaRuleKinds.Apart, "vm:101", "vm:102"),
            [Rule("e", HaRuleKinds.Together, false, "vm:101", "vm:102")], 3, sid => sid), Is.Null);

    [Test]
    public void Problem_WhenMoreVmsApartThanNodes_ShouldRefuse() =>
        Assert.That(HaResourceAffinityRules.Problem(Affinity("s", HaRuleKinds.Apart, "vm:105", "vm:106", "vm:107"), [], onlineNodes: 2, sid => sid),
            Does.Contain("3").And.Contain("2"));

    [Test]
    public void Problem_WhenOnlyOneSharedVm_ShouldAccept() =>
        Assert.That(HaResourceAffinityRules.Problem(Affinity("s", HaRuleKinds.Apart, "vm:101", "vm:103"),
            [Rule("e", HaRuleKinds.Together, false, "vm:101", "vm:102")], 3, sid => sid), Is.Null);

    [Test]
    public void TypeChange_WhenTogetherBecomesApart_ShouldRefuseNamingTheRule() =>
        Assert.That(HaResourceAffinityRules.TypeChange(Rule("ensemble", HaRuleKinds.Together, false, "vm:101", "vm:102"),
            Affinity("ensemble", HaRuleKinds.Apart, "vm:101", "vm:102")), Does.Contain("ensemble"));

    [Test]
    public void TypeChange_WhenAResourceRuleBecomesANodeRule_ShouldRefuse() =>
        Assert.That(HaResourceAffinityRules.TypeChange(Rule("ensemble", HaRuleKinds.Together, false, "vm:101", "vm:102"),
            new HaRuleRequest { Name = "ensemble", Kind = HaRuleKinds.Node, Resources = ["vm:101", "vm:102"] }), Does.StartWith("Le type de la règle « ensemble » ne change pas après sa créat"));

    [Test]
    public void TypeChange_WhenOnlyTheVmsOrTheCommentChange_ShouldAccept() =>
        Assert.That(HaResourceAffinityRules.TypeChange(Rule("ensemble", HaRuleKinds.Together, false, "vm:101", "vm:102"),
            Affinity("ensemble", HaRuleKinds.Together, "vm:101", "vm:103") with { Comment = "c" }), Is.Null);

    // ------------------------------------------------------------------ Replications

    [Test]
    public void Status_ShouldFollowDisabledThenErrorThenAge()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ReplicationJobRules.Status(true, null, 3, "boom", _Now, 24), Is.EqualTo(ReplicationStatus.Disabled));
            Assert.That(ReplicationJobRules.Status(false, _Now.AddMinutes(-5), 1, "boom", _Now, 24), Is.EqualTo(ReplicationStatus.Failed));
            Assert.That(ReplicationJobRules.Status(false, null, 0, null, _Now, 24), Is.EqualTo(ReplicationStatus.Pending));
            Assert.That(ReplicationJobRules.Status(false, _Now.AddHours(-25), 0, null, _Now, 24), Is.EqualTo(ReplicationStatus.Late));
            Assert.That(ReplicationJobRules.Status(false, _Now.AddMinutes(-6), 0, null, _Now, 24), Is.EqualTo(ReplicationStatus.Ok));
        });
    }

    [Test]
    public void Form_WhenRateAndCommentCleared_ShouldDeleteThem()
    {
        var previous = new ReplicationJobDto { Id = "101-0", Schedule = "*/15", Rate = 50, Comment = "x" };

        var form = ReplicationJobRules.Form(new ReplicationJobRequest { Schedule = "*/30" }, previous);

        Assert.That(form, Is.EqualTo(new[] { new KeyValuePair<string, string?>("schedule", "*/30"), new("delete", "rate,comment") }));
    }

    [Test]
    public void Form_WhenRateSet_ShouldWriteItInvariant()
    {
        var form = ReplicationJobRules.Form(new ReplicationJobRequest { Schedule = "*/15", Rate = 12.5, Comment = "copie" }, new ReplicationJobDto { Id = "1-0" });

        Assert.That(form, Is.EqualTo(new[]
        {
            new KeyValuePair<string, string?>("schedule", "*/15"), new("rate", "12.5"), new("comment", "copie")
        }));
    }

    [TestCase("101-0", 101)]
    [TestCase("7-12", 7)]
    [TestCase("abc", null)]
    public void VmId_ShouldReadTheJobPrefix(string id, int? vmId) => Assert.That(ReplicationJobRules.VmId(id), Is.EqualTo(vmId));

    [TestCase("*/15", null, null, true)]
    [TestCase("nope", null, null, false)]
    [TestCase("*/15", 0d, null, false)]
    [TestCase("*/15", 50d, "copie", true)]
    public void ReplicationJob_ShouldCheckScheduleRateComment(string schedule, double? rate, string? comment, bool valid) =>
        Assert.That(ProxmoxValidator.ReplicationJob(new ReplicationJobRequest { Schedule = schedule, Rate = rate, Comment = comment }) is null, Is.EqualTo(valid));
}
