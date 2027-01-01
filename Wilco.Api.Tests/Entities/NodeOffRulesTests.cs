using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Node seen offline: one answer proves it runs; silence only proves something with a card that says off.</summary>
[TestFixture]
public sealed class NodeOffRulesTests
{
    [Test]
    public void Read_WhenNothingAnswersAndTheCardSaysOff_ShouldBeOff()
    {
        var off = NodeOffRules.Read([], HostPowerState.Off);

        Assert.That((off.Answers.Count, off.Unproven), Is.EqualTo((0, false)));
    }

    [Test]
    public void Read_WhenNothingAnswersAndNothingShowsIt_ShouldBeUnproven()
    {
        var off = NodeOffRules.Read([], HostPowerState.Unknown);

        Assert.Multiple(() =>
        {
            Assert.That(off.Unproven, Is.True);
            Assert.That(NodeRemovalRules.OffRefusal("pve3", off, confirmed: false), Does.Contain("pve3"));
            Assert.That(NodeRemovalRules.OffRefusal("pve3", off, confirmed: true), Is.Null);
        });
    }

    [TestCase(HostPowerState.On)]
    [TestCase(HostPowerState.PoweringOff)]
    [TestCase(HostPowerState.PoweringOn)]
    public void Read_WhenTheCardSaysItIsNotOff_ShouldRefuseEvenConfirmed(HostPowerState card)
    {
        var off = NodeOffRules.Read([], card);

        Assert.That(NodeRemovalRules.OffRefusal("pve3", off, confirmed: true), Does.Contain("pve3"));
    }

    [Test]
    public void Read_WhenAnAddressAnswers_ShouldRefuseAndNameItEvenIfTheCardSaysOff()
    {
        var off = NodeOffRules.Read(["192.0.2.13 (22)"], HostPowerState.Off);

        Assert.That(NodeRemovalRules.OffRefusal("pve3", off, confirmed: true), Does.Contain("192.0.2.13 (22)"));
    }
}
