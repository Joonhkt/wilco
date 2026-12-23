using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Target card of an action: a failed read of the arming never shows it as armed.</summary>
[TestFixture]
public sealed class OperationTargetCardTests
{
    [Test]
    public void Render_WhenArmingReadFails_ShouldStayReadOnly()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ArmingPhases.Locked(true, null), Is.True, "lecture absente : lecture seule, pas la pastille verte");
            Assert.That(ArmingPhases.Locked(true, new ArmingStatusDto { IsArmed = false }), Is.True);
            Assert.That(ArmingPhases.Locked(true, new ArmingStatusDto { IsArmed = true }), Is.False);
            Assert.That(ArmingPhases.Locked(false, null), Is.False, "un geste sans armement n'est jamais verrouillé");
        });
        var card = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Shared", "Components", "Dialog", "OperationTargetCard.razor"));
        Assert.That(card, Does.Contain("ArmingPhases.Locked(target.ArmingRequired, arming)").And.Contain("ArmingPhases.Locked(Also is { ArmingRequired: true }, also)"));
    }
}
