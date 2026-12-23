using Entities.Models;

namespace Wilco.Api.Tests.Entities;

/// <summary>Preview row of a tool: never checked by default if it is not applicable; refusal per target.</summary>
[TestFixture]
public sealed class ToolItemDtoTests
{
    [Test]
    public void Preselected_WhenTheItemIsNotApplicable_ShouldBeFalseWhateverWasSet()
    {
        var plain = new ToolItemDto { Applicable = false };
        var forced = new ToolItemDto { Applicable = false, Preselected = true };
        var fine = new ToolItemDto { Applicable = true };
        var unticked = new ToolItemDto { Applicable = true, Preselected = false };

        Assert.Multiple(() =>
        {
            Assert.That(plain.Preselected, Is.False);
            Assert.That(forced.Preselected, Is.False);
            Assert.That((forced with { Applicable = true }).Preselected, Is.True);
            Assert.That(fine.Preselected, Is.True);
            Assert.That(unticked.Preselected, Is.False);
        });
    }

    [Test]
    public void RefusedFor_ShouldGiveTheReasonOfTheChosenTargetOnly()
    {
        var item = new ToolItemDto { RefusedTargets = new Dictionary<string, string> { ["bulk"] = "non" } };

        Assert.Multiple(() =>
        {
            Assert.That(item.RefusedFor("bulk"), Is.EqualTo("non"));
            Assert.That(item.RefusedFor("fast"), Is.Null);
            Assert.That(item.RefusedFor(""), Is.Null);
            Assert.That(item.RefusedFor(null), Is.Null);
        });
    }
}
