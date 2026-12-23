using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Action dialogs, read-only first: step of the target, dialog footer, remaining arming minutes.</summary>
[TestFixture]
public sealed class ArmingPhasesTests
{
    [TestCase(false, true, false, true, false, ArmingPhase.None, TestName = "Of_WhenArmingIsNotRequired_ShouldOfferTheAction")]
    [TestCase(true, true, true, false, false, ArmingPhase.Loading, TestName = "Of_WhenArmingIsBeingRead_ShouldWait")]
    [TestCase(true, true, false, true, false, ArmingPhase.ReadOnly, TestName = "Of_WhenLockedAndArmNotClicked_ShouldBeReadOnly")]
    [TestCase(true, true, false, true, true, ArmingPhase.Code, TestName = "Of_WhenLockedAndArmClicked_ShouldAskTheCode")]
    [TestCase(true, true, false, false, false, ArmingPhase.Armed, TestName = "Of_WhenProductionIsArmed_ShouldSayArmed")]
    [TestCase(true, false, false, false, false, ArmingPhase.None, TestName = "Of_WhenTestDatacenter_ShouldOfferTheAction")]
    public void Of_WhenAnyState_ShouldFollowTheMockup(bool required, bool production, bool loading, bool locked, bool codeRequested, ArmingPhase expected) =>
        Assert.That(ArmingPhases.Of(required, production, loading, locked, codeRequested), Is.EqualTo(expected));

    [Test]
    public void Of_WhenCodeTypedOnTestDatacenter_ShouldSayArmed() =>
        Assert.That(ArmingPhases.Of(true, false, false, false, false, timedArming: true), Is.EqualTo(ArmingPhase.Armed),
            "au 4e chiffre, « armé · N min » plutôt qu'un code qui disparaît");

    [Test]
    public void Footer_WhenSeveralTargets_ShouldStayReadOnlyUntilEachIsArmable()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ArmingPhases.Footer([ArmingPhase.Armed, ArmingPhase.ReadOnly]), Is.EqualTo(ArmingPhase.ReadOnly), "une cible encore en lecture seule");
            Assert.That(ArmingPhases.Footer([ArmingPhase.Code, ArmingPhase.ReadOnly]), Is.EqualTo(ArmingPhase.ReadOnly));
            Assert.That(ArmingPhases.Footer([ArmingPhase.Code, ArmingPhase.Armed]), Is.EqualTo(ArmingPhase.Code), "« Confirmer : action »");
            Assert.That(ArmingPhases.Footer([ArmingPhase.Armed, ArmingPhase.None]), Is.EqualTo(ArmingPhase.None), "pied habituel");
            Assert.That(ArmingPhases.Footer([]), Is.EqualTo(ArmingPhase.None), "sans cible");
        });
    }

    [Test]
    public void ExpiryCheck_WhenArmedUntilATime_ShouldRereadJustAfterIt()
    {
        var now = new DateTimeOffset(2026, 10, 23, 3, 42, 0, TimeSpan.Zero);

        Assert.Multiple(() =>
        {
            Assert.That(ArmingPhases.ExpiryCheck(now.AddSeconds(50), now), Is.EqualTo(TimeSpan.FromSeconds(51)), "une seconde après la fin");
            Assert.That(ArmingPhases.ExpiryCheck(now.AddSeconds(-5), now), Is.EqualTo(TimeSpan.FromSeconds(1)), "déjà échu : tout de suite");
            Assert.That(ArmingPhases.ExpiryCheck(null, now), Is.Null, "sans heure de fin (test, ou verrouillé)");
        });
    }
}
