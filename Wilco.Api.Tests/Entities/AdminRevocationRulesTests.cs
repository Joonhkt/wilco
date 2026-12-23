using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class AdminRevocationRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Refusal_WhenExpiredOrConfirmed_ShouldKeepTheirMessages", Refusal_WhenExpiredOrConfirmed_ShouldKeepTheirMessages),
            ("Refusal_WhenAnotherAdminDecidesAPendingRequest_ShouldAllow", Refusal_WhenAnotherAdminDecidesAPendingRequest_ShouldAllow),
            ("Refusal_WhenTheRequesterDecides_ShouldRefuse", Refusal_WhenTheRequesterDecides_ShouldRefuse),
            ("Refusal_WhenCancelledOrRefused_ShouldSayCancelled (AdminRevocationStatus.Cancelled)", () => Refusal_WhenCancelledOrRefused_ShouldSayCancelled(AdminRevocationStatus.Cancelled)),
            ("Refusal_WhenCancelledOrRefused_ShouldSayCancelled (AdminRevocationStatus.Refused)", () => Refusal_WhenCancelledOrRefused_ShouldSayCancelled(AdminRevocationStatus.Refused)),
            ("CancelRefusal_WhenTheRequesterCancelsAPendingRequest_ShouldAllow", CancelRefusal_WhenTheRequesterCancelsAPendingRequest_ShouldAllow),
            ("CancelRefusal_WhenAnotherAdminCancels_ShouldRefuse", CancelRefusal_WhenAnotherAdminCancels_ShouldRefuse),
            ("CancelRefusal_WhenAlreadyClosed_ShouldRefuse (AdminRevocationStatus.Cancelled)", () => CancelRefusal_WhenAlreadyClosed_ShouldRefuse(AdminRevocationStatus.Cancelled)),
            ("CancelRefusal_WhenAlreadyClosed_ShouldRefuse (AdminRevocationStatus.Refused)", () => CancelRefusal_WhenAlreadyClosed_ShouldRefuse(AdminRevocationStatus.Refused)),
            ("CancelRefusal_WhenAlreadyClosed_ShouldRefuse (AdminRevocationStatus.Confirmed)", () => CancelRefusal_WhenAlreadyClosed_ShouldRefuse(AdminRevocationStatus.Confirmed)),
            ("CancelRefusal_WhenAlreadyClosed_ShouldRefuse (AdminRevocationStatus.Expired)", () => CancelRefusal_WhenAlreadyClosed_ShouldRefuse(AdminRevocationStatus.Expired)));

        void Refusal_WhenExpiredOrConfirmed_ShouldKeepTheirMessages() =>
            Assert.Multiple(() =>
            {
                Assert.That(AdminRevocationRules.Refusal(AdminRevocationStatus.Expired, "anne", "bruno"), Is.EqualTo(Messages.Rights_Revocation_Error_Expired));
                Assert.That(AdminRevocationRules.Refusal(AdminRevocationStatus.Confirmed, "anne", "bruno"), Is.EqualTo(Messages.Rights_Revocation_Error_Decided));
            });

        void Refusal_WhenAnotherAdminDecidesAPendingRequest_ShouldAllow() =>
            Assert.That(AdminRevocationRules.Refusal(AdminRevocationStatus.Pending, "anne", "bruno"), Is.Null);

        void Refusal_WhenTheRequesterDecides_ShouldRefuse() =>
            Assert.That(AdminRevocationRules.Refusal(AdminRevocationStatus.Pending, "anne", "anne"), Is.EqualTo(Messages.Rights_Revocation_Error_Requester));

        void Refusal_WhenCancelledOrRefused_ShouldSayCancelled(AdminRevocationStatus status) =>
            Assert.That(AdminRevocationRules.Refusal(status, "anne", "bruno"), Is.EqualTo(Messages.Rights_Revocation_Error_Cancelled));

        void CancelRefusal_WhenTheRequesterCancelsAPendingRequest_ShouldAllow() =>
            Assert.That(AdminRevocationRules.CancelRefusal(AdminRevocationStatus.Pending, "anne", "anne"), Is.Null);

        void CancelRefusal_WhenAnotherAdminCancels_ShouldRefuse() =>
            Assert.That(AdminRevocationRules.CancelRefusal(AdminRevocationStatus.Pending, "anne", "bruno"), Is.EqualTo(Messages.Rights_Revocation_Error_NotRequester));

        void CancelRefusal_WhenAlreadyClosed_ShouldRefuse(AdminRevocationStatus status) =>
            Assert.That(AdminRevocationRules.CancelRefusal(status, "anne", "anne"),
                Is.EqualTo(status switch
                {
                    AdminRevocationStatus.Expired => Messages.Rights_Revocation_Error_Expired,
                    AdminRevocationStatus.Confirmed => Messages.Rights_Revocation_Error_Decided,
                    _ => Messages.Rights_Revocation_Error_Cancelled
                }));
    }
}
