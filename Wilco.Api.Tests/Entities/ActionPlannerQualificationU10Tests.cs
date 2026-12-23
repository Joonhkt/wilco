using Wilco.Api.Middleware;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ActionPlannerQualificationU10Tests
{
    [TestCase("The value 'x' is not valid for From.")]
    [TestCase("The value 'x' is not valid.")]
    [TestCase("The value 'x' is invalid.")]
    [TestCase("The supplied value is invalid for From.")]
    public void Describe_WhenAnAddressValueIsUnreadable_ShouldNameTheFieldInFrench(string frameworkText)
    {
        var state = new ModelStateDictionary();
        state.AddModelError("From", frameworkText);

        var errors = BindingErrorTexts.Describe(state, null);

        Assert.That(errors["From"], Is.EqualTo(new[] { "Le champ « From » a une valeur invalide." }));
    }
}
