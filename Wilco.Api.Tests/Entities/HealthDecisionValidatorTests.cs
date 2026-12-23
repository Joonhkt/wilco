using Entities.Models;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Ignore" request for an alert: same rules in the dialog and in the API.</summary>
[TestFixture]
public sealed class HealthDecisionValidatorTests
{
    private static readonly int[] _Days = [7, 30, 90];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Validate_WhenAFieldIsWrong_ShouldRefuse", Validate_WhenAFieldIsWrong_ShouldRefuse),
            ("Validate_WhenTheRiskIsAcceptedWithoutComment_ShouldAskWhy", Validate_WhenTheRiskIsAcceptedWithoutComment_ShouldAskWhy),
            ("Validate_WhenTheRequestIsComplete_ShouldAccept", Validate_WhenTheRequestIsComplete_ShouldAccept),
            ("Validate_WhenMarkedFixed_ShouldTakeNoCommentButOnlyThisAlert", Validate_WhenMarkedFixed_ShouldTakeNoCommentButOnlyThisAlert));

        void Validate_WhenMarkedFixed_ShouldTakeNoCommentButOnlyThisAlert()
        {
            // "Resolved" with an optional comment.
            var fixedOne = Request() with { Reason = HealthIgnoreReason.Resolved, Comment = null, Days = null };

            Assert.Multiple(() =>
            {
                Assert.That(HealthDecisionValidator.Validate(fixedOne, _Days), Is.Null, "sans commentaire ni durée");
                Assert.That(HealthDecisionValidator.CommentRequired(HealthIgnoreReason.Resolved), Is.False);
                Assert.That(HealthDecisionValidator.Validate(fixedOne with { Scope = HealthIgnoreScope.Check }, _Days), Does.Contain("cette alerte seulement"));
            });
        }

        void Validate_WhenAFieldIsWrong_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(HealthDecisionValidator.Validate(Request() with { Key = "" }, _Days), Is.Not.Null);
                Assert.That(HealthDecisionValidator.Validate(Request() with { Key = new string('k', 401) }, _Days), Is.Not.Null);
                Assert.That(HealthDecisionValidator.Validate(Request() with { Reason = (HealthIgnoreReason)42 }, _Days), Is.Not.Null);
                Assert.That(HealthDecisionValidator.Validate(Request() with { Scope = (HealthIgnoreScope)42 }, _Days), Is.Not.Null);
                Assert.That(HealthDecisionValidator.Validate(Request() with { Comment = new string('c', 501) }, _Days), Is.Not.Null);
                Assert.That(HealthDecisionValidator.Validate(Request() with { Days = 365 }, _Days), Does.Contain("Durée non proposée"));
            });
        }

        void Validate_WhenTheRiskIsAcceptedWithoutComment_ShouldAskWhy()
        {
            var request = Request() with { Reason = HealthIgnoreReason.AcceptedRisk, Comment = "  " };

            Assert.Multiple(() =>
            {
                Assert.That(HealthDecisionValidator.Validate(request, _Days), Does.Contain("commentaire"));
                Assert.That(HealthDecisionValidator.Validate(request with { Comment = "réserve voulue" }, _Days), Is.Null);
                Assert.That(HealthDecisionValidator.Validate(Request() with { Comment = null }, _Days), Is.Null, "facultatif pour les autres raisons");
            });
        }

        void Validate_WhenTheRequestIsComplete_ShouldAccept()
        {
            Assert.Multiple(() =>
            {
                Assert.That(HealthDecisionValidator.Validate(Request(), _Days), Is.Null);
                Assert.That(HealthDecisionValidator.Validate(Request() with { Days = null }, _Days), Is.Null, "jusqu'à nouvel ordre");
                Assert.That(HealthDecisionValidator.Validate(Request() with { Scope = HealthIgnoreScope.Check }, _Days), Is.Null);
            });
        }
    }

    private static HealthIgnoreRequest Request() => new() { Key = "dc-1/node-ram/pve1", Reason = HealthIgnoreReason.Planned, Days = 30 };
}
