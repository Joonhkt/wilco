using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class BulkProtectionRulesTests
{
    [TestCase(false, false, false, true)]
    [TestCase(true, true, true, false)]
    [TestCase(false, null, false, false)]
    public void NothingToDo_WhenRemovingProtection_ShouldBeTrueOnlyIfAllAreReadAndUnprotected(bool a, bool? b, bool c, bool expected)
    {
        Assert.That(BulkProtectionRules.NothingToDo([a, b, c], protect: false), Is.EqualTo(expected));
    }

    [Test]
    public void NothingToDo_WhenProtectingAndAllAlreadyProtected_ShouldBeTrue() =>
        Assert.That(BulkProtectionRules.NothingToDo([true, true], protect: true), Is.True);

    [Test]
    public void NothingToDo_WhenNothingIsSelected_ShouldBeFalse() =>
        Assert.That(BulkProtectionRules.NothingToDo([], protect: false), Is.False);
}
