using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Verbs of the Health actions: arguments checked on the C# side as in the script, reading of the outputs.</summary>
[TestFixture]
public sealed class NodeSshHealthGesturesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("OtherArguments_WhenBuilt_ShouldStayWithinTheScriptRules", OtherArguments_WhenBuilt_ShouldStayWithinTheScriptRules),
            ("Verbs_WhenListed_ShouldNeedVersion49AndOnlyReadsGoUnarmed", Verbs_WhenListed_ShouldNeedVersion49AndOnlyReadsGoUnarmed),
            ("ZpoolArguments_WhenNamesAreSafe_ShouldBuildThemAndRefuseTheRest", ZpoolArguments_WhenNamesAreSafe_ShouldBuildThemAndRefuseTheRest),
            ("LvThinMetaArgument_WhenGrowthIsGiven_ShouldRoundUpToTheMegabyteWithinTheBound", LvThinMetaArgument_WhenGrowthIsGiven_ShouldRoundUpToTheMegabyteWithinTheBound),
            ("ReplicateSnapArgument_WhenTheSnapshotIsNotAReplicationOneOfThatVm_ShouldRefuse", ReplicateSnapArgument_WhenTheSnapshotIsNotAReplicationOneOfThatVm_ShouldRefuse),
            ("OutdatedNodes_WhenAScriptIsOlderButSelfUpdating_ShouldListOnlyThoseNodes", OutdatedNodes_WhenAScriptIsOlderButSelfUpdating_ShouldListOnlyThoseNodes));

        void OtherArguments_WhenBuilt_ShouldStayWithinTheScriptRules()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.SysCleanArgument(200), Is.EqualTo("200"));
                Assert.That(NodeSshRules.SysCleanArgument(49), Is.Null);
                Assert.That(NodeSshRules.SysCleanArgument(2001), Is.Null);
                Assert.That(NodeSshRules.SmartTestArgument("/dev/sda"), Is.EqualTo("/dev/sda"));
                Assert.That(NodeSshRules.SmartTestArgument("/dev/nvme0n1"), Is.EqualTo("/dev/nvme0n1"));
                Assert.That(NodeSshRules.SmartTestArgument("/dev/sda1"), Is.Null);
                Assert.That(NodeSshRules.SmartTestArgument("/etc/passwd"), Is.Null);
                Assert.That(NodeSshRules.PbsProbeArgument("10.0.0.9"), Is.EqualTo("10.0.0.9"));
                Assert.That(NodeSshRules.PbsProbeArgument("pbs.lan"), Is.EqualTo("pbs.lan"));
                Assert.That(NodeSshRules.PbsProbeArgument("-oProxy"), Is.Null);
                Assert.That(NodeSshRules.PbsProbeArgument("10.0.0.999"), Is.Null);
                Assert.That(NodeSshRules.QDeviceSetupArgument("10.0.0.5"), Is.EqualTo("10.0.0.5"));
                Assert.That(NodeSshRules.QDeviceSetupArgument("10.0.0.5;id"), Is.Null);
            });
        }

        void OutdatedNodes_WhenAScriptIsOlderButSelfUpdating_ShouldListOnlyThoseNodes()
        {
            var versions = new Dictionary<string, int?> { ["b"] = 40, ["a"] = 47, ["c"] = NodeSshRules.ScriptVersion, ["d"] = null, ["e"] = 1 };
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.OutdatedNodes(versions, ["c", "b", "a", "d", "e", "zz", "a"], NodeSshRules.CorosyncSince + 1), Is.EqualTo(new[] { "a", "b" }), "ni à jour, ni inconnu, ni à recoller");
                Assert.That(NodeSshRules.OutdatedNodes(versions, ["a", "b"], 10), Is.Empty);
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(NodeSshRules.SysUsageTopSince));
            });
        }

        void Verbs_WhenListed_ShouldNeedVersion49AndOnlyReadsGoUnarmed()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(49));
                foreach (var command in new[] { NodeSshCommand.CorosyncRestart, NodeSshCommand.ZpoolReplace, NodeSshCommand.SysClean, NodeSshCommand.SysUsage })
                    Assert.That(NodeSshRules.MinVersion(command), Is.EqualTo(NodeSshRules.HealthGesturesSince), command.ToString());
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.SysUsage), Is.False);
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.PbsProbe), Is.False);
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.ReplicateSnapDel), Is.True);
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.SysClean), Is.True);
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.QDeviceSetup), Is.True);
                Assert.That(NodeSshRules.OutputNumber("journal=1843200\napt=524288\nfree=2", "apt"), Is.EqualTo(524288));
                Assert.That(NodeSshRules.OutputNumber("journal=-1", "journal"), Is.Null);
            });
        }

        void ZpoolArguments_WhenNamesAreSafe_ShouldBuildThemAndRefuseTheRest()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ZpoolArgument("rpool"), Is.EqualTo("rpool"));
                Assert.That(NodeSshRules.ZpoolArgument("-f"), Is.Null);
                Assert.That(NodeSshRules.ZpoolArgument("r pool"), Is.Null);
                Assert.That(NodeSshRules.ZpoolArgument("rpool/data"), Is.Null);
                Assert.That(NodeSshRules.ZpoolOfflineArgument("rpool", "ata-WDC_1"), Is.EqualTo("rpool,ata-WDC_1"));
                Assert.That(NodeSshRules.ZpoolOfflineArgument("rpool", "../sda"), Is.Null);
                Assert.That(NodeSshRules.ZpoolReplaceArgument("rpool", "sdb", "/dev/disk/by-id/ata-NEW_1"), Is.EqualTo("rpool,sdb,/dev/disk/by-id/ata-NEW_1"));
                Assert.That(NodeSshRules.ZpoolReplaceArgument("rpool", "sdb", "/dev/sdc"), Is.Null, "le disque neuf par son nom stable seulement");
                Assert.That(NodeSshRules.ZpoolReplaceArgument("rpool", "sdb", "/dev/disk/by-id/../sda"), Is.Null);
            });
        }

        void LvThinMetaArgument_WhenGrowthIsGiven_ShouldRoundUpToTheMegabyteWithinTheBound()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.LvThinMetaArgument("pve", "data", 1), Is.EqualTo("pve/data,1"));
                Assert.That(NodeSshRules.LvThinMetaArgument("pve", "data", 1024L * 1024 * 1024), Is.EqualTo("pve/data,1024"));
                Assert.That(NodeSshRules.LvThinMetaArgument("pve", "data", 17L * 1024 * 1024 * 1024), Is.Null);
                Assert.That(NodeSshRules.LvThinMetaArgument("pve", "data", 0), Is.Null);
                Assert.That(NodeSshRules.LvThinMetaArgument("-x", "data", 1), Is.Null);
                Assert.That(NodeSshRules.LvThinMetaArgument("pve", "da/ta", 1), Is.Null);
            });
        }

        void ReplicateSnapArgument_WhenTheSnapshotIsNotAReplicationOneOfThatVm_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ReplicateSnapArgument("rpool/data/vm-100-disk-0", "__replicate_100-0_1700000000__", 100),
                    Is.EqualTo("rpool/data/vm-100-disk-0@__replicate_100-0_1700000000__"));
                Assert.That(NodeSshRules.ReplicateSnapArgument("rpool/data/vm-100-disk-0", "avant-maj", 100), Is.Null, "jamais un autre snapshot");
                Assert.That(NodeSshRules.ReplicateSnapArgument("rpool/data/vm-101-disk-0", "__replicate_100-0_1700000000__", 100), Is.Null);
                Assert.That(NodeSshRules.ReplicateSnapArgument("rpool/data/vm-100-disk-0", "__replicate_101-0_1700000000__", 100), Is.Null);
                Assert.That(NodeSshRules.ReplicateSnapArgument("rpool", "__replicate_100-0_1__", 100), Is.Null, "jamais un pool entier");
            });
        }
    }

    [TestCase("/dev/nvme0n10")]
    [TestCase("/dev/nvme10n1")]
    [TestCase("/dev/nvme10n10")]
    [TestCase("/dev/vdaa")]
    [TestCase("/dev/vda")]
    [TestCase("/dev/sdab")]
    public void Smart_WhenDeviceIsNvme0n10OrVdaa_ShouldRun(string device)
    {
        Assert.That(NodeSshRules.SmartTestArgument(device), Is.EqualTo(device), "contrôle C#");
        var line = NodeSshRules.NodeScript().Split('\n').First(l => l.Contains("/dev/sd[a-z]|", StringComparison.Ordinal));
        var patterns = line.Split(['|', ')'], StringSplitOptions.TrimEntries).Where(p => p.StartsWith("/dev/", StringComparison.Ordinal)).ToList();
        Assert.That(patterns.Any(p => ShellGlob(p, device)), Is.True, $"le script doit accepter {device} : {string.Join(' ', patterns)}");
    }

    // "case" pattern of the script (brackets and wildcards) converted into a regular expression.
    private static bool ShellGlob(string pattern, string text) =>
        System.Text.RegularExpressions.Regex.IsMatch(text, "^" + pattern.Replace("*", ".*", StringComparison.Ordinal) + "$");
}
