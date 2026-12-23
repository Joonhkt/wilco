using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class AwaitingFamiliesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Parse_WhenList_ShouldHideThoseFamiliesOnly", Parse_WhenList_ShouldHideThoseFamiliesOnly),
            ("Parse_WhenEmptyOrUnknown_ShouldHideNothing", Parse_WhenEmptyOrUnknown_ShouldHideNothing),
            ("Toggle_WhenShownThenHidden_ShouldRoundTripAndWriteOrderedKey", Toggle_WhenShownThenHidden_ShouldRoundTripAndWriteOrderedKey));

        void Parse_WhenList_ShouldHideThoseFamiliesOnly()
        {
            var families = AwaitingFamilies.Parse("Docker, noeud");

            Assert.Multiple(() =>
            {
                Assert.That(families.Hides(GuestFamily.Docker), Is.True);
                Assert.That(families.Hides(GuestFamily.Node), Is.True);
                Assert.That(families.Hides(GuestFamily.Vm), Is.False);
                Assert.That(families.Hides(GuestFamily.Lxc), Is.False);
            });
        }

        void Parse_WhenEmptyOrUnknown_ShouldHideNothing()
        {
            Assert.Multiple(() =>
            {
                Assert.That(AwaitingFamilies.Parse(null).Key, Is.Null);
                Assert.That(AwaitingFamilies.Parse("").Hidden, Is.Empty);
                Assert.That(AwaitingFamilies.Parse("autre").Hidden, Is.Empty);
            });
        }

        void Toggle_WhenShownThenHidden_ShouldRoundTripAndWriteOrderedKey()
        {
            var hidden = AwaitingFamilies.None.Toggle(GuestFamily.Node).Toggle(GuestFamily.Vm);

            Assert.Multiple(() =>
            {
                Assert.That(hidden.Key, Is.EqualTo("vm,noeud"));
                Assert.That(hidden.Toggle(GuestFamily.Vm).Toggle(GuestFamily.Node).Key, Is.Null);
            });
        }
    }
}
