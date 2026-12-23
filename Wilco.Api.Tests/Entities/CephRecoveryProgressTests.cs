using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Bar of the "Ceph healthy" step: 10% for the OSDs that came back, then 90% for clean PGs, values taken from the log.</summary>
[TestFixture]
public sealed class CephRecoveryProgressTests
{
    // With missing OSDs, the PGs do not count yet: 9 / 13 OSDs = 6.9%, 11 / 13 = 8.5%.
    [TestCase(9, 13, 0, 505, 7)]
    [TestCase(11, 13, 441, 505, 8)]
    [TestCase(13, 13, 134, 505, 34)]
    [TestCase(13, 13, 282, 505, 60)]
    [TestCase(13, 13, 441, 505, 89)]
    public void Percent_WhenValuesComeFromTheRealJournal_ShouldFollowOsdsThenPgs(int up, int total, int clean, int pgs, int expected)
    {
        var percent = CephRecoveryProgress.Percent(new CephRecoveryDto(up, total, clean, pgs));

        Assert.That(percent, Is.EqualTo(expected));
    }

    [Test]
    public void Fraction_WhenOsdsAreMissing_ShouldIgnorePgsSoThePercentNeverFallsBack()
    {
        var withPgs = CephRecoveryProgress.Fraction(new CephRecoveryDto(9, 13, 400, 505));
        var withoutPgs = CephRecoveryProgress.Fraction(new CephRecoveryDto(9, 13, 0, 505));

        Assert.That(withPgs, Is.EqualTo(withoutPgs));
        Assert.That(withPgs, Is.EqualTo(0.1 * 9 / 13).Within(1e-9));
    }

    [Test]
    public void Fraction_WhenAllOsdsAreBack_ShouldStartAtTenPercentAndAddNinetyForPgs()
    {
        Assert.That(CephRecoveryProgress.Fraction(new CephRecoveryDto(13, 13, 0, 505)), Is.EqualTo(0.10).Within(1e-9));
        Assert.That(CephRecoveryProgress.Fraction(new CephRecoveryDto(13, 13, 441, 505)), Is.EqualTo(0.10 + 0.90 * 441 / 505).Within(1e-9));
    }

    [Test]
    public void Percent_WhenEverythingIsClean_ShouldStopAtNinetyNineUntilTheStepIsDone()
    {
        Assert.That(CephRecoveryProgress.Percent(new CephRecoveryDto(13, 13, 505, 505)), Is.EqualTo(99));
    }

    [Test]
    public void Fraction_WhenCephSaidNothing_ShouldBeUnknown()
    {
        Assert.That(CephRecoveryProgress.Fraction(new CephRecoveryDto(0, 0, 0, 0)), Is.Null);
        Assert.That(CephRecoveryProgress.Percent(new CephRecoveryDto(0, 0, 0, 0)), Is.Null);
    }

    [Test]
    public void Label_WhenOsdsAreMissing_ShouldNameThePgsAndTheOsds()
    {
        Assert.That(CephRecoveryProgress.Label(new CephRecoveryDto(11, 13, 441, 505)), Is.EqualTo("441 / 505 PG propres · 2 OSD hors service"));
    }

    [Test]
    public void Label_WhenAllOsdsAreBack_ShouldOnlyCountPgs()
    {
        Assert.That(CephRecoveryProgress.Label(new CephRecoveryDto(13, 13, 282, 505)), Is.EqualTo("282 / 505 PG propres"));
    }

    [Test]
    public void Label_WhenNoPgIsKnown_ShouldOnlyCountOsds()
    {
        Assert.That(CephRecoveryProgress.Label(new CephRecoveryDto(9, 13, 0, 0)), Is.EqualTo("4 OSD hors service"));
    }
}
