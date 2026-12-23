using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     ZFS ARC (pure core): alert, proposed maximum (Proxmox floor, installer target, threshold, ARC minimum), bounds and validation
///     of the chosen maximum, script argument, "Reduce the ZFS ARC" window (reason without action when there is nothing to do).
/// </summary>
[TestFixture]
public sealed class ZfsArcRulesTests
{
    private const long Gib = ZfsArcRules.Gib;
    private static readonly ZfsArcPolicy _Defaults = ZfsArcSettings.Policy(d => long.Parse(d.Default, CultureInfo.InvariantCulture));

    private static NodeZfsArc Arc(long ramGib, long sizeGib, long cMaxGib, long poolTib = 0, long cMinGib = 1, string root = "ext4") =>
        new(sizeGib * Gib, cMaxGib * Gib, cMinGib * Gib, 0, 0, ramGib * Gib, [], root, poolTib * ZfsArcRules.Tib);

    [Test]
    public void Policy_WhenDefaults_ShouldBe25PercentThen10PercentCappedAt16GibAbove2GibPlus1GibPerTib() =>
        Assert.That(_Defaults, Is.EqualTo(new ZfsArcPolicy(25, 10, 16, 2, 1)));

    [TestCase(64, 4, 6, TestName = "TargetGib_When64GibAnd4TibOfPools_ShouldBeTheProxmoxFloorOf6")]
    [TestCase(512, 0, 16, TestName = "TargetGib_WhenALotOfRam_ShouldBe10PercentCappedAt16")]
    [TestCase(128, 1, 12, TestName = "TargetGib_When128GibAnd1Tib_ShouldBe10PercentOfTheRam")]
    [TestCase(16, 20, 22, TestName = "TargetGib_WhenPoolsAreHugeForTheRam_ShouldNeverGoUnderTheFloorEvenAboveTheThreshold")]
    [TestCase(8, 0, 2, TestName = "TargetGib_WhenSmallNode_ShouldKeepTheBaseFloor")]
    public void TargetGib(long ramGib, long poolTib, long expected) =>
        Assert.That(ZfsArcRules.TargetGib(Arc(ramGib, 1, 1, poolTib), _Defaults), Is.EqualTo(expected));

    [Test]
    public void FloorGib_WhenAPartOfATibIsStarted_ShouldCountTheWholeTib() =>
        Assert.That(ZfsArcRules.FloorGib(Arc(64, 1, 1) with { PoolBytes = ZfsArcRules.Tib + 1 }, _Defaults), Is.EqualTo(4));

    [TestCase(64, 30, 32, 4, true, TestName = "Alert_WhenTheArcAndItsMaxAreAboveAQuarterOfTheRam_ShouldWarn")]
    [TestCase(64, 10, 32, 4, false, TestName = "Alert_WhenTheArcIsStillSmall_ShouldNotWarn")]
    [TestCase(64, 20, 12, 4, false, TestName = "Alert_WhenTheMaxIsAlreadyUnderTheThreshold_ShouldNotWarnWhileTheArcGoesDown")]
    [TestCase(16, 7, 8, 20, false, TestName = "Alert_WhenTheMaxIsAlreadyAtTheProxmoxFloor_ShouldNotWarn")]
    public void Alert(long ramGib, long sizeGib, long cMaxGib, long poolTib, bool expected) =>
        Assert.That(ZfsArcRules.Alert(Arc(ramGib, sizeGib, cMaxGib, poolTib), _Defaults), Is.EqualTo(expected));

    [Test]
    public void Alert_WhenAValueIsUnreadable_ShouldNotWarn() =>
        Assert.Multiple(() =>
        {
            Assert.That(ZfsArcRules.Alert(Arc(64, 30, 32) with { Size = null }, _Defaults), Is.False);
            Assert.That(ZfsArcRules.Alert(Arc(64, 30, 32) with { CMax = null }, _Defaults), Is.False);
            Assert.That(ZfsArcRules.Alert(Arc(64, 30, 32) with { MemTotal = null }, _Defaults), Is.False);
            Assert.That(ZfsArcRules.Alert(Arc(64, 30, 32) with { PoolsUnread = true }, _Defaults), Is.False, "plancher par To inconnu");
        });

    [Test]
    public void Parse_WhenAPoolSizeIsUnreadable_ShouldSayPoolsUnreadAndNeverCountItAsZero()
    {
        var arc = ZfsArcRules.Parse("zfs=1\narc-size=1\nzpool-size=1099511627776\nzpool-size=?\nboot-facts-end\n");
        Assert.That((arc!.PoolBytes, arc.PoolsUnread), Is.EqualTo((ZfsArcRules.Tib, true)));
        Assert.That(ZfsArcRules.Parse("zfs=1\nzpool-size=1099511627776\nboot-facts-end\n")!.PoolsUnread, Is.False);
    }

    [TestCase(16, 15, 15, 8, 10, 14, TestName = "Bounds_WhenSmallNodeWithBigPools_ShouldProposeTheFloorAndStopBelowTheCurrentMaximum")]
    [TestCase(1024, 400, 512, 0, 33, 511, TestName = "Bounds_WhenHugeNode_ShouldStartAboveTheDefaultMinimumOfOneThirtySecondOfTheRam")]
    public void Bounds(long ramGib, long sizeGib, long cMaxGib, long poolTib, long min, long max)
    {
        // Default ZFS c_min: 1/32 of the RAM (32 GB for 1 TB of RAM: the 16 GB target would be ignored, we propose just above).
        var arc = Arc(ramGib, sizeGib, cMaxGib, poolTib, cMinGib: Math.Max(1, ramGib / 32));
        Assert.Multiple(() =>
        {
            Assert.That(ZfsArcRules.Bounds(arc, _Defaults), Is.EqualTo((min, max)));
            Assert.That(ZfsArcRules.ProposedGib(arc, _Defaults), Is.EqualTo(min));
            Assert.That(ZfsArcRules.Alert(arc, _Defaults), Is.True);
            // The proposed value once set: no more alert, even above the threshold (small node, large pools), never an endless alert.
            Assert.That(ZfsArcRules.Alert(arc with { CMax = min * Gib }, _Defaults), Is.False);
            Assert.That(min * Gib, Is.LessThan(arc.MemTotal!.Value));
        });
    }

    [Test]
    public void Bounds_WhenTheArcMinimumIsHigh_ShouldStayAboveItAndUnderTheRam() =>
        Assert.Multiple(() =>
        {
            Assert.That(ZfsArcRules.Bounds(Arc(64, 30, 32, 4), _Defaults), Is.EqualTo((6L, 31L)), "plancher 6, sous le maximum en vigueur (32 Go) : le geste réduit, il ne relève jamais");
            Assert.That(ZfsArcRules.Bounds(Arc(64, 30, 32, 4, cMinGib: 8), _Defaults), Is.EqualTo((9L, 31L)), "au-dessus de c_min : ZFS ignorerait 8");
            Assert.That(ZfsArcRules.ProposedGib(Arc(64, 30, 32, 4, cMinGib: 8), _Defaults), Is.EqualTo(9));
            Assert.That(ZfsArcRules.ProposedGib(Arc(64, 30, 32, 4), _Defaults), Is.EqualTo(6));
        });

    [Test]
    public void ZfsArcMaxGib_WhenTypedValueIsOutsideTheBoundsOrNotAWholeNumber_ShouldRefuse() =>
        Assert.Multiple(() =>
        {
            Assert.That(ProxmoxValidator.ZfsArcMaxGib("8", 6, 63), Is.Null);
            Assert.That(ProxmoxValidator.ZfsArcMaxGib("6", 6, 63), Is.Null);
            Assert.That(ProxmoxValidator.ZfsArcMaxGib("63", 6, 63), Is.Null);
            foreach (var bad in new[] { null, "", "5", "64", "8.5", "8,5", "-8", " 8", "8 ", "1e3", "99999999999999999999" })
                Assert.That(ProxmoxValidator.ZfsArcMaxGib(bad, 6, 63), Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Validation_ZfsArcMax, 6, 63)), bad ?? "null");
            Assert.That(ProxmoxValidator.ZfsArcMaxGib("8", 9, 8), Is.Not.Null, "bornes vides");
        });

    [Test]
    public void Argument_WhenGib_ShouldGiveBytesInTheFormTheScriptAccepts() =>
        Assert.Multiple(() =>
        {
            Assert.That(ZfsArcRules.Argument(8), Is.EqualTo("8589934592"));
            Assert.That(ZfsArcRules.Argument(1), Is.EqualTo("1073741824"));
            Assert.That(ZfsArcRules.Argument(0), Is.Null);
            Assert.That(ZfsArcRules.Argument(90_001), Is.Null);
            Assert.That(ZfsArcRules.Argument(90_000)!.Length, Is.LessThanOrEqualTo(14), "9 à 14 chiffres pour le script");
        });

    [Test]
    public void Parse_WhenTheScriptDoesNotReadTheArcYet_ShouldGiveNoArc() =>
        Assert.Multiple(() =>
        {
            Assert.That(ZfsArcRules.Parse("running=6.8.12-4-pve\nboot-facts-end\n"), Is.Null, "script plus ancien : rien, jamais une alerte");
            Assert.That(NodeBootRules.Parse("pve1", "running=6.8.12-4-pve\nzfs=1\narc-size=5\nmem-total-kb=4\nboot-facts-end\n")!.Zfs!.MemTotal, Is.EqualTo(4096),
                "lu avec le démarrage, RAM en Ko");
        });

    [Test]
    public void Diagnosis_WhenThereIsSomethingToReduce_ShouldShowTheFiguresAndProposeTheTarget()
    {
        var diagnosis = ZfsArcFix.Diagnosis("pve1", Arc(64, 30, 32, 4, root: "zfs"), _Defaults);
        Assert.Multiple(() =>
        {
            Assert.That(diagnosis.Blocker, Is.Null);
            Assert.That(diagnosis.Gesture, Is.EqualTo(Messages.Sante_Fix_ZfsArc_Gesture));
            Assert.That(diagnosis.Shown, Is.EqualTo("6"));
            Assert.That(diagnosis.ZfsArc, Is.EqualTo(new HealthFixZfsArcDto("pve1", 30 * Gib, 32 * Gib, 64 * Gib, 6, 31, 6, true)));
        });
    }

    [Test]
    public void Diagnosis_WhenNothingCanBeReduced_ShouldSayWhyWithoutTheWindow() =>
        Assert.Multiple(() =>
        {
            Assert.That(ZfsArcFix.Diagnosis("pve1", Arc(64, 30, 32, 4, cMinGib: 40), _Defaults).Blocker,
                Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_ZfsArc_MinTooHigh, "pve1", ZfsArcRules.GibText(40 * Gib))), "c_min au-dessus de c_max");
            Assert.That(ZfsArcFix.Diagnosis("pve1", Arc(64, 6, 6, 4), _Defaults).Blocker,
                Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_ZfsArc_None, "pve1", ZfsArcRules.GibText(6 * Gib))), "déjà au proposé");
            Assert.That(ZfsArcFix.Diagnosis("pve1", null, _Defaults).Blocker, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_ZfsArc_Unread, "pve1")));
            Assert.That(ZfsArcFix.Diagnosis("pve1", Arc(64, 30, 32) with { MemTotal = null }, _Defaults).ZfsArc, Is.Null);
            Assert.That(ZfsArcFix.Diagnosis("pve1", Arc(64, 30, 32) with { PoolsUnread = true }, _Defaults).ZfsArc, Is.Null, "taille des pools illisible");
            Assert.That(ZfsArcFix.Diagnosis("pve1", Arc(64, 30, 32) with { RootFs = null }, _Defaults).ZfsArc, Is.Null, "racine illisible : initramfs à refaire ou non, inconnu");
        });

    [Test]
    public void Diagnosis_WhenTheRootIsOnZfsAndBootHasNoRoomForAKernel_ShouldBlockBeforeRebuildingTheInitramfs() =>
        Assert.Multiple(() =>
        {
            Assert.That(ZfsArcFix.Diagnosis("pve1", Arc(64, 30, 32, 4, root: "zfs"), _Defaults, bootShort: true).Blocker,
                Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_ZfsArc_BootShort, "pve1")), "initrd tronqué sur une partition EFI pleine : jamais");
            Assert.That(ZfsArcFix.Diagnosis("pve1", Arc(64, 30, 32, 4), _Defaults, bootShort: true).Blocker, Is.Null, "racine hors ZFS : pas d'initramfs, pas de blocage");
        });

    [Test]
    public void Versions_WhenTheArcIsRead_ShouldBeTheSameScriptThatKnowsTheWriteAndTheFakeAgrees() =>
        Assert.Multiple(() =>
        {
            Assert.That(NodeSshRules.MinVersion(NodeSshCommand.ZfsArcMax), Is.EqualTo(NodeSshRules.ZfsArcSince));
            Assert.That(NodeSshRules.Modifies(NodeSshCommand.ZfsArcMax), Is.True, "armement et audit");
            Assert.That(global::Wilco.FakePve.FakePveState.ZfsArcSince, Is.EqualTo(NodeSshRules.ZfsArcSince));
            Assert.That(OperationCodes.ForAudit(global::Entities.Models.AuditActions.NodeZfsArc, null)?.ToString(), Does.StartWith("2364"));
        });
}
