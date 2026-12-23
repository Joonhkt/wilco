using Entities.Models;
using Entities.Resources;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>A VLAN typed out of bounds immediately gives the message of the shared validator (card, Lab, SDN).</summary>
[TestFixture]
public sealed class VlanTypedRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("VlanTag_WhenOutOfBounds_ShouldGiveTheSharedMessage", VlanTag_WhenOutOfBounds_ShouldGiveTheSharedMessage),
            ("VlanTagText_WhenTyped_ShouldGuardEmptyNegativeHugeAndNonNumeric", VlanTagText_WhenTyped_ShouldGuardEmptyNegativeHugeAndNonNumeric),
            ("VlanRangeTyped_WhenABoundIsOutOfRange_ShouldGiveTheRangeMessage", VlanRangeTyped_WhenABoundIsOutOfRange_ShouldGiveTheRangeMessage),
            ("SdnTag_WhenAboveTheZoneMaximum_ShouldGiveTheZoneMessage", SdnTag_WhenAboveTheZoneMaximum_ShouldGiveTheZoneMessage));
    }

    private static void VlanTag_WhenOutOfBounds_ShouldGiveTheSharedMessage()
    {
        Assert.That(ProxmoxValidator.VlanTag(null), Is.Null);
        Assert.That(ProxmoxValidator.VlanTag(1), Is.Null);
        Assert.That(ProxmoxValidator.VlanTag(4094), Is.Null);
        Assert.That(ProxmoxValidator.VlanTag(4095), Is.EqualTo(Messages.Validation_Vlan));
        Assert.That(ProxmoxValidator.VlanTag(0), Is.EqualTo(Messages.Validation_Vlan));
        Assert.That(ProxmoxValidator.VlanTag(-5), Is.EqualTo(Messages.Validation_Vlan));
        Assert.That(ProxmoxValidator.AddNetwork(new AddNetworkRequest { Bridge = "vmbr0", VlanTag = 4095, Model = "virtio" }), Is.EqualTo(Messages.Validation_Vlan));
    }

    private static void VlanTagText_WhenTyped_ShouldGuardEmptyNegativeHugeAndNonNumeric()
    {
        Assert.That(ProxmoxValidator.VlanTagText(""), Is.Null);
        Assert.That(ProxmoxValidator.VlanTagText(null), Is.Null);
        Assert.That(ProxmoxValidator.VlanTagText(" 40 "), Is.Null);
        Assert.That(ProxmoxValidator.VlanTagText("4095"), Is.EqualTo(Messages.Validation_Vlan));
        Assert.That(ProxmoxValidator.VlanTagText("-3"), Is.EqualTo(Messages.Validation_Vlan));
        Assert.That(ProxmoxValidator.VlanTagText("99999999999999"), Is.EqualTo(Messages.Validation_Vlan));
        Assert.That(ProxmoxValidator.VlanTagText("4e2"), Is.EqualTo(Messages.Validation_Vlan));
    }

    private static void VlanRangeTyped_WhenABoundIsOutOfRange_ShouldGiveTheRangeMessage()
    {
        Assert.That(LaboValidator.VlanRangeTyped(null, null), Is.Null);
        Assert.That(LaboValidator.VlanRangeTyped(100, null), Is.Null);
        Assert.That(LaboValidator.VlanRangeTyped(100, 4094), Is.Null);
        Assert.That(LaboValidator.VlanRangeTyped(100, 4095), Is.EqualTo(Messages.Labo_Validation_VlanRange));
        Assert.That(LaboValidator.VlanRangeTyped(1, 100), Is.EqualTo(Messages.Labo_Validation_VlanRange));
        Assert.That(LaboValidator.VlanRangeTyped(200, 100), Is.EqualTo(Messages.Labo_Validation_VlanRange));
    }

    private static void SdnTag_WhenAboveTheZoneMaximum_ShouldGiveTheZoneMessage()
    {
        Assert.That(SdnValidator.Tag(4095, "vlan"), Is.EqualTo(Messages.Validation_Sdn_VlanTag));
        Assert.That(SdnValidator.Tag(4095, "vxlan"), Is.Null);
        Assert.That(SdnValidator.Tag(16777216, "vxlan"), Is.EqualTo(Messages.Validation_Sdn_VxlanTag));
    }
}
